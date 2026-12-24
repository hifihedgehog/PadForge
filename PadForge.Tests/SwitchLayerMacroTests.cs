using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Threading;
using PadForge.Common.Input;
using PadForge.Engine.Data;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The Switch Layer macro action (#377, asked in discussion #370): a
    /// one-shot action that engages a shift layer on the macro's own slot
    /// through the shift runtime's CustomLayer override, the same primitive
    /// the Latch ("Custom") activator writes. Combined with #254 layer
    /// scoping, the same physical button jumps to a different layer per
    /// engaged layer, the Steam action-set-layer graph shape.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class SwitchLayerMacroTests : IDisposable
    {
        private readonly MappingSet[] _savedSets;

        public SwitchLayerMacroTests()
        {
            _savedSets = SettingsManager.SlotMappingSets;
        }

        public void Dispose()
        {
            SettingsManager.SlotMappingSets = _savedSets;
            InputManager.ClearShiftRuntime(0);
        }

        private static MappingSet SetWithLayers(params string[] masks)
        {
            var ms = new MappingSet();
            foreach (var m in masks)
                ms.ShiftActivators.Add(new ShiftActivator
                {
                    LayerMask = m,
                    LayerName = m,
                    DeviceGuid = Guid.NewGuid().ToString(),
                    Descriptor = "PadA",
                });
            return ms;
        }

        /// <summary>The runtime semantics, on the REAL shift runtime:
        /// switching engages the mask (GetEngagedLayerMask reports it),
        /// switching again re-targets, and Base returns to the base layer.</summary>
        [Fact]
        public void ApplyMacroLayerSwitch_EngagesRetargetsAndReturns()
        {
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            var set = SetWithLayers("Shift1", "Shift2");
            SettingsManager.SlotMappingSets[0] = set;
            InputManager.ClearShiftRuntime(0);

            Assert.Equal("Base", InputManager.GetEngagedLayerMask(0, set));

            InputManager.ApplyMacroLayerSwitch(0, "Shift1");
            Assert.Equal("Shift1", InputManager.GetEngagedLayerMask(0, set));

            InputManager.ApplyMacroLayerSwitch(0, "Shift2");
            Assert.Equal("Shift2", InputManager.GetEngagedLayerMask(0, set));

            InputManager.ApplyMacroLayerSwitch(0, "Base");
            Assert.Equal("Base", InputManager.GetEngagedLayerMask(0, set));
        }

        /// <summary>A mask the slot's set does not declare is a NO-OP, so a
        /// stale action left behind by a layer rename or delete goes inert
        /// instead of engaging a rowless layer. The guard lives inside the
        /// operation.</summary>
        [Fact]
        public void ApplyMacroLayerSwitch_UndeclaredMaskIsNoOp()
        {
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            var set = SetWithLayers("Shift1");
            SettingsManager.SlotMappingSets[0] = set;
            InputManager.ClearShiftRuntime(0);

            InputManager.ApplyMacroLayerSwitch(0, "Shift1");
            Assert.Equal("Shift1", InputManager.GetEngagedLayerMask(0, set));

            // Undeclared target: the engaged layer must NOT change.
            InputManager.ApplyMacroLayerSwitch(0, "Ghost");
            Assert.Equal("Shift1", InputManager.GetEngagedLayerMask(0, set));

            // Out-of-range slot: no throw.
            InputManager.ApplyMacroLayerSwitch(-1, "Shift1");
            InputManager.ApplyMacroLayerSwitch(9999, "Shift1");
        }

        /// <summary>The enum stays append-only with SwitchLayer pinned at
        /// the tail (55). Sibling of MacroWave1bTests' pin, which this
        /// extends rather than replaces.</summary>
        [Fact]
        public void SwitchLayer_StaysAt55()
        {
            // No longer the tail: Set Chroma Color appended 56 (#468),
            // Show Dreamcast Screen 57 (#469), the keyboard screen
            // actions 58 to 61 (#519), the Adaptive Trigger Effect pair
            // 62 and 63 (#531), the key colors pair 64 and 65 (#557),
            // Toggle Screen Overlay 66 (#560), Profile Shortcut 67 (#561),
            // the crosshair and magnifier actions 68 to 70 (#585),
            // Center Mouse Steering 71 and Problem Recording 72 (#597), the
            // Touch Controller's three 73 to 75 (#599) and Open Menu 76
            // (#630).
            var values = Enum.GetValues<MacroActionType>();
            Assert.Equal(MacroActionType.SwitchLayer, values[^22]);
            Assert.Equal(55, (int)MacroActionType.SwitchLayer);
            Assert.Equal(54, (int)MacroActionType.VoiceListenWhileHeld);
        }

        /// <summary>The DTO round-trip: the target mask survives save and
        /// load through both converters, and an action deserialized from a
        /// pre-#377 file (no element) lands on "Base".</summary>
        [Fact]
        public void SwitchLayerMask_RoundTripsAndDefaultsToBase()
        {
            var action = new MacroAction { Type = MacroActionType.SwitchLayer, SwitchLayerMask = "Shift2" };
            var item = new MacroItem { Name = "jump" };
            item.Actions.Add(action);

            var data = PadForge.Services.SettingsService.BuildMacroDataForMacro(item, 0);
            Assert.Equal("Shift2", data.Actions[0].SwitchLayerMask);

            var back = PadForge.Services.SettingsService.LoadMacroFromData(
                data, PadForge.Engine.VirtualControllerType.Xbox, null);
            Assert.Equal(MacroActionType.SwitchLayer, back.Actions[0].Type);
            Assert.Equal("Shift2", back.Actions[0].SwitchLayerMask);

            // Pre-#377 data: null mask normalizes to Base on load.
            data.Actions[0].SwitchLayerMask = null;
            var old = PadForge.Services.SettingsService.LoadMacroFromData(
                data, PadForge.Engine.VirtualControllerType.Xbox, null);
            Assert.Equal("Base", old.Actions[0].SwitchLayerMask);
        }

        /// <summary>A layer-mask rename retags SwitchLayer action targets
        /// alongside macro layer scopes, or the jump goes inert the moment
        /// the mask changes.</summary>
        [Fact]
        public void Rename_RetagsActionTargets()
        {
            var pad = new PadViewModel(0);
            var mac = new MacroItem { Name = "jump", LayerMask = "OldMask" };
            mac.Actions.Add(new MacroAction { Type = MacroActionType.SwitchLayer, SwitchLayerMask = "OldMask" });
            // A non-SwitchLayer action with a coincidental field state stays
            // untouched (same-window positive control).
            mac.Actions.Add(new MacroAction { Type = MacroActionType.Delay });
            pad.Macros.Add(mac);

            PadForge.Views.PadPage.RetagMacrosEverywhere(new[] { pad }, "OldMask", "NewMask");

            Assert.Equal("NewMask", mac.LayerMask);
            Assert.Equal("NewMask", mac.Actions[0].SwitchLayerMask);
        }

        /// <summary>The step open in the macro editor, through a picker with
        /// the editor's binding (PadPage.xaml, StepFieldsSwitchLayer):
        /// SelectedValue two-way on SwitchLayerMask over the pad's
        /// SwitchLayerChoices, by LayerMask. Deleting the step's layer takes
        /// its entry out of that list, and WPF's Selector then clears the
        /// picker and pushes null into the step. The setter read the null as
        /// Base, so the open step became a jump to the base layer, while every
        /// other step aimed at the deleted layer kept its mask and went inert.
        /// The open step now goes inert with them.</summary>
        [Fact]
        public void AnOpenStep_KeepsItsTarget_WhenItsLayerIsDeleted()
        {
            RunSta(() =>
            {
                var (set, pad, step) = PadWithAStepOn("Shift1");
                var (window, combo) = OpenPicker(pad, step);
                try
                {
                    // Positive control: the picker shows the step's target.
                    Assert.Equal("Shift1", combo.SelectedValue);

                    // ConfirmAndDeleteLayer's order: the delete, then the tabs.
                    PadForge.Views.PadPage.ExecuteLayerDelete(set, set.ShiftActivators[0], "Shift1", new[] { pad });
                    pad.RebuildLayerTabs(set.ShiftActivators);
                    Pump(window);

                    // The picker lost its pick, as the editor's does, and the
                    // step kept its target.
                    Assert.Null(combo.SelectedItem);
                    Assert.Equal("Shift1", step.SwitchLayerMask);
                }
                finally
                {
                    window.Close();
                }
            });
        }

        /// <summary>A rename changes the layer's mask, and the Shift Layer
        /// window's OK rebuilds the layer lists before it retags the macros
        /// (PadPage, round six R2). The open step's picker lost the old entry
        /// first and wrote Base into the step, so the retag no longer found
        /// the old mask on it and the step stayed on Base. The open step now
        /// follows the rename like every other.</summary>
        [Fact]
        public void AnOpenStep_FollowsItsLayer_WhenTheLayerIsRenamed()
        {
            RunSta(() =>
            {
                var (set, pad, step) = PadWithAStepOn("Shift1");
                var (window, combo) = OpenPicker(pad, step);
                try
                {
                    Assert.Equal("Shift1", combo.SelectedValue);

                    // The window derives the mask from the name. Its OK's
                    // order: the activator takes the new mask, the tabs
                    // rebuild, and the macros retag last.
                    set.ShiftActivators[0].LayerMask = "Pit Stop";
                    set.ShiftActivators[0].LayerName = "Pit Stop";
                    pad.RebuildLayerTabs(set.ShiftActivators);
                    PadForge.Views.PadPage.RetagMacrosEverywhere(new[] { pad }, "Shift1", "Pit Stop");
                    Pump(window);

                    Assert.Equal("Pit Stop", step.SwitchLayerMask);
                    Assert.Equal("Pit Stop", combo.SelectedValue);
                }
                finally
                {
                    window.Close();
                }
            });
        }

        /// <summary>The setter's contract: a null is a picker artifact and
        /// changes nothing, and an empty mask, which a settings file can
        /// hold, still means Base.</summary>
        [Fact]
        public void SwitchLayerMask_IgnoresANullWrite_AndReadsEmptyAsBase()
        {
            var step = new MacroAction { Type = MacroActionType.SwitchLayer, SwitchLayerMask = "Shift2" };
            step.SwitchLayerMask = null;   // what WPF's Selector pushes
            Assert.Equal("Shift2", step.SwitchLayerMask);
            step.SwitchLayerMask = "";
            Assert.Equal("Base", step.SwitchLayerMask);
        }

        /// <summary>Source contracts: the executor case resolves the slot
        /// through macro.PadIndex and calls the runtime helper, and the
        /// editor card binds the slot's switch targets, a list kept in place
        /// through a rebuild of the tabs, with the mask as the selected
        /// value.</summary>
        [Fact]
        public void ExecutorAndEditorContracts()
        {
            string step4b = RepoText("PadForge.App", "Common", "Input", "InputManager.Step4b.EvaluateMacros.cs");
            int at = step4b.IndexOf("case MacroActionType.SwitchLayer:", StringComparison.Ordinal);
            Assert.True(at > 0);
            string body = step4b.Substring(at, 700);
            Assert.Contains("int slotIndex = macro.PadIndex;", body);
            Assert.Contains("ApplyMacroLayerSwitch(slotIndex, action.SwitchLayerMask);", body);
            Assert.Contains("AdvanceAction(macro);", body);

            // The Base branch clears the activator stack AND the
            // engagement state that rebuilds it (ToggleOn, the Sticky
            // trio), so a toggled layer releases when a macro returns to
            // Base and stays released on the next resolver tick.
            // ApplyMacroLayerSwitch_BaseReleasesAToggledLayer drives that
            // through the full resolver. This pin keeps the clears from
            // being silently dropped.
            string step3 = RepoText("PadForge.App", "Common", "Input", "InputManager.Step3.MappingSetEval.cs");
            int helper = step3.IndexOf("public static void ApplyMacroLayerSwitch", StringComparison.Ordinal);
            Assert.True(helper > 0);
            string helperBody = step3.Substring(helper, 3400);
            Assert.Contains("rt.Stack.Clear();", helperBody);
            Assert.Contains("System.Array.Clear(rt.ToggleOn, 0, rt.ToggleOn.Length);", helperBody);
            Assert.Contains("System.Array.Clear(rt.StickyEngaged, 0, rt.StickyEngaged.Length);", helperBody);
            Assert.DoesNotContain("rt.WasDown", helperBody);
            Assert.Contains("rt.Version++;", helperBody);

            string page = RepoText("PadForge.App", "Views", "PadPage.xaml");
            Assert.Contains("Binding IsSwitchLayerType", page);
            // The type picker moved to the grouped catalog: the offer
            // lives in MacroTypeCatalog (census-pinned there), and the
            // picker binds the grouped view.
            Assert.Contains("MacroTypeCatalog.View", page);
            Assert.Contains(PadForge.ViewModels.MacroTypeCatalog.Choices,
                c => c.Type == PadForge.ViewModels.MacroActionType.SwitchLayer);
            int card = page.IndexOf("Switch Layer card (#377)", StringComparison.Ordinal);
            Assert.True(card > 0);
            string cardBody = page.Substring(card, 2400);
            Assert.Contains("DataContext.SwitchLayerChoices", cardBody);
            Assert.DoesNotContain("DataContext.LayerTabs", cardBody);
            Assert.Contains("SelectedValue=\"{Binding SwitchLayerMask, Mode=TwoWay}\"", cardBody);
            Assert.Contains("SelectedValuePath=\"LayerMask\"", cardBody);
        }

        /// <summary>Base from a TOGGLED layer, through the real resolver:
        /// clearing the stack alone held Base for one tick, because the
        /// Toggle case rebuilds the stack from ToggleOn every tick and
        /// pushed the engaged activator straight back. The switch clears
        /// the engagement state too, so the next tick with the button up
        /// stays on Base.</summary>
        [Fact]
        public void ApplyMacroLayerSwitch_BaseReleasesAToggledLayer()
        {
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            var set = new MappingSet();
            var dev = Guid.NewGuid();
            set.ShiftActivators.Add(new ShiftActivator
            {
                LayerMask = "Shift1",
                LayerName = "Shift1",
                DeviceGuid = dev.ToString(),
                Descriptor = "Button 9",
                Mode = "Toggle",
                InheritUnmapped = false,
            });
            SettingsManager.SlotMappingSets[0] = set;
            InputManager.ClearShiftRuntime(0);

            var down = new PadForge.Engine.CustomInputState();
            down.Buttons[9] = true;
            var up = new PadForge.Engine.CustomInputState();
            InputManager.ResolveActiveLayerMask(0, set, down, dev.ToString());   // press: toggles on
            InputManager.ResolveActiveLayerMask(0, set, up, dev.ToString());     // release: stays on
            Assert.Equal("Shift1", InputManager.GetEngagedLayerMask(0, set));

            InputManager.ApplyMacroLayerSwitch(0, "Base");
            Assert.Equal("Base", InputManager.GetEngagedLayerMask(0, set));
            // The tick that used to undo it.
            Assert.Equal("Base", InputManager.ResolveActiveLayerMask(0, set, up, dev.ToString()));
            Assert.Equal("Base", InputManager.GetEngagedLayerMask(0, set));
        }

        private static (MappingSet Set, PadViewModel Pad, MacroAction Step) PadWithAStepOn(string mask)
        {
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            var set = SetWithLayers("Shift1", "Shift2");
            SettingsManager.SlotMappingSets[0] = set;
            var pad = new PadViewModel(0);
            pad.RebuildLayerTabs(set.ShiftActivators);
            var step = new MacroAction { Type = MacroActionType.SwitchLayer, SwitchLayerMask = mask };
            var mac = new MacroItem { Name = "jump" };
            mac.Actions.Add(step);
            pad.Macros.Add(mac);
            return (set, pad, step);
        }

        /// <summary>The editor's picker for one step, in an off-screen
        /// window, built the way PickerItemEqualityTests builds its pickers.
        /// The editor reaches the same list through the page's
        /// DataContext.</summary>
        private static (Window Window, ComboBox Combo) OpenPicker(PadViewModel pad, MacroAction step)
        {
            var combo = new ComboBox
            {
                DataContext = step,
                ItemsSource = pad.SwitchLayerChoices,
                SelectedValuePath = nameof(ShiftLayerInfo.LayerMask),
                DisplayMemberPath = nameof(ShiftLayerInfo.LayerName),
            };
            combo.SetBinding(Selector.SelectedValueProperty,
                new Binding(nameof(MacroAction.SwitchLayerMask)) { Mode = BindingMode.TwoWay });
            var window = new Window
            {
                Content = combo, Width = 260, Height = 60, ShowActivated = false, ShowInTaskbar = false,
                Left = -10000, Top = -10000, WindowStyle = WindowStyle.None,
            };
            window.Show();
            Pump(window);
            return (window, combo);
        }

        private static void Pump(Window window)
            => window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

        private static void RunSta(Action body)
        {
            Exception failure = null;
            var t = new Thread(() =>
            {
                try { body(); }
                catch (Exception ex) { failure = ex; }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            Assert.True(t.Join(20000), "STA test body timed out");
            if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }

        private static string RepoText(params string[] parts)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PadForge.sln")))
                dir = dir.Parent;
            Assert.NotNull(dir);
            return File.ReadAllText(Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray()));
        }
    }
}
