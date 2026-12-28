using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>A controller is deleted, the ones behind it close up, and the
    /// next one is made at the index left over. The settings and the page of a
    /// controller go with it, and none of them stay behind for the next
    /// one.</summary>
    public partial class DeviceUnassignConfigLifecycleTests
    {
        /// <summary>The cards on Sticks &amp; Triggers hold their own copy of a
        /// device's settings. The reset at a delete left them alone.</summary>
        [Fact]
        public void ANewControllerDoesNotShowTheDeletedOnesStickAndTriggerSettings()
        {
            var (vm, input, _, devices, _, _) = ArrangePendingTopologyEdit();
            int made = devices.CreateSlot();
            Assert.Equal(2, made);
            // A controller without a device, tuned on its page.
            vm.Pads[2].StickConfigs[0].MaxRangeX = 1;
            vm.Pads[2].StickConfigs[1].DeadZoneY = 33;
            vm.Pads[2].StickConfigs[0].SteeringModeIndex = 1;
            vm.Pads[2].TriggerConfigs[1].DeadZone = 40;

            var info = devices.DeleteSlot(2);
            input.OnSlotDeleted(2, info.Type, info.OldGroupPosition);
            Assert.Equal(2, devices.CreateSlot());

            AssertFreshCards(vm.Pads[2]);
        }

        /// <summary>The first of two controllers goes, and the second becomes
        /// the first. The index it stood at kept its settings.</summary>
        [Fact]
        public void ANewControllerDoesNotShowTheSettingsOfTheOneThatMovedUp()
        {
            var (vm, input, _, devices, _, b) = ArrangePendingTopologyEdit();
            vm.Pads[1].StickConfigs[0].MaxRangeX = 1;
            vm.Pads[1].StickConfigs[1].DeadZoneY = 33;
            vm.Pads[1].StickConfigs[0].SteeringModeIndex = 1;
            vm.Pads[1].TriggerConfigs[1].DeadZone = 40;
            vm.Pads[1].ForceOverallGain = 70;

            var info = devices.DeleteSlot(0);
            input.OnSlotDeleted(0, info.Type, info.OldGroupPosition);

            // The controller that moved up has its own.
            Assert.Equal(1, vm.Pads[0].StickConfigs[0].MaxRangeX);
            Assert.Equal(33, vm.Pads[0].StickConfigs[1].DeadZoneY);
            Assert.Equal(1, vm.Pads[0].StickConfigs[0].SteeringModeIndex);
            Assert.Equal(40, vm.Pads[0].TriggerConfigs[1].DeadZone);
            Assert.Equal(70, vm.Pads[0].ForceOverallGain);

            Assert.Equal(1, devices.CreateSlot());
            AssertFreshCards(vm.Pads[1]);
            Assert.Equal(100, vm.Pads[1].ForceOverallGain);
        }

        /// <summary>The last device leaves a controller, and its settings
        /// leave the page with it.</summary>
        [Fact]
        public void AControllerWithoutADeviceDoesNotShowTheLastOnesSettings()
        {
            var (vm, input, _, devices, _, _) = ArrangePendingTopologyEdit();
            vm.Pads[1].StickConfigs[0].MaxRangeX = 1;
            vm.Pads[1].TriggerConfigs[1].DeadZone = 40;
            vm.Pads[1].StickConfigs[1].DeadZoneY = 33;
            vm.Pads[1].StickConfigs[0].SteeringModeIndex = 1;

            Assert.True(devices.SetDeviceSlotAssignment(OtherGuid, 1, false));
            input.RefreshAfterDeviceAssignmentChange();

            Assert.Null(vm.Pads[1].SelectedMappedDevice);
            AssertFreshCards(vm.Pads[1]);
        }

        private static void AssertFreshCards(PadViewModel pad)
        {
            Assert.Equal(100, pad.StickConfigs[0].MaxRangeX);
            Assert.Equal(100, pad.LeftMaxRangeX);
            Assert.Equal(0, pad.StickConfigs[1].DeadZoneY);
            Assert.Equal(0, pad.RightDeadZoneY);
            Assert.Equal(0, pad.StickConfigs[0].SteeringModeIndex);
            Assert.Equal(0, pad.TriggerConfigs[1].DeadZone);
            Assert.Equal(0, pad.RightTriggerDeadZone);
        }

        /// <summary>Where a controller's page stands goes with the controller:
        /// its section, and the view its other sections were on. The index left
        /// over starts as a new controller's.</summary>
        [Fact]
        public void APagesPlaceMovesWithItsController()
        {
            var (vm, input, _, devices, _, _) = ArrangePendingTopologyEdit();
            vm.Pads[1].SelectedConfigTab = PadViewModel.MappingsTabIndex;
            vm.Pads[1].SelectedConfigTab = 3;
            Assert.Equal(1, vm.Pads[1].ButtonsViewIndex);

            var info = devices.DeleteSlot(0);
            Assert.Equal(-1, InputService.SlotAfterClosingUp(0));
            Assert.Equal(0, InputService.SlotAfterClosingUp(1));
            Assert.Equal(-1, InputService.SlotAfterClosingUp(-1));
            input.OnSlotDeleted(0, info.Type, info.OldGroupPosition);

            Assert.Equal(3, vm.Pads[0].SelectedConfigTab);
            Assert.Equal(1, vm.Pads[0].ButtonsViewIndex);
            Assert.Equal(0, vm.Pads[1].SelectedConfigTab);
            Assert.Equal(0, vm.Pads[1].ButtonsViewIndex);
        }

        /// <summary>What narrows a controller's mapping list goes with the
        /// controller as well: the text searched for, and on a Keyboard + Mouse
        /// controller the choice of Keyboard or Mouse. The next controller at
        /// the number shows its whole list.</summary>
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        public void WhatNarrowsTheMappingList_GoesWithItsController(int gone)
        {
            var (vm, input, _, devices, _, _) = ArrangePendingTopologyEdit();
            foreach (var pad in vm.Pads.Take(2)) pad.OutputType = VirtualControllerType.KeyboardMouse;
            (vm.Pads[0].MappingInputSearch, vm.Pads[0].MappingSurfaceScope) = ("key", "Keyboard");
            (vm.Pads[1].MappingInputSearch, vm.Pads[1].MappingSurfaceScope) = ("wheel", "Mouse");
            string Narrowed(int i) => $"{vm.Pads[i].MappingInputSearch}, {vm.Pads[i].MappingSurfaceScope}";
            string kept = gone == 0 ? "wheel, Mouse" : "key, Keyboard";

            var info = devices.DeleteSlot(gone);
            input.OnSlotDeleted(gone, info.Type, info.OldGroupPosition);
            Assert.Equal((kept, ", All"), (Narrowed(0), Narrowed(1)));

            Assert.Equal(1, devices.CreateSlot(VirtualControllerType.KeyboardMouse));
            Assert.Equal((kept, ", All"), (Narrowed(0), Narrowed(1)));
        }

        /// <summary>A recording ends with the controller it runs on. The one
        /// behind that controller takes its number, and would take the press
        /// with it.</summary>
        [Theory]
        [InlineData("a row")]
        [InlineData("a button beside a picker")]
        [InlineData("a macro's trigger")]
        public void ARecordingEndsWithItsController(string recorded)
        {
            var (vm, input, _, devices, _, _) = ArrangePendingTopologyEdit();
            var held = SettingsManager.UserDevices.Items[0];
            held.InputState = new CustomInputState();
            var recorder = new RecorderService(vm);
            string taken = null;
            var macro = new MacroItem { TriggerSource = MacroTriggerSource.InputDevice };
            try
            {
                if (recorded == "a row") recorder.StartRecording(vm.Pads[0].Mappings.Single(m => m.TargetSettingName == "ButtonB"), 0);
                else if (recorded == "a button beside a picker") recorder.StartRecordingFreeform(0, (_, control) => taken = control);
                else input.StartMacroTriggerRecording(macro, 0);
                Assert.True(recorder.IsRecording != macro.IsRecordingTrigger);

                var info = devices.DeleteSlot(0);
                input.OnSlotDeleted(0, info.Type, info.OldGroupPosition);
                held.InputState.Buttons[3] = true;
                if (recorder.IsRecording)
                    typeof(RecorderService).GetMethod("PollTick", BindingFlags.Instance | BindingFlags.NonPublic)
                        .Invoke(recorder, new object[] { null, EventArgs.Empty });

                Assert.All(vm.Pads, pad => Assert.Equal("", pad.Mappings.FirstOrDefault(m => m.TargetSettingName == "ButtonB")?.SourceDescriptor ?? ""));
                Assert.Null(taken);
                Assert.False(recorder.IsRecording);
                Assert.False(macro.IsRecordingTrigger);
            }
            finally
            {
                recorder.CancelRecording();
                input.StopMacroTriggerRecording();
            }
        }

        /// <summary>The layer a button switched on goes with its controller, and
        /// so do its menus, when it is deleted and when the settings file read
        /// again does not have it. The next controller at the number starts on
        /// Base, also with the same layer on it. The other controller keeps the
        /// layer that is on there.</summary>
        [Theory]
        [InlineData("deleted")]
        [InlineData("not in the file read again")]
        public void ALayerThatIsOn_GoesWithItsController(string how)
        {
            var (_, input, _, devices, _, _) = ArrangePendingTopologyEdit();
            var manager = typeof(InputService).GetField("_inputManager", BindingFlags.Instance | BindingFlags.NonPublic);
            var im = new InputManager();
            static void TakesALayer(int slot)
            {
                var set = new MappingSet();
                set.ShiftActivators.Add(new ShiftActivator
                {
                    LayerMask = "Shift1", LayerName = "Shift 1", DeviceGuid = PadGuid.ToString(), Descriptor = "Button 3", Mode = "Toggle",
                });
                SettingsManager.SlotMappingSets[slot] = set;
            }
            // The layer that is on, after a pass of the device that switches it.
            static string Layer(int slot, bool pressed = false)
            {
                var state = new CustomInputState();
                state.Buttons[3] = pressed;
                return InputManager.ResolveActiveLayerMask(slot, SettingsManager.SlotMappingSets[slot], state, PadGuid.ToString());
            }
            InputManager.ClearAllShiftRuntime();
            try
            {
                manager.SetValue(input, im);
                for (int slot = 0; slot < 2; slot++)
                {
                    TakesALayer(slot);
                    Layer(slot, pressed: true);
                    Assert.Equal("Shift1", Layer(slot));
                    im.MenuContexts[(slot, PadGuid, 1)] = new InputManager.MenuTickContext();
                }

                if (how == "deleted")
                {
                    var info = devices.DeleteSlot(1);
                    input.OnSlotDeleted(1, info.Type, info.OldGroupPosition);
                }
                else
                {
                    SettingsManager.SlotCreated[1] = false;
                    input.EndHoldsOfMissingControllers();
                }
                Assert.Equal(new[] { 0 }, im.MenuContexts.Keys.Select(menu => menu.Slot));

                Assert.Equal(1, devices.CreateSlot());
                TakesALayer(1);
                Assert.Equal("Base", Layer(1));
                Assert.Equal("Shift1", Layer(0));
            }
            finally
            {
                manager.SetValue(input, null);
                InputManager.ClearAllShiftRuntime();
            }
        }

        /// <summary>What a controller's macros hold until something ends it
        /// goes with the controller, whether it is deleted, not in the next
        /// profile, or not in the settings file read again. The controllers
        /// behind a deleted one close up, and what the macros of each hold goes
        /// along to its new number and stays theirs: all of it ends when their
        /// own controller is turned off, and when no other is. A switch to
        /// another profile ends it too (<see cref="WhatAMacroHolds_GoesWithIt"/>),
        /// so nothing is left there to go along. The engine's passes go on
        /// meanwhile and change none of it.</summary>
        [Theory]
        [InlineData(1, 1, "deleted")]
        [InlineData(2, 2, "deleted")]
        [InlineData(1, 0, "deleted")]
        [InlineData(2, 0, "deleted")]
        [InlineData(2, 1, "deleted")]
        [InlineData(0, 1, "deleted")]
        [InlineData(2, 0, "deleted after a switch")]
        [InlineData(2, 2, "not in the next profile")]
        [InlineData(1, 2, "not in the next profile")]
        [InlineData(2, 2, "not in the file read again")]
        [InlineData(1, 2, "not in the file read again")]
        public void WhatItsMacrosHold_GoesWithAController(int holder, int gone, string how)
        {
            const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic;
            const string everything = "rumble, trigger rumble, pin, region, effect, colors, gyro, gyro gate, light";
            bool switched = how is "deleted after a switch" or "not in the next profile";
            static string At(int i, string held) => held == "" ? "" : $"{i}: {held}";
            string kept = switched ? "" : everything;
            var (vm, input, _, devices, _, _) = ArrangePendingTopologyEdit();
            var third = new Guid("55555555-5555-5555-5555-555555555555");
            AddDevice(third, "Source C");
            Assert.Equal(2, devices.CreateSlot());
            Assign(third, 2);
            input.RefreshDeviceList();
            var macro = new MacroItem { PadIndex = holder, TriggerButtons = Gamepad.A, RepeatMode = MacroRepeatMode.Once, ConsumeTriggerButtons = false };
            foreach (var step in new[]
            {
                new MacroAction { Type = MacroActionType.Rumble, RumbleHoldMode = MacroRumbleHoldMode.Sticky, RumbleStrengthLeft = 50, RumbleStrengthRight = 50 },
                new MacroAction { Type = MacroActionType.RumbleTrigger, RumbleHoldMode = MacroRumbleHoldMode.Sticky, RumbleStrengthLeft = 50, RumbleStrengthRight = 50 },
                new MacroAction { Type = MacroActionType.MouseFixPosition },
                new MacroAction { Type = MacroActionType.MouseLimitRegion, LatchDirection = MacroLatchDirection.On },
                new MacroAction { Type = MacroActionType.TriggerEffect, TriggerEffectMode = TriggerEffectCatalog.ResistanceMode, TriggerEffectHold = MacroTriggerEffectHold.UntilStopped },
                new MacroAction { Type = MacroActionType.SetKeyColors, KeyColorTargets = "k1E", KeyColorStyle = MacroKeyColorStyle.Steady, KeyColorHold = MacroKeyColorHold.UntilCleared },
                new MacroAction { Type = MacroActionType.SetGyroEngaged, SetGyroEngagedMode = MacroSetGyroEngagedMode.On },
                new MacroAction { Type = MacroActionType.LightbarColor, LightbarHoldMode = MacroLightbarHoldMode.Sticky, LightbarR = 200 },
            }) macro.Actions.Add(step);
            vm.Pads[holder].Macros.Add(macro);

            var cursor = SourceCoercion.MouseCursorProvider;
            var point = SourceCoercion.MouseCursorPointProvider;
            var (effects, colors) = (MacroTriggerEffectState.Changed, MacroKeyColorState.Changed);
            var im = new InputManager();
            using var pointer = new CursorControlService();
            var manager = typeof(InputService).GetField("_inputManager", inside);
            var gyroGate = (bool[])typeof(InputManager).GetField("_macrosGateGyro", inside).GetValue(im);
            void EnginePass()
            {
                typeof(InputManager).GetMethod("UpdateGyroEngageStates", inside).Invoke(im, null);
                typeof(InputManager).GetMethod("EvaluateMacros", inside).Invoke(im, null);
            }
            void Pass(int times = 1)
            {
                typeof(InputService).GetMethod("SyncMacroSnapshots", inside).Invoke(input, null);
                for (int i = 0; i < times; i++) EnginePass();
            }
            string Now() => string.Join("; ", Enumerable.Range(0, InputManager.MaxPads)
                .Select(i => At(i, HeldAt(im, pointer, vm.Pads[i]))).Where(held => held != ""));
            try
            {
                manager.SetValue(input, im);
                for (int i = 0; i < InputManager.MaxPads; i++) im._perDeviceSlotConfigs[i] = vm.Pads[i].PerDeviceSlotConfigs;
                im.CombinedOutputStates[holder].Buttons = Gamepad.A;
                Pass(20);
                im.CombinedOutputStates[holder].Buttons = 0;
                Assert.Equal($"{holder}: {everything}", Now());

                var told = new List<int>();
                if (how == "deleted after a switch") input.ApplyProfile(input.SnapshotCurrentProfile());
                Pass();
                Assert.Equal(At(holder, how == "deleted after a switch" ? kept : everything), Now());
                MacroTriggerEffectState.Changed = told.Add;
                MacroKeyColorState.Changed = told.Add;
                vm.Pads[holder].Macros.CollectionChanged += (_, _) => EnginePass();
                if (how == "not in the file read again")
                {
                    SettingsManager.SlotCreated[gone] = false;
                    input.EndHoldsOfMissingControllers();
                }
                else if (how == "not in the next profile")
                {
                    var fewer = input.SnapshotCurrentProfile();
                    fewer.SlotCreated[gone] = false;
                    input.ApplyProfile(fewer);
                }
                else
                {
                    var info = devices.DeleteSlot(gone);
                    input.OnSlotDeleted(gone, info.Type, info.OldGroupPosition);
                }
                Pass();

                int now = holder > gone ? holder - 1 : holder;
                Assert.Equal(holder == gone ? "" : At(now, kept), Now());
                if (holder == gone) return;
                if (!switched) Assert.Same(vm.Pads[now].Macros[0], im.MacroRumbleOverrides[now].Owner);
                // The writers of both numbers hear of an effect and colors that move.
                if (now != holder) Assert.Equal(switched ? [] : new[] { now, holder }, told.Distinct().Order());

                SettingsManager.SlotEnabled[1 - now] = false;
                Pass();
                Assert.Equal(At(now, kept), Now());
                SettingsManager.SlotEnabled[1 - now] = true;
                told.Clear();
                SettingsManager.SlotEnabled[now] = false;
                Pass();
                Assert.Equal("", Now());
                Assert.Equal(switched ? [] : new[] { now, now }, told);
            }
            finally
            {
                manager.SetValue(input, null);
                (MacroTriggerEffectState.Changed, MacroKeyColorState.Changed) = (effects, colors);
                SourceCoercion.MouseCursorProvider = cursor;
                SourceCoercion.MouseCursorPointProvider = point;
            }
        }

        /// <summary>While the slots close up, the number a controller left
        /// still has its lights, and the controller that was deleted can be
        /// taken down there. Neither ends a color of the one that moved, held
        /// until the clear or with a time, also once its page was made anew and
        /// only the light it showed is left. A color of the number's own
        /// ends.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AColorThatMovedAlong_IsNotEndedAtTheNumberItLeft(bool held)
        {
            const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic;
            var im = new InputManager();
            var now = DateTime.UtcNow;
            var light = new DeviceSlotConfig
            {
                MacroOverride = (200, 0, 0, held ? MacroLightbarHoldMode.Sticky : MacroLightbarHoldMode.Reactive,
                    held ? new MacroItem { PadIndex = 2 } : null, now, now.AddMinutes(1), now.AddMinutes(1)),
            };
            var page = new Dictionary<Guid, DeviceSlotConfig> { [Guid.NewGuid()] = light };
            im._perDeviceSlotConfigs[2] = page;
            im._deviceSlotConfigs[2] = light;
            bool Ends() => (bool)typeof(InputManager).GetMethod("EndMacroColors", inside).Invoke(im, [2, null, true]);

            typeof(InputManager).GetMethod("MovePageSettings", inside).Invoke(im, [2, 1]);
            Assert.False(Ends());
            page.Clear();
            Assert.False(Ends());
            Assert.True(light.HasActiveMacroLightbarOverride);

            im._perDeviceSlotConfigs[1] = null;
            Assert.True(Ends());
            Assert.False(light.HasActiveMacroLightbarOverride);
        }

        // What the macros of a controller hold.
        private static string HeldAt(InputManager im, CursorControlService pointer, PadViewModel pad)
        {
            const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic;
            int i = pad.PadIndex;
            bool Pointer(string flag) => (bool)typeof(CursorControlService).GetField(flag, inside).GetValue(pointer);
            return string.Join(", ", new[]
            {
                im.MacroRumbleOverrides[i].IsActive ? "rumble" : null,
                im.MacroTriggerRumbleOverrides[i].IsActive ? "trigger rumble" : null,
                Pointer("_isPinned") && ((MacroItem)pointer.PinOwner).PadIndex == i ? "pin" : null,
                Pointer("_isClamped") && ((MacroItem)pointer.ClampOwner).PadIndex == i ? "region" : null,
                im.MacroTriggerEffects[i].Any ? "effect" : null,
                im.MacroKeyColors[i].Any ? "colors" : null,
                im.GyroEngagedFromMacro[i] ? "gyro" : null,
                ((bool[])typeof(InputManager).GetField("_macrosGateGyro", inside).GetValue(im))[i] ? "gyro gate" : null,
                pad.PerDeviceSlotConfigs.Values.Any(light => light.HasActiveMacroLightbarOverride) ? "light" : null,
            }.Where(held => held != null));
        }

        /// <summary>A rumble held until its stop, the pointer fixed in place or
        /// kept inside a region, the gyro turned on and a light bar color held
        /// until the clear go with their macro, when a profile brings its own
        /// macros and when the macro is deleted. The button of the old macro is
        /// still down at the switch and starts none of it again: the macros of
        /// the other profile are on another button. A rumble and a color with a time run it out. A profile
        /// with no macros of its own leaves the macros, and what they hold. One
        /// saved with a gap before the controller closes it as it is applied,
        /// and ends all of it too, also when no macro comes to either
        /// number.</summary>
        [Theory]
        [InlineData("another profile", false, "")]
        [InlineData("a profile with a gap", false, "")]
        [InlineData("a profile without macros", false, "rumble, trigger rumble, pin, region, gyro, gyro gate, light")]
        [InlineData("the macro deleted", false, "")]
        [InlineData("another profile", true, "rumble, trigger rumble, light")]
        public void WhatAMacroHolds_GoesWithIt(string how, bool timed, string stays)
        {
            const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic;
            var (vm, input, _, _, _, _) = ArrangePendingTopologyEdit();
            int at = how == "a profile with a gap" ? 1 : 0;
            var rumble = timed ? MacroRumbleHoldMode.Reactive : MacroRumbleHoldMode.Sticky;
            foreach (var (mode, steps) in new[]
            {
                // The pointer's steps turn it on and off by turns, so they run once.
                (MacroTriggerMode.OnPress, new[]
                {
                    new MacroAction { Type = MacroActionType.MouseFixPosition },
                    new MacroAction { Type = MacroActionType.MouseLimitRegion, LatchDirection = MacroLatchDirection.On },
                }),
                (MacroTriggerMode.WhileHeld, new[]
                {
                    new MacroAction { Type = MacroActionType.Rumble, RumbleHoldMode = rumble, RumbleStrengthLeft = 50, RumbleStrengthRight = 50, RumbleHoldMs = 5000, RumbleFadeMs = 5000 },
                    new MacroAction { Type = MacroActionType.RumbleTrigger, RumbleHoldMode = rumble, RumbleStrengthLeft = 50, RumbleStrengthRight = 50, RumbleHoldMs = 5000, RumbleFadeMs = 5000 },
                    new MacroAction { Type = MacroActionType.SetGyroEngaged, SetGyroEngagedMode = MacroSetGyroEngagedMode.On },
                    new MacroAction { Type = MacroActionType.LightbarColor, LightbarHoldMode = timed ? MacroLightbarHoldMode.Reactive : MacroLightbarHoldMode.Sticky, LightbarR = 200, LightbarHoldMs = 5000, LightbarFadeMs = 5000 },
                }),
            })
            {
                var macro = new MacroItem { PadIndex = at, TriggerButtons = Gamepad.A, TriggerMode = mode, RepeatMode = MacroRepeatMode.Once, ConsumeTriggerButtons = false };
                foreach (var step in steps) macro.Actions.Add(step);
                vm.Pads[at].Macros.Add(macro);
            }
            var (cursor, point) = (SourceCoercion.MouseCursorProvider, SourceCoercion.MouseCursorPointProvider);
            var im = new InputManager();
            using var pointer = new CursorControlService();
            var manager = typeof(InputService).GetField("_inputManager", inside);
            void Inside(object of, string method) => of.GetType().GetMethod(method, inside).Invoke(of, null);
            void EnginePass()
            {
                Inside(im, "UpdateGyroEngageStates");
                Inside(im, "EvaluateMacros");
            }
            void Lights()
            {
                for (int i = 0; i < 2; i++) im._perDeviceSlotConfigs[i] = vm.Pads[i].PerDeviceSlotConfigs;
            }
            try
            {
                manager.SetValue(input, im);
                Lights();
                im.CombinedOutputStates[at].Buttons = Gamepad.A;
                Inside(input, "SyncMacroSnapshots");
                for (int i = 0; i < 10; i++) EnginePass();
                Assert.Equal("rumble, trigger rumble, pin, region, gyro, gyro gate, light", HeldAt(im, pointer, vm.Pads[at]));

                var profile = input.SnapshotCurrentProfile();
                if (how == "the macro deleted") vm.Pads[0].Macros.Clear();
                else
                {
                    if (how == "a profile without macros") profile.Macros = null;
                    if (how == "another profile") foreach (var theirs in profile.Macros) theirs.TriggerButtons = Gamepad.B;
                    if (how == "a profile with a gap")
                    {
                        profile.SlotCreated[0] = false;
                        profile.Macros = [];
                    }
                    input.ApplyProfile(profile);
                    Assert.Equal(at == 0, SettingsManager.SlotCreated[1]);
                    // The colors go to the numbers after the closing up once
                    // passes run again, so none of a macro that is gone may
                    // come with them: the pass that ends such holds can be over.
                    if (at == 1) Assert.DoesNotContain("light", HeldAt(im, pointer, vm.Pads[0]));
                    Inside(input, "ResetRuntimeStateForProfileSwitch");
                }
                Lights();
                for (int i = 0; i < 6; i++) EnginePass();
                im.CombinedOutputStates[at].Buttons = 0;
                Inside(input, "SyncMacroSnapshots");
                EnginePass();
                Assert.Equal((stays, ""), (HeldAt(im, pointer, vm.Pads[0]), HeldAt(im, pointer, vm.Pads[1])));
            }
            finally
            {
                manager.SetValue(input, null);
                (SourceCoercion.MouseCursorProvider, SourceCoercion.MouseCursorPointProvider) = (cursor, point);
            }
        }

        /// <summary>A trigger effect held Until Stopped and key colors held
        /// Until Cleared go with their macro, when a profile brings its own
        /// macros and when the macro is deleted, as they do with their
        /// controller. Those that play for a time run it out. A profile with
        /// no macros of its own leaves the macros, and what they hold.</summary>
        [Theory]
        [InlineData("another profile", "right, 1F")]
        [InlineData("a profile without macros", "left, right, 1E, 1F")]
        [InlineData("the macro deleted", "right, 1F")]
        public void AHeldEffectAndHeldColors_GoWithTheirMacro(string how, string stays)
        {
            const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic;
            var (vm, input, _, _, _, _) = ArrangePendingTopologyEdit();
            var macro = new MacroItem { PadIndex = 0, TriggerButtons = Gamepad.A, RepeatMode = MacroRepeatMode.Once, ConsumeTriggerButtons = false };
            foreach (bool timed in new[] { false, true })
            {
                macro.Actions.Add(new MacroAction
                {
                    Type = MacroActionType.TriggerEffect, TriggerEffectMode = TriggerEffectCatalog.ResistanceMode, TriggerEffectMs = 60000,
                    TriggerEffectSide = timed ? MacroTriggerEffectSide.Right : MacroTriggerEffectSide.Left,
                    TriggerEffectHold = timed ? MacroTriggerEffectHold.Duration : MacroTriggerEffectHold.UntilStopped,
                });
                macro.Actions.Add(new MacroAction
                {
                    Type = MacroActionType.SetKeyColors, KeyColorTargets = timed ? "k1F" : "k1E", KeyColorStyle = MacroKeyColorStyle.Steady, KeyColorMs = 60000,
                    KeyColorHold = timed ? MacroKeyColorHold.Duration : MacroKeyColorHold.UntilCleared,
                });
            }
            vm.Pads[0].Macros.Add(macro);
            var im = new InputManager();
            var manager = typeof(InputService).GetField("_inputManager", inside);
            void Pass(bool held)
            {
                typeof(InputService).GetMethod("SyncMacroSnapshots", inside).Invoke(input, null);
                im.CombinedOutputStates[0].Buttons = held ? Gamepad.A : (ushort)0;
                typeof(InputManager).GetMethod("EvaluateMacros", inside).Invoke(im, null);
            }
            string Held()
            {
                im.MacroTriggerEffects[0].Read(Environment.TickCount64, out var left, out var right);
                return string.Join(", ", new[] { left != null ? "left" : null, right != null ? "right" : null }
                    .Concat(LitKeys(im, 0).Select(key => key.ToString("X2"))).Where(held => held != null));
            }
            try
            {
                manager.SetValue(input, im);
                for (int i = 0; i < 5; i++) Pass(held: i < 4);
                Assert.Equal("left, right, 1E, 1F", Held());

                var profile = input.SnapshotCurrentProfile();
                if (how == "the macro deleted") vm.Pads[0].Macros.Remove(macro);
                else
                {
                    if (how == "a profile without macros") profile.Macros = null;
                    input.ApplyProfile(profile);
                }
                Pass(held: false);
                Assert.Equal(stays, Held());
            }
            finally
            {
                manager.SetValue(input, null);
            }
        }

        // The keys the key colors of a controller light.
        private static SortedSet<ushort> LitKeys(InputManager im, int slot)
        {
            var keys = new SortedSet<ushort>();
            for (var frame = im.MacroKeyColors[slot].Compose(null, Environment.TickCount64); frame != null; frame = frame.Under)
                keys.UnionWith(frame.Keys.Keys);
            return keys;
        }

        /// <summary>Key colors held until they are cleared are known by their
        /// step, which starts them over in place when it runs again. The steps
        /// of every controller are made anew when one is deleted, also of the
        /// ones before it, so a step changed afterward still replaces its own
        /// colors and leaves none of the old keys lit.</summary>
        [Theory]
        [InlineData(1, 0)]
        [InlineData(0, 1)]
        public void HeldKeyColors_StartOverInPlace_AfterAControllerIsDeleted(int holder, int gone)
        {
            const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic;
            var (vm, input, _, devices, _, _) = ArrangePendingTopologyEdit();
            Assert.Equal(2, devices.CreateSlot()); // one behind each deleted one, so the controllers close up
            var macro = new MacroItem { PadIndex = holder, TriggerButtons = Gamepad.A, RepeatMode = MacroRepeatMode.Once, ConsumeTriggerButtons = false };
            macro.Actions.Add(new MacroAction
            {
                Type = MacroActionType.SetKeyColors, KeyColorTargets = "k11,k1E,k1F,k20",
                KeyColorStyle = MacroKeyColorStyle.Steady, KeyColorHold = MacroKeyColorHold.UntilCleared, LightbarR = 255,
            });
            vm.Pads[holder].Macros.Add(macro);
            var im = new InputManager();
            var manager = typeof(InputService).GetField("_inputManager", inside);
            void Press(int at)
            {
                typeof(InputService).GetMethod("SyncMacroSnapshots", inside).Invoke(input, null);
                for (int pass = 0; pass < 4; pass++)
                {
                    im.CombinedOutputStates[at].Buttons = pass < 3 ? Gamepad.A : (ushort)0;
                    typeof(InputManager).GetMethod("EvaluateMacros", inside).Invoke(im, null);
                }
            }
            string Lit(int at) => string.Join(" ", LitKeys(im, at).Select(key => key.ToString("X2")));
            try
            {
                manager.SetValue(input, im);
                Press(holder);
                Assert.Equal("11 1E 1F 20", Lit(holder));

                var info = devices.DeleteSlot(gone);
                input.OnSlotDeleted(gone, info.Type, info.OldGroupPosition);
                int now = holder > gone ? holder - 1 : holder;
                Assert.Equal("11 1E 1F 20", Lit(now));

                vm.Pads[now].Macros[0].Actions[0].KeyColorTargets = "k02,k03,k04";
                Press(now);
                Assert.Equal("02 03 04", Lit(now));
            }
            finally
            {
                manager.SetValue(input, null);
            }
        }

        /// <summary>What a button toggled goes with its controller the same way:
        /// the gyro, by its engage button and by its activation, and the
        /// trigger routes of its device. A deleted controller's end with it,
        /// and the next one at its number takes none of them over. A controller
        /// that moves up keeps its own. Its button, held all the while, flips
        /// none of them back, and the gyro does not re-center. The engine's
        /// passes go on meanwhile, before the controllers close up as well, and
        /// find all of it at the one number or at the other. A press before the
        /// rest of the settings has closed up counts.</summary>
        [Theory]
        [InlineData(1, 1, false)]
        [InlineData(2, 2, false)]
        [InlineData(1, 0, false)]
        [InlineData(2, 0, false)]
        [InlineData(2, 1, false)]
        [InlineData(0, 1, false)]
        [InlineData(1, 0, true)]
        [InlineData(2, 1, true)]
        [InlineData(0, 1, true)]
        public void WhatAButtonToggled_GoesWithAController(int holder, int gone, bool pressed)
        {
            const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic;
            const string everything = "gyro, activation, left route, right route";
            var (vm, input, _, devices, remote, _) = ArrangePendingTopologyEdit();
            var third = new Guid("55555555-5555-5555-5555-555555555555");
            AddDevice(third, "Source C");
            Assert.Equal(2, devices.CreateSlot());
            Assign(third, 2);
            input.RefreshDeviceList();
            var sources = new[] { remote.InstanceGuid, OtherGuid, third };
            foreach (var pad in vm.Pads.Take(3))
            {
                pad.GyroAimEngageButton = pad.LeftTriggerRouteActivator = pad.RightTriggerRouteActivator = "Button 3";
                pad.GyroAimEngageMode = pad.LeftTriggerRouteActivatorMode = pad.RightTriggerRouteActivatorMode = "Toggle";
                pad.GyroActivation = "Base=Toggle,Any,Button 3";
                pad.GyroRecenterOnEngage = true;
                pad.LeftTriggerRouteSource = pad.RightTriggerRouteSource = "MaxOfBoth";
            }
            input.SnapshotCurrentProfile(); // the pages' values reach the settings of the devices

            var (button, recenter) = (SourceCoercion.ButtonHeldProvider, InputManager.GyroRecenterApply);
            var im = new InputManager();
            var manager = typeof(InputService).GetField("_inputManager", inside);
            var recentered = new List<int>();
            var held = Guid.Empty;
            void Settle(bool readSettings = false)
            {
                if (readSettings)
                    foreach (string tick in new[] { "_gyroEngageCfgRefreshTick", "_triggerRouteCfgRefreshTick" })
                        typeof(InputManager).GetField(tick, inside).SetValue(im, 0L);
                typeof(InputManager).GetMethod("UpdateGyroEngageStates", inside).Invoke(im, null);
                typeof(InputManager).GetMethod("UpdateTriggerRouteEngageStates", inside).Invoke(im, null);
            }
            string ToggledAt(int i) => string.Join(", ", new[]
            {
                im.GyroEngagedFromButton[i] ? "gyro" : null,
                SettingsManager.SlotCreated[i] && im.GyroActivationOn[i] ? "activation" : null,
                im.TriggerRouteEngagedLeft[i] ? "left route" : null,
                im.TriggerRouteEngagedRight[i] ? "right route" : null,
            }.Where(on => on != null));
            string Now() => string.Join("; ", Enumerable.Range(0, InputManager.MaxPads).Where(i => ToggledAt(i) != "").Select(i => $"{i}: {ToggledAt(i)}"));
            try
            {
                manager.SetValue(input, im);
                InputManager.GyroRecenterApply = recentered.Add;
                SourceCoercion.ButtonHeldProvider = (_, _, slot) => SettingsManager.FindSettingByInstanceGuidAndSlot(held, slot) != null;
                Settle();
                Assert.Equal("", Now());
                held = sources[holder];
                Settle();
                Assert.Equal($"{holder}: {everything}", Now());
                Assert.Equal(new[] { holder }, recentered);

                int now = holder > gone ? holder - 1 : holder;
                string kept = holder == gone ? "" : $"{holder}: {everything}";
                var wrong = new List<string>();
                bool again = false;
                void Meanwhile()
                {
                    Settle(readSettings: true);
                    if (Now() != kept) wrong.Add(Now());
                }
                foreach (var pad in vm.Pads)
                    pad.PropertyChanged += (_, _) =>
                    {
                        if (!InputService.VmMappingsStale) return;
                        Meanwhile();
                        if (!pressed || again) return;
                        again = true;
                        held = Guid.Empty;
                        Settle();
                        held = sources[holder];
                        Settle();
                        kept = "";
                    };
                recentered.Clear();
                var info = devices.DeleteSlot(gone);
                if (holder != gone)
                {
                    Meanwhile();
                    kept = $"{now}: {everything}";
                }
                input.OnSlotDeleted(gone, info.Type, info.OldGroupPosition);
                Assert.Equal(pressed, again);
                Assert.Empty(wrong);
                Assert.Empty(recentered);
                if (holder == gone) held = Guid.Empty;
                if (gone == 2)
                {
                    // The next controller made takes the number.
                    Assert.Equal(2, devices.CreateSlot());
                    Assign(third, 2).SetPadSetting(SettingsManager.FindSettingByInstanceGuidAndSlot(OtherGuid, 1).GetPadSetting().CloneDeep());
                }
                Settle(readSettings: gone == 2);
                Assert.Equal(kept, Now());
                Assert.Empty(recentered);

                held = Guid.Empty;
                Settle();
                Assert.Equal(kept, Now());
                if (holder == gone) return;
                held = sources[holder];
                Settle();
                Assert.Equal(pressed ? $"{now}: {everything}" : "", Now());
            }
            finally
            {
                manager.SetValue(input, null);
                (SourceCoercion.ButtonHeldProvider, InputManager.GyroRecenterApply) = (button, recenter);
            }
        }

        /// <summary>The gyro stays as a macro set it while the controllers
        /// close up. The engine's passes read the settings at the new numbers
        /// already. A gyro that was turned off aims in none of them, and one
        /// that was turned on is off in none of them, which would re-center
        /// it.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TheGyroAMacroSet_StaysAsItIs_WhileTheControllersCloseUp(bool on)
        {
            const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic;
            var (vm, input, _, devices, _, _) = ArrangePendingTopologyEdit();
            foreach (var pad in vm.Pads.Take(2))
            {
                // Without an engage button the gyro is on until a macro sets it.
                pad.GyroAimEngageButton = on ? "Button 3" : "";
                pad.GyroRecenterOnEngage = true;
            }
            var macro = new MacroItem { PadIndex = 1, TriggerButtons = Gamepad.A, RepeatMode = MacroRepeatMode.Once, ConsumeTriggerButtons = false };
            macro.Actions.Add(new MacroAction
            {
                Type = MacroActionType.SetGyroEngaged, SetGyroEngagedMode = on ? MacroSetGyroEngagedMode.On : MacroSetGyroEngagedMode.Off,
            });
            vm.Pads[1].Macros.Add(macro);
            input.SnapshotCurrentProfile(); // the pages' values reach the settings of the devices

            var (button, recenter) = (SourceCoercion.ButtonHeldProvider, InputManager.GyroRecenterApply);
            var im = new InputManager();
            var manager = typeof(InputService).GetField("_inputManager", inside);
            var recentered = new List<int>();
            void Pass()
            {
                typeof(InputManager).GetField("_gyroEngageCfgRefreshTick", inside).SetValue(im, 0L);
                typeof(InputManager).GetMethod("UpdateGyroEngageStates", inside).Invoke(im, null);
                typeof(InputManager).GetMethod("EvaluateMacros", inside).Invoke(im, null);
            }
            try
            {
                manager.SetValue(input, im);
                InputManager.GyroRecenterApply = recentered.Add;
                SourceCoercion.ButtonHeldProvider = (_, _, _) => false;
                typeof(InputService).GetMethod("SyncMacroSnapshots", inside).Invoke(input, null);
                Pass();
                im.CombinedOutputStates[1].Buttons = Gamepad.A;
                Pass();
                im.CombinedOutputStates[1].Buttons = 0;
                Pass();
                Assert.Equal((!on, on), (im.IsGyroEngaged(0), im.IsGyroEngaged(1)));
                recentered.Clear();

                var seen = new List<bool>();
                foreach (var pad in vm.Pads)
                    pad.PropertyChanged += (_, _) =>
                    {
                        if (!InputService.VmMappingsStale) return;
                        Pass();
                        if (SettingsManager.FindSettingByInstanceGuidAndSlot(OtherGuid, 0) != null) seen.Add(im.IsGyroEngaged(0));
                    };
                var info = devices.DeleteSlot(0);
                input.OnSlotDeleted(0, info.Type, info.OldGroupPosition);
                Pass();
                seen.Add(im.IsGyroEngaged(0));

                Assert.True(seen.Count > 1);
                Assert.Equal(new[] { on }, seen.Distinct());
                Assert.Empty(recentered);
            }
            finally
            {
                manager.SetValue(input, null);
                (SourceCoercion.ButtonHeldProvider, InputManager.GyroRecenterApply) = (button, recenter);
            }
        }

        /// <summary>What a row keeps from pass to pass goes with its controller
        /// too: a Toggle that is on, the values of a Ramp and of an Incremental
        /// source, the level a stick trimmed, a press that lasts until its
        /// input is below a lower threshold, and the aim of a remote that lost
        /// sight of the bar. A deleted controller's end with it, and the next
        /// one at its number starts without them. A controller before the
        /// deleted one keeps its own all the while. The engine's passes go on
        /// meanwhile, before the controllers close up as well, and find all of
        /// it at the one number or at the other. A press before the rest of the
        /// settings has closed up counts.</summary>
        [Theory]
        [InlineData(1, 1, false)]
        [InlineData(2, 2, false)]
        [InlineData(1, 0, false)]
        [InlineData(2, 0, false)]
        [InlineData(2, 1, false)]
        [InlineData(0, 1, false)]
        [InlineData(1, 0, true)]
        [InlineData(2, 1, true)]
        [InlineData(0, 1, true)]
        public void WhatARowKeeps_GoesWithAController(int holder, int gone, bool pressed)
        {
            const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic;
            const string values = "ramp, sticky, trim, level, aim";
            var (vm, input, devices, sources) = ArrangeThreeControllers();

            // Every controller has the same rows. The first four read any
            // device, the other two the controller's own.
            void Rows(int slot)
            {
                string device = sources[slot].ToString();
                var set = new MappingSet();
                void Row(string target, string combine, params MappingSource[] from) => set.Rows.Add(new MappingRow
                {
                    Target = target, LayerMask = "Base", CombineMode = combine, TrimResetOnRelease = false, Sources = from.ToList(),
                });
                Row("ButtonA", "", new MappingSource { DeviceGuid = "", Kind = "Toggle", Descriptor = "Button 3" });
                Row("LeftThumbAxisX", "", new MappingSource { DeviceGuid = "", Kind = "Ramped", ParamUp = "Button 4", ParamAttackTime = 0.5, ParamAutocenter = false });
                Row("RightTrigger", "", new MappingSource { DeviceGuid = "", Kind = "Incremental", ParamUp = "Button 4", ParamRate = 2 });
                Row("LeftTrigger", "StickTrim", new MappingSource { DeviceGuid = "", Descriptor = "Button 5" }, new MappingSource { DeviceGuid = "", Descriptor = "Axis 1" });
                Row("LeftShoulder", "", new MappingSource { DeviceGuid = device, Descriptor = BoundedReads.Level(60, 40, false, "-", BoundedGate.None, "Axis 2") });
                Row("RightThumbAxisY", "", new MappingSource { DeviceGuid = device, Descriptor = "IR Pointer Y" });
                SettingsManager.SlotMappingSets[slot] = set;
                InputService.RefreshMappingsToViewModel(vm.Pads[slot]);
            }
            for (int i = 0; i < 3; i++) Rows(i);
            var states = sources.Select(source =>
            {
                var state = new CustomInputState();
                foreach (int stick in new[] { 0, 1, 3, 4 }) state.Axis[stick] = 32768;
                state.Buttons[5] = true; // the trimmed row is on all the while
                SettingsManager.UserDevices.Items.Single(d => d.InstanceGuid == source).InputState = state;
                return state;
            }).ToArray();

            var im = new InputManager();
            var manager = typeof(InputService).GetField("_inputManager", inside);
            double clock = 1;
            void Pass()
            {
                clock += 0.1;
                SourceCoercion.BeginPollFrame();
                for (int i = 0; i < 3; i++) BoundedReads.StepPulls(sources[i], sources[i].ToString(), states[i], (long)(clock * 1000));
                foreach (string step in new[] { "UpdateOutputStates", "CombineOutputStates" })
                    typeof(InputManager).GetMethod(step, inside).Invoke(im, null);
            }
            string KeptAt(int i)
            {
                var pad = im.CombinedOutputStates[i];
                return string.Join(", ", new[]
                {
                    pad.IsButtonPressed(Gamepad.A) ? "toggle" : null,
                    pad.ThumbLX > 10000 ? "ramp" : null,
                    pad.RightTrigger > 20000 ? "sticky" : null,
                    pad.LeftTrigger is > 20000 and < 55000 ? "trim" : null,
                    pad.IsButtonPressed(Gamepad.LEFT_SHOULDER) ? "level" : null,
                    Math.Abs((int)pad.ThumbRY) > 10000 ? "aim" : null,
                }.Where(kept => kept != null));
            }
            string Now() => string.Join("; ", Enumerable.Range(0, InputManager.MaxPads)
                .Where(i => SettingsManager.SlotCreated[i] && KeptAt(i) != "").Select(i => $"{i}: {KeptAt(i)}"));
            try
            {
                InputManager.ClearSourceKindRuntime();
                InputManager.FrameSecondsForTest = () => clock;
                manager.SetValue(input, im);
                Pass();
                Pass();
                Assert.Equal("", Now());
                var own = states[holder];
                own.Buttons[3] = own.Buttons[4] = true;
                own.Axis[1] = 65535;
                own.Axis[2] = 52428; // past the level that presses
                (own.Ir.Detected, own.Ir.Y) = (true, 0.5f);
                for (int i = 0; i < 3; i++) Pass();
                own.Buttons[3] = own.Buttons[4] = false;
                own.Axis[1] = 32768;
                own.Axis[2] = 32767; // short of it, and past the one that lets go
                own.Ir.Detected = false;
                Pass();
                Assert.Equal($"{holder}: toggle, {values}", Now());

                int now = holder > gone ? holder - 1 : holder;
                string kept = holder == gone ? "" : $"{holder}: toggle, {values}";
                var wrong = new List<string>();
                bool again = false;
                void Meanwhile()
                {
                    Pass();
                    if (Now() != kept) wrong.Add(Now());
                }
                foreach (var pad in vm.Pads)
                    pad.PropertyChanged += (_, _) =>
                    {
                        if (!InputService.VmMappingsStale) return;
                        Meanwhile();
                        if (!pressed || again) return;
                        again = own.Buttons[3] = true;
                        Pass();
                        own.Buttons[3] = false;
                        kept = $"{now}: {values}";
                    };
                var info = devices.DeleteSlot(gone);
                Meanwhile();
                if (holder != gone) kept = $"{now}: toggle, {values}";
                input.OnSlotDeleted(gone, info.Type, info.OldGroupPosition);
                Assert.Equal(pressed, again);
                Assert.Empty(wrong);
                Pass();
                Pass();
                if (gone == 2)
                {
                    // The next controller made takes the number.
                    Assert.Equal(2, devices.CreateSlot());
                    Assign(sources[2], 2);
                    Rows(2);
                }
                Pass();
                Pass();
                Assert.Equal(kept, Now());
            }
            finally
            {
                manager.SetValue(input, null);
                InputManager.FrameSecondsForTest = null;
                InputManager.ClearSourceKindRuntime();
            }
        }

        /// <summary>Some rows are read by one type of controller alone: keys,
        /// notes, the buttons of a VR controller and those of an Extended layout
        /// past the gamepad's. A Toggle on one goes with its controller past a
        /// deleted one of another type. Every pass finds the controller's own
        /// type, preset and settings with it, so the Toggle is on until the
        /// press that ends it, which counts while the controllers close
        /// up.</summary>
        [Theory]
        [InlineData(VirtualControllerType.KeyboardMouse, "KbmKey41", "KeyboardOnly")]
        [InlineData(VirtualControllerType.Midi, "MidiNote15", "20 notes")]
        [InlineData(VirtualControllerType.Vr, "VrRA", "")]
        [InlineData(VirtualControllerType.Extended, "RawBtn15", "20 buttons")]
        public void AToggleOnlyItsTypeReads_GoesWithAController(VirtualControllerType type, string target, string setting)
        {
            const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic;
            var vrOrder = SettingsManager.VrSlotOrder;
            SettingsManager.VrSlotOrder = new List<int>();
            var im = new InputManager();
            var manager = typeof(InputService).GetField("_inputManager", inside);
            var (vm, input, _, devices, _, _) = ArrangePendingTopologyEdit();
            var state = new CustomInputState();
            SettingsManager.UserDevices.Items.Single(d => d.InstanceGuid == OtherGuid).InputState = state;
            double clock = 1;
            void Pass()
            {
                clock += 0.1;
                foreach (string step in new[] { "UpdateOutputStates", "CombineOutputStates" })
                    typeof(InputManager).GetMethod(step, inside).Invoke(im, null);
            }
            void UiPass() => typeof(InputService).GetMethod("SyncViewModelToPadSettings", inside).Invoke(input, null);
            bool On(int i) => type switch
            {
                VirtualControllerType.KeyboardMouse => im.CombinedKbmRawStates[i].GetKey(0x41),
                VirtualControllerType.Midi => im.CombinedMidiRawStates[i].Notes is { Length: > 15 } notes && notes[15],
                VirtualControllerType.Vr => (im.CombinedVrRawStates[i].Right.Buttons & 2) != 0,
                _ => im.CombinedRawHidStates[i].IsButtonPressed(15),
            };
            string Setting(int i) => type switch
            {
                VirtualControllerType.KeyboardMouse => im._kbmConfigs[i].Surfaces,
                VirtualControllerType.Midi => $"{im._midiConfigs[i].NoteCount} notes",
                VirtualControllerType.Extended => $"{im.SlotCustomLayouts[i].Buttons} buttons",
                _ => "",
            };
            string Now(int i) => $"{(On(i) ? "on" : "off")}, {im.SlotControllerTypes[i]}, {im.SlotProfileIds[i]}, {Setting(i)}";
            try
            {
                InputManager.ClearSourceKindRuntime();
                InputManager.FrameSecondsForTest = () => clock;
                manager.SetValue(input, im);
                var page = vm.Pads[1];
                page.OutputType = type;
                SettingsManager.SlotOrders.MoveToGroupTail(1, VirtualControllerType.Xbox, type);
                if (type == VirtualControllerType.KeyboardMouse) page.KbmConfig.Surfaces = "KeyboardOnly";
                if (type == VirtualControllerType.Midi) page.MidiConfig.NoteCount = 20;
                if (type == VirtualControllerType.Extended) page.ExtendedConfig.ButtonCount = 20;
                var set = SettingsManager.SlotMappingSets[1] = new MappingSet();
                set.Rows.Add(new MappingRow
                {
                    Target = target, LayerMask = "Base",
                    Sources = new() { new MappingSource { DeviceGuid = "", Kind = "Toggle", Descriptor = "Button 3" } },
                });
                InputService.RefreshMappingsToViewModel(page);
                UiPass();
                Pass();
                string off = Now(1);
                Assert.Equal($"off, {type}, {page.ProfileId}, {setting}", off);
                state.Buttons[3] = true;
                Pass();
                state.Buttons[3] = false;
                Pass();
                string kept = "on" + off[3..];
                Assert.Equal(kept, Now(1));

                var wrong = new List<string>();
                int passes = 0;
                foreach (var pad in vm.Pads)
                    pad.PropertyChanged += (_, _) =>
                    {
                        if (!InputService.VmMappingsStale) return;
                        Pass();
                        if (Now(0) != kept) wrong.Add(Now(0));
                        if (++passes != 3) return;
                        state.Buttons[3] = true;
                        Pass();
                        state.Buttons[3] = false;
                        kept = off;
                    };
                var info = devices.DeleteSlot(0);
                input.OnSlotDeleted(0, info.Type, info.OldGroupPosition);
                Assert.True(passes > 3);
                Assert.Empty(wrong);
                UiPass();
                Pass();
                Assert.Equal(off, Now(0));
                state.Buttons[3] = true;
                Pass();
                Assert.True(On(0));
            }
            finally
            {
                manager.SetValue(input, null);
                InputManager.FrameSecondsForTest = null;
                InputManager.ClearSourceKindRuntime();
                SettingsManager.VrSlotOrder = vrOrder;
            }
        }

        /// <summary>While the controllers close up the engine reads copies of
        /// what the pages set for MIDI, for keyboard and mouse and for the
        /// lights. Right after it reads the pages' own again, before a UI pass,
        /// so the color a macro gives a light bar reaches the page. A virtual
        /// controller made in that moment takes the lights of the device its
        /// page shows, not of the one that the deleted controller had.</summary>
        [Fact]
        public void TheEngineReadsThePagesOwnSettings_OnceTheControllersClosedUp()
        {
            const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic;
            var manager = typeof(InputService).GetField("_inputManager", inside);
            var (vm, input, _, devices, _, _) = ArrangePendingTopologyEdit();
            var im = new InputManager();
            try
            {
                manager.SetValue(input, im);
                typeof(InputService).GetMethod("SyncViewModelToPadSettings", inside).Invoke(input, null);
                var info = devices.DeleteSlot(0);
                input.OnSlotDeleted(0, info.Type, info.OldGroupPosition);

                for (int i = 0; i < vm.Pads.Count; i++)
                {
                    Assert.Same(vm.Pads[i].MidiConfig, im._midiConfigs[i]);
                    Assert.Same(vm.Pads[i].KbmConfig, im._kbmConfigs[i]);
                    Assert.Same(vm.Pads[i].PerDeviceSlotConfigs, im._perDeviceSlotConfigs[i]);
                    Assert.Same(vm.Pads[i].DeviceConfig, im._deviceSlotConfigs[i]);
                }
            }
            finally { manager.SetValue(input, null); }
        }

        /// <summary>The pose a lean or a tilt is read against goes with its
        /// controller, and so does the estimate a tilt is read from. The stick
        /// and the button stay where the hands hold them, in every pass, instead
        /// of taking the pose of that moment for the resting one. A deleted
        /// controller takes it along, also while the engine is stopped: the next
        /// controller at the number reads the device from the pose it rests in
        /// then.</summary>
        [Theory]
        [InlineData(SourceCoercion.GyroLeanXDescriptor, false, true)]
        [InlineData(SourceCoercion.GyroTiltXDescriptor, false, true)]
        [InlineData(SourceCoercion.MotionLeanDescriptor, false, true)]
        [InlineData(SourceCoercion.GyroLeanXDescriptor, true, true)]
        [InlineData(SourceCoercion.GyroTiltXDescriptor, true, true)]
        [InlineData(SourceCoercion.MotionLeanDescriptor, true, true)]
        [InlineData(SourceCoercion.GyroLeanXDescriptor, true, false)]
        [InlineData(SourceCoercion.MotionLeanDescriptor, true, false)]
        public void TheRestingPoseOfALean_GoesWithAController(string lean, bool deleted, bool running)
        {
            const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic;
            var (vm, input, _, devices, _, _) = ArrangePendingTopologyEdit();
            var sensors = new WebControllerDevice(Guid.NewGuid().ToString(), "Motion Input") { HasGyro = true, HasAccel = true };
            sensors.SetConnected(true);
            var device = SettingsManager.UserDevices.Items.Single(d => d.InstanceGuid == OtherGuid);
            (device.Device, device.HasGyro, device.HasAccel, device.InputState) = (sensors, true, true, new CustomInputState());
            void Rows()
            {
                var set = SettingsManager.SlotMappingSets[1] = new MappingSet();
                foreach (string target in new[] { "LeftThumbAxisX", "ButtonA" })
                    set.Rows.Add(new MappingRow
                    {
                        Target = target, LayerMask = "Base",
                        Sources = new() { new MappingSource { DeviceGuid = "", Descriptor = lean, ParamTiltRangeDeg = 25, DeadZone = target == "ButtonA" ? 10 : 0 } },
                    });
                InputService.RefreshMappingsToViewModel(vm.Pads[1]);
            }
            Rows();

            var (gravity, tilt) = (SourceCoercion.GravityProvider, SourceCoercion.GyroTiltGravityProvider);
            var (bias, tuning) = (SourceCoercion.GyroBiasProvider, SourceCoercion.GyroTuningProvider);
            var im = new InputManager();
            var manager = typeof(InputService).GetField("_inputManager", inside);
            double clock = 1;
            float degrees = 0;
            void Pass(float turned = 0)
            {
                clock += 0.004;
                degrees += turned;
                float angle = degrees * MathF.PI / 180;
                var state = device.InputState;
                state.Gyro[2] = -turned * MathF.PI / 180 / 0.004f;
                (state.Accel[0], state.Accel[1]) = (-MathF.Sin(angle) * 9.81f, MathF.Cos(angle) * 9.81f);
                im.UpdateGyroTiltGravity(device, device.Device, state, (long)(clock * System.Diagnostics.Stopwatch.Frequency));
                foreach (string step in new[] { "UpdateOutputStates", "CombineOutputStates" })
                    typeof(InputManager).GetMethod(step, inside).Invoke(im, null);
            }
            string Now(int i) => $"{im.CombinedOutputStates[i].ThumbLX}, {im.CombinedOutputStates[i].IsButtonPressed(Gamepad.A)}";
            try
            {
                InputManager.ClearSourceKindRuntime();
                InputManager.FrameSecondsForTest = () => clock;
                SourceCoercion.GravityProvider = _ => (device.InputState.Accel[0], device.InputState.Accel[1], device.InputState.Accel[2]);
                SourceCoercion.GyroTiltGravityProvider = im.ReadGyroTiltGravity;
                SourceCoercion.GyroBiasProvider = (_, _) => (0f, 0f, 0f);
                SourceCoercion.GyroTuningProvider = (_, _) => new SourceCoercion.GyroTuning { Grip = "Pointing" };
                manager.SetValue(input, im);
                Pass();
                Pass();
                Assert.Equal("0, False", Now(1));
                for (int i = 0; i < 100; i++) Pass(turned: 0.36f);
                Pass();
                string held = Now(1);
                Assert.True(Math.Abs((int)im.CombinedOutputStates[1].ThumbLX) > 5000, held);
                Assert.EndsWith(", True", held);

                if (deleted)
                {
                    if (!running) manager.SetValue(input, null);
                    var last = devices.DeleteSlot(1);
                    input.OnSlotDeleted(1, last.Type, last.OldGroupPosition);
                    manager.SetValue(input, im);
                    Assert.Equal(1, devices.CreateSlot());
                    Assign(OtherGuid, 1);
                    Rows();
                    Pass();
                    Pass();
                    Assert.Equal("0, False", Now(1));
                    return;
                }
                var seen = new List<string>();
                foreach (var pad in vm.Pads)
                    pad.PropertyChanged += (_, _) =>
                    {
                        if (!InputService.VmMappingsStale) return;
                        Pass();
                        seen.Add(Now(0));
                    };
                var info = devices.DeleteSlot(0);
                input.OnSlotDeleted(0, info.Type, info.OldGroupPosition);
                Pass();
                seen.Add(Now(0));
                Assert.True(seen.Count > 1);
                Assert.Equal(new[] { held }, seen.Distinct());
            }
            finally
            {
                manager.SetValue(input, null);
                InputManager.FrameSecondsForTest = null;
                InputManager.ClearSourceKindRuntime();
                (SourceCoercion.GravityProvider, SourceCoercion.GyroTiltGravityProvider) = (gravity, tilt);
                (SourceCoercion.GyroBiasProvider, SourceCoercion.GyroTuningProvider) = (bias, tuning);
                sensors.Dispose();
            }
        }

        /// <summary>A macro's trigger, a menu and a layer button read a mouse's
        /// travel on a wheel of their controller's. It goes along as a row's own
        /// does, and stays where it was scrolled to.</summary>
        [Fact]
        public void TheWheelAMacroReads_GoesWithAController()
        {
            var (_, input, devices, sources) = ArrangeThreeControllers();
            var position = SourceCoercion.TravelPositionProvider;
            var wheel = new MappingSource { Kind = "Direct", Descriptor = SourceCoercion.WheelTravelDescriptor };
            float Read(int slot, int scrolled)
            {
                var state = new CustomInputState { MouseRawWheel = scrolled };
                state.Axis[0] = state.Axis[1] = state.Axis[2] = 32767;
                return SourceCoercion.EvaluateForBipolarAxisTarget(state, wheel, slot, false, sources[1].ToString());
            }
            try
            {
                SourceCoercion.TravelPositionProvider = InputManager.TravelPosition;
                InputManager.MarkPollThread();
                for (int i = 0; i < 3; i++) InputManager.BeginTravelReadPass();
                Assert.Equal(0f, Read(1, 0), 4);
                InputManager.BeginTravelReadPass();
                Assert.Equal(0.6f, Read(1, 1200), 4);

                var info = devices.DeleteSlot(0);
                input.OnSlotDeleted(0, info.Type, info.OldGroupPosition);
                InputManager.BeginTravelReadPass();
                Assert.Equal((0.6f, 0f), (MathF.Round(Read(0, 0), 4), MathF.Round(Read(1, 0), 4)));
            }
            finally
            {
                SourceCoercion.TravelPositionProvider = position;
            }
        }

        /// <summary>The player number goes by the order of the controllers,
        /// which can be dragged. While they close up, no pass finds one with
        /// the number of another.</summary>
        [Fact]
        public void APlayerNumberStaysRight_WhileTheControllersCloseUp()
        {
            var (vm, input, devices, sources) = ArrangeThreeControllers();
            SettingsManager.SlotOrders.MoveWithinGroup(VirtualControllerType.Xbox, 2, 0);
            Assert.Equal(new[] { 2, 0, 1 }, SettingsManager.XboxSlotOrder);
            string Players() => string.Join(", ", sources.Skip(1).Select(source =>
                SettingsManager.SlotOrders.GetGlobalSlotNumber(SettingsManager.GetAssignedSlots(source).Single())));
            Assert.Equal("3, 1", Players());

            var seen = new List<string>();
            foreach (var pad in vm.Pads)
                pad.PropertyChanged += (_, _) => { if (InputService.VmMappingsStale) seen.Add(Players()); };
            var info = devices.DeleteSlot(0);
            seen.Add(Players());
            input.OnSlotDeleted(0, info.Type, info.OldGroupPosition);
            seen.Add(Players());
            Assert.True(seen.Count > 2);
            Assert.Equal(new[] { "2, 1" }, seen.Distinct());
        }

        /// <summary>Every store of a row's state is keyed by its controller's
        /// number and moves with it, the ones of a source kind made later
        /// too.</summary>
        [Fact]
        public void EveryStateOfARow_MovesToTheNewNumber()
        {
            var runtime = new SourceKindRuntime();
            var stores = typeof(SourceKindRuntime).GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
                .Where(store => store.FieldType.IsGenericType && store.FieldType.GetGenericTypeDefinition() == typeof(Dictionary<,>)
                    && store.FieldType.GetGenericArguments()[0] is { IsGenericType: true } key && key.GetGenericArguments()[0] == typeof(int))
                .ToList();
            Assert.True(stores.Count >= 11, string.Join(", ", stores.Select(store => store.Name)));
            object Key(FieldInfo store, int slot)
            {
                var key = store.FieldType.GetGenericArguments()[0];
                return key.GetGenericArguments().Length == 3
                    ? Activator.CreateInstance(key, slot, "LeftThumbAxisX", 0)
                    : Activator.CreateInstance(key, slot, "LeftThumbAxisX", "Base", 0);
            }
            foreach (var store in stores)
            {
                var value = store.FieldType.GetGenericArguments()[1];
                ((System.Collections.IDictionary)store.GetValue(runtime)).Add(Key(store, 2), value.IsValueType ? Activator.CreateInstance(value) : null);
            }

            runtime.MoveSlot(2, 1);
            foreach (var store in stores)
            {
                var moved = (System.Collections.IDictionary)store.GetValue(runtime);
                Assert.True(moved.Count == 1 && moved.Contains(Key(store, 1)), store.Name);
            }
        }

        /// <summary>Three Xbox controllers with a device on each.</summary>
        internal static (MainViewModel Vm, InputService Input, DeviceService Devices, Guid[] Sources) ArrangeThreeControllers()
        {
            var (vm, input, _, devices, remote, _) = ArrangePendingTopologyEdit();
            var third = new Guid("55555555-5555-5555-5555-555555555555");
            AddDevice(third, "Source C");
            Assert.Equal(2, devices.CreateSlot());
            Assign(third, 2);
            input.RefreshDeviceList();
            return (vm, input, devices, new[] { remote.InstanceGuid, OtherGuid, third });
        }

        /// <summary>A settings file read again can have fewer controllers too,
        /// and what the macros of the others hold ends.</summary>
        [Fact]
        public void AReloadOfTheSettings_EndsWhatAMissingControllersMacrosHold()
        {
            string text = File.ReadAllText(Path.Combine(RepoRoot(), "PadForge.App", "MainWindow.xaml.cs"));
            int at = text.IndexOf("_settingsService.Reload();", StringComparison.Ordinal);
            Assert.Contains("_inputService.EndHoldsOfMissingControllers();", text.Substring(at, 300));
        }

        /// <summary>The window follows the open page's controller to its new
        /// number, after the slots closed up, and leaves a page whose
        /// controller a profile took away.</summary>
        [Fact]
        public void TheOpenPageFollowsItsController()
        {
            string text = File.ReadAllText(Path.Combine(RepoRoot(), "PadForge.App", "MainWindow.xaml.cs"));
            int at = text.IndexOf("private void DeleteSlotNow(int slotIndex)", StringComparison.Ordinal);
            string body = text.Substring(at, text.IndexOf("//  Sidebar card drag reordering", at, StringComparison.Ordinal) - at);
            int asked = body.IndexOf("InputService.SlotAfterClosingUp(", StringComparison.Ordinal);
            int closed = body.IndexOf("_inputService.OnSlotDeleted(", StringComparison.Ordinal);
            int went = body.IndexOf("NavigateToSlot(", StringComparison.Ordinal);
            Assert.True(asked > body.IndexOf("_deviceService.DeleteSlot(", StringComparison.Ordinal));
            Assert.True(closed > asked);
            Assert.True(went > closed);

            at = text.IndexOf("_viewModel.NavControllerItemsRefreshed +=", StringComparison.Ordinal);
            body = text.Substring(at, 1200);
            Assert.Contains("LeavePageOfMissingController();", body);
        }

        private static string RepoRoot()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "PadForge.sln")))
                dir = Path.GetDirectoryName(dir);
            return dir;
        }
    }
}
