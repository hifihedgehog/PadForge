using System;
using System.Collections.Generic;
using PadForge.Common.Input;
using PadForge.Common.Input.Peripherals;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>A shift layer's own settings outside the mapping list follow
    /// the layer when it is renamed or deleted: the Gyro card's activation
    /// by layer (<see cref="PadSetting.GyroActivation"/>, the pad's view of
    /// it, and an import's stamp not yet folded onto a device) and the Key
    /// Colors card's colors by layer (<see cref="DeviceSlotConfig.KeyLighting"/>).
    /// They are keyed by the layer's mask, and a rename or a delete moved
    /// only the activators, rows, menus and macros. A renamed layer then
    /// fell back to Base's gyro activation and Base's colors, and a layer
    /// added later under a deleted one's name took over its settings. A
    /// mapping list open on the layer also wrote its rows back under the old
    /// name (LayerRowsLeaveWithTheLayerTests). Files saved by those builds
    /// still hold such leftovers, so a new layer drops the settings and the
    /// rows under its name, and a rename replaces them.</summary>
    [Collection("SettingsManagerStatics")]
    public class LayerRenameAndDeleteTests : IDisposable
    {
        private readonly SettingsCollection _savedSettings;
        private readonly DeviceCollection _savedDevices;
        private readonly MappingSet[] _savedMappingSets;
        private readonly bool[] _savedCreated;

        public LayerRenameAndDeleteTests()
        {
            _savedSettings = SettingsManager.UserSettings;
            _savedDevices = SettingsManager.UserDevices;
            _savedMappingSets = SettingsManager.SlotMappingSets;
            _savedCreated = (bool[])SettingsManager.SlotCreated.Clone();
        }

        public void Dispose()
        {
            SettingsManager.UserSettings = _savedSettings;
            SettingsManager.UserDevices = _savedDevices;
            SettingsManager.SlotMappingSets = _savedMappingSets;
            Array.Copy(_savedCreated, SettingsManager.SlotCreated, _savedCreated.Length);
        }

        private const string SelectedText = "Base=Hold,Any,Button 1;Shift1=Toggle,All,Button 3|Button 4";
        private const string SecondText = "Shift1=Toggle,Any,Button 2";
        private const string OtherSlotText = "Shift1=Hold,All,Button 5";
        private const string StampText = "Shift1=Hold,Any,Button 7";
        private const string Colors = "Base>k04=FF0000|Shift1>k06=00FF00";

        /// <summary>Two created slots with the given layers, and the view
        /// model and settings service over them.</summary>
        private static (MainViewModel Vm, SettingsService Ss, MappingSet Set0, MappingSet Set1) Slots(
            IEnumerable<ShiftActivator> slot0, IEnumerable<ShiftActivator> slot1)
        {
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            Array.Clear(SettingsManager.SlotCreated, 0, SettingsManager.SlotCreated.Length);
            SettingsManager.SlotCreated[0] = true;
            SettingsManager.SlotCreated[1] = true;
            var set0 = new MappingSet { ShiftActivators = new List<ShiftActivator>(slot0) };
            var set1 = new MappingSet { ShiftActivators = new List<ShiftActivator>(slot1) };
            SettingsManager.SlotMappingSets[0] = set0;
            SettingsManager.SlotMappingSets[1] = set1;
            var vm = new MainViewModel();
            return (vm, new SettingsService(vm), set0, set1);
        }

        private static ShiftActivator Layer(string mask) => new() { LayerMask = mask, LayerName = mask };

        private static MappingRow Row(string mask, string target = "ButtonA") => new() { LayerMask = mask, Target = target };

        /// <summary>A device on <paramref name="slot"/> with the given gyro
        /// activation and key colors. The selected one's text is also the
        /// pad's, which the save pushes down: the pad must have a selected
        /// device, or the push skips it.</summary>
        private static (PadSetting Setting, DeviceSlotConfig Config) Device(
            MainViewModel vm, int slot, string gyro, string colors, bool selected)
        {
            var guid = Guid.NewGuid();
            lock (SettingsManager.UserDevices.SyncRoot)
                SettingsManager.UserDevices.Items.Add(new UserDevice { InstanceGuid = guid, IsOnline = true });
            var ps = new PadSetting { GyroActivation = gyro };
            var us = new UserSetting { InstanceGuid = guid, MapTo = slot };
            us.SetPadSetting(ps);
            lock (SettingsManager.UserSettings.SyncRoot)
                SettingsManager.UserSettings.Items.Add(us);

            var pad = vm.Pads[slot];
            var mapped = new PadViewModel.MappedDeviceInfo { InstanceGuid = guid };
            pad.MappedDevices.Add(mapped);
            if (selected)
            {
                pad.SelectedMappedDevice = mapped;
                pad.GyroActivation = gyro;
            }
            pad.EnsureDeviceSlotConfigsForMappedDevices();
            var cfg = pad.PeekDeviceConfig(guid);
            cfg.KeyLighting = colors;
            return (ps, cfg);
        }

        private static void RebuildTabs(MainViewModel vm)
        {
            foreach (var pad in vm.Pads)
            {
                var set = SettingsManager.SlotMappingSets[pad.PadIndex];
                if (set != null) pad.RebuildLayerTabs(set.ShiftActivators);
            }
        }

        /// <summary>The Shift Layer window's OK on a new name for a layer of
        /// slot 0, in its order: the activator takes the new mask, the rename
        /// runs everywhere and rebuilds the other pads' tabs, the page's own
        /// tabs rebuild, the macros retag last, and the save pushes the view
        /// models down.</summary>
        private static void Rename(MainViewModel vm, SettingsService ss, ShiftActivator renamed, string newMask)
        {
            string oldMask = renamed.LayerMask;
            renamed.LayerMask = newMask;
            renamed.LayerName = newMask;
            PadForge.Views.PadPage.RenameLayer(vm.Pads[0], oldMask, renamed, vm.Pads);
            vm.Pads[0].RebuildLayerTabs(SettingsManager.SlotMappingSets[0].ShiftActivators);
            PadForge.Views.PadPage.RetagMacrosEverywhere(vm.Pads, oldMask, newMask);
            ss.UpdatePadSettingsFromViewModels();
        }

        private static int? KeyColor(DeviceSlotConfig cfg, string mask, ushort key)
        {
            var layer = KeyLightingSettings.Parse(cfg.KeyLighting).LayerOf(mask);
            return layer != null && layer.Keys.TryGetValue(key, out int rgb) ? rgb : null;
        }

        /// <summary>Slot 0 has layer Shift1 and two devices, the selected
        /// one and a second. Slot 1 holds its own Shift1, as a split
        /// import's twin does, with one device. Each device's gyro
        /// activation and key colors name Shift1, and slot 0 carries an
        /// import's gyro stamp that no device has taken yet.</summary>
        [Fact]
        public void Rename_CarriesTheLayersGyroActivationAndKeyColors()
        {
            var (vm, ss, set0, set1) = Slots(new[] { Layer("Shift1") }, new[] { Layer("Shift1") });
            set0.WorkshopGyroActivation = StampText;
            var selected = Device(vm, 0, SelectedText, Colors, selected: true);
            var second = Device(vm, 0, SecondText, "", selected: false);
            var other = Device(vm, 1, OtherSlotText, Colors, selected: true);
            RebuildTabs(vm);

            Rename(vm, ss, set0.ShiftActivators[0], "Aim");

            // Same-window positive control: the rename itself landed on
            // both slots' activators.
            Assert.Equal("Aim", set1.ShiftActivators[0].LayerMask);

            Assert.Equal("Base=Hold,Any,Button 1;Aim=Toggle,All,Button 3|Button 4", selected.Setting.GyroActivation);
            Assert.Equal("Base=Hold,Any,Button 1;Aim=Toggle,All,Button 3|Button 4", vm.Pads[0].GyroActivation);
            Assert.Equal("Aim=Toggle,Any,Button 2", second.Setting.GyroActivation);
            Assert.Equal("Aim=Hold,All,Button 5", other.Setting.GyroActivation);
            Assert.Equal("Aim=Hold,Any,Button 7", set0.WorkshopGyroActivation);

            foreach (var cfg in new[] { selected.Config, other.Config })
            {
                Assert.Null(KeyColor(cfg, "Shift1", 0x06));
                Assert.Equal(0x00FF00, KeyColor(cfg, "Aim", 0x06));
                Assert.Equal(0xFF0000, KeyColor(cfg, "Base", 0x04));
            }
        }

        /// <summary>A layer's name may hold a character that the texts of the
        /// key colors and of the gyro activation split on. Its mask holds none,
        /// so the colors and the activation follow the rename.</summary>
        [Theory]
        [InlineData("Aim, Fire")]
        [InlineData("Aim|Fire")]
        [InlineData("Aim > Fire")]
        [InlineData("Aim = Fire")]
        [InlineData("Aim; Fire")]
        public void Rename_ToANameWithASeparator_CarriesTheLayersSettings(string name)
        {
            var (vm, ss, set0, _) = Slots(new[] { Layer("Shift1") }, Array.Empty<ShiftActivator>());
            var device = Device(vm, 0, SecondText, Colors, selected: true);
            RebuildTabs(vm);

            string mask = PadForge.Views.ShiftActivatorDialog.DeriveUniqueMask(name,
                PadForge.Views.ShiftActivatorDialog.BuildReservedMasks(null));
            Rename(vm, ss, set0.ShiftActivators[0], mask);

            Assert.Equal(0x00FF00, KeyColor(device.Config, mask, 0x06));
            Assert.Equal(mask + "=Toggle,Any,Button 2", device.Setting.GyroActivation);
            Assert.True(KeyLightingSettings.ValidMask(mask));
        }

        /// <summary>Two names that differ only in such a character still make
        /// two masks.</summary>
        [Fact]
        public void TwoNamesWithSeparators_MakeTwoMasks()
        {
            var taken = PadForge.Views.ShiftActivatorDialog.BuildReservedMasks(null);
            string first = PadForge.Views.ShiftActivatorDialog.DeriveUniqueMask("Aim,Fire", taken);
            taken.Add(first);
            Assert.Equal(("Aim_Fire", "Aim_Fire_2"), (first, PadForge.Views.ShiftActivatorDialog.DeriveUniqueMask("Aim|Fire", taken)));
        }

        /// <summary>Delete Layer on slot 0 as the page runs it, then the
        /// save. Slot 0's devices lose the layer's gyro activation and key
        /// colors, as the slot loses its rows. Slot 1 keeps its own Shift1
        /// and everything keyed to it.</summary>
        [Fact]
        public void Delete_DropsTheLayersGyroActivationAndKeyColors_OnItsSlotOnly()
        {
            var (vm, ss, set0, _) = Slots(new[] { Layer("Shift1") }, new[] { Layer("Shift1") });
            set0.WorkshopGyroActivation = StampText;
            var selected = Device(vm, 0, SelectedText, Colors, selected: true);
            var second = Device(vm, 0, SecondText, "", selected: false);
            var other = Device(vm, 1, OtherSlotText, Colors, selected: true);
            RebuildTabs(vm);

            PadForge.Views.PadPage.DeleteLayer(vm.Pads[0], set0, set0.ShiftActivators[0], vm.Pads);
            ss.UpdatePadSettingsFromViewModels();

            // Positive control: the delete removed slot 0's activator.
            Assert.Empty(set0.ShiftActivators);

            Assert.Equal("Base=Hold,Any,Button 1", selected.Setting.GyroActivation);
            Assert.Equal("Base=Hold,Any,Button 1", vm.Pads[0].GyroActivation);
            Assert.Equal("", second.Setting.GyroActivation);
            Assert.Equal("", set0.WorkshopGyroActivation);
            Assert.Null(KeyColor(selected.Config, "Shift1", 0x06));
            Assert.Equal(0xFF0000, KeyColor(selected.Config, "Base", 0x04));

            Assert.Equal(OtherSlotText, other.Setting.GyroActivation);
            Assert.Equal(OtherSlotText, vm.Pads[1].GyroActivation);
            Assert.Equal(0x00FF00, KeyColor(other.Config, "Shift1", 0x06));
        }

        /// <summary>Two controllers, each with a layer Shift1 and a macro
        /// limited to it. Deleting the first one's layer turns its macro off
        /// and to Any Layer. The second controller still has its layer, so
        /// its macro stays on and limited to it.</summary>
        [Fact]
        public void Delete_KeepsTheMacros_OfAControllerThatStillHasTheLayer()
        {
            var (vm, _, set0, _) = Slots(new[] { Layer("Shift1") }, new[] { Layer("Shift1") });
            var first = new MacroItem { LayerMask = "Shift1", IsEnabled = true };
            var second = new MacroItem { LayerMask = "Shift1", IsEnabled = true };
            vm.Pads[0].Macros.Add(first);
            vm.Pads[1].Macros.Add(second);

            PadForge.Views.PadPage.ExecuteLayerDelete(set0, set0.ShiftActivators[0], "Shift1", vm.Pads);

            // Positive control: the delete reached the macros.
            Assert.Equal((false, ""), (first.IsEnabled, first.LayerMask));
            Assert.Equal((true, "Shift1"), (second.IsEnabled, second.LayerMask));
        }

        /// <summary>Slot 0 has mapping rows under Aim and its devices hold
        /// settings under Aim, left there by a build whose delete or rename
        /// did not take them along: slot 0 has no Aim layer. Renaming Shift1
        /// to Aim replaces them with Shift1's, and drops one where Shift1 had
        /// none, so the layer follows Base as it did before. Slot 1 has a
        /// live Aim layer beside its own Shift1: both stay there, each with
        /// its rows and settings.</summary>
        [Fact]
        public void Rename_ReplacesALeftoverUnderTheNewName_ButNotALiveLayersSettings()
        {
            var (vm, ss, set0, set1) = Slots(new[] { Layer("Shift1") }, new[] { Layer("Shift1"), Layer("Aim") });
            var selected = Device(vm, 0,
                "Base=Hold,Any,Button 1;Shift1=Toggle,All,Button 3;Aim=Hold,Any,Button 9",
                "Base>k04=FF0000|Shift1>k06=00FF00|Aim>k09=0000FF", selected: true);
            var second = Device(vm, 0, "Aim=Hold,Any,Button 9", "Aim>k09=0000FF", selected: false);
            const string LiveText = "Shift1=Hold,All,Button 5;Aim=Toggle,Any,Button 6";
            const string LiveColors = "Aim>k09=0000FF|Shift1>k06=00FF00";
            var live = Device(vm, 1, LiveText, LiveColors, selected: true);
            var own = Row("Shift1");
            set0.Rows.AddRange(new[] { Row("Aim"), own, Row("Aim", "ButtonB") });
            set1.Rows.AddRange(new[] { Row("Shift1"), Row("Aim") });
            RebuildTabs(vm);

            Rename(vm, ss, set0.ShiftActivators[0], "Aim");

            Assert.Same(own, Assert.Single(set0.Rows));
            Assert.Equal("Aim", own.LayerMask);
            Assert.Equal(new[] { "Shift1", "Aim" }, set1.Rows.ConvertAll(r => r.LayerMask));

            Assert.Equal("Base=Hold,Any,Button 1;Aim=Toggle,All,Button 3", selected.Setting.GyroActivation);
            Assert.Equal("Base=Hold,Any,Button 1;Aim=Toggle,All,Button 3", vm.Pads[0].GyroActivation);
            Assert.Equal(0x00FF00, KeyColor(selected.Config, "Aim", 0x06));
            Assert.Null(KeyColor(selected.Config, "Aim", 0x09));
            Assert.Null(KeyColor(selected.Config, "Shift1", 0x06));
            Assert.Equal("", second.Setting.GyroActivation);
            Assert.Equal("", second.Config.KeyLighting);

            Assert.Equal(new[] { "Shift1", "Aim" }, set1.ShiftActivators.ConvertAll(a => a.LayerMask));
            Assert.Equal(LiveText, live.Setting.GyroActivation);
            Assert.Equal(LiveColors, live.Config.KeyLighting);
        }

        /// <summary>Slot 1 has a Shift1 and an Aim layer of its own, each with
        /// a row, a menu and a macro, and a ring over both. Renaming slot 0's
        /// Shift1 to Aim leaves them two layers, each with what is its own.
        /// Slot 2 has a Shift1 and no Aim, as an import's twin does, and
        /// follows the rename.</summary>
        [Fact]
        public void Rename_LeavesTwoLayersApart_OnASlotThatHasBothNames()
        {
            var ring = new ShiftActivator { LayerMask = "Gears", LayerName = "Gears", Mode = "Cycle", CycleLayers = "Shift1|Aim", HostLayerMask = "Shift1" };
            var (vm, ss, set0, set1) = Slots(new[] { Layer("Shift1") }, new[] { Layer("Shift1"), Layer("Aim"), ring });
            var set2 = SettingsManager.SlotMappingSets[2] = new MappingSet { ShiftActivators = new List<ShiftActivator> { Layer("Shift1") } };
            foreach (int slot in new[] { 1, 2 })
            {
                var set = SettingsManager.SlotMappingSets[slot];
                foreach (string mask in slot == 1 ? new[] { "Shift1", "Aim" } : new[] { "Shift1" })
                {
                    set.Rows.Add(new MappingRow { LayerMask = mask, Target = "ButtonA" });
                    set.Menus.Add(new PadForge.Engine.Menus.MenuDefinitionEntry { LayerMask = mask });
                    var macro = new MacroItem { LayerMask = mask };
                    macro.Actions.Add(new MacroAction { Type = MacroActionType.SwitchLayer, SwitchLayerMask = mask });
                    vm.Pads[slot].Macros.Add(macro);
                }
            }
            RebuildTabs(vm);

            Rename(vm, ss, set0.ShiftActivators[0], "Aim");

            Assert.Equal(new[] { "Shift1", "Aim", "Gears" }, set1.ShiftActivators.ConvertAll(a => a.LayerMask));
            Assert.Equal(("Shift1|Aim", "Shift1"), (ring.CycleLayers, ring.HostLayerMask));
            Assert.Equal(new[] { "Shift1", "Aim" }, set1.Rows.ConvertAll(r => r.LayerMask));
            Assert.Equal(new[] { "Shift1", "Aim" }, set1.Menus.ConvertAll(m => m.LayerMask));
            Assert.Equal(new[] { "Shift1", "Aim" }, System.Linq.Enumerable.Select(vm.Pads[1].Macros, m => m.LayerMask));
            Assert.Equal(new[] { "Shift1", "Aim" }, System.Linq.Enumerable.Select(vm.Pads[1].Macros, m => m.Actions[0].SwitchLayerMask));

            Assert.Equal("Aim", Assert.Single(set2.ShiftActivators).LayerMask);
            Assert.Equal("Aim", Assert.Single(set2.Rows).LayerMask);
            Assert.Equal("Aim", Assert.Single(set2.Menus).LayerMask);
            var followed = Assert.Single(vm.Pads[2].Macros);
            Assert.Equal(("Aim", "Aim"), (followed.LayerMask, followed.Actions[0].SwitchLayerMask));
        }

        /// <summary>Slot 1 has a live Aim layer and no Shift1, and it and its
        /// device keep a leftover under Shift1 that a build whose delete left
        /// rows and settings behind wrote there. Renaming slot 0's Shift1 to
        /// Aim leaves them as they are: the leftover does not become its Aim
        /// layer's mapping, gyro activation or colors.</summary>
        [Fact]
        public void Rename_LeavesTheSettingsOfASlotWithoutTheLayer()
        {
            var (vm, ss, set0, set1) = Slots(new[] { Layer("Shift1") }, new[] { Layer("Aim") });
            set0.Rows.Add(Row("Shift1"));
            set1.Rows.AddRange(new[] { Row("Aim"), Row("Shift1", "ButtonB") });
            var selected = Device(vm, 0, "Shift1=Toggle,All,Button 3", "Shift1>k06=00FF00", selected: true);
            const string LeftoverText = "Base=Hold,Any,Button 1;Shift1=Hold,Any,Button 9";
            const string LeftoverColors = "Shift1>k09=0000FF";
            var other = Device(vm, 1, LeftoverText, LeftoverColors, selected: true);
            RebuildTabs(vm);

            Rename(vm, ss, set0.ShiftActivators[0], "Aim");

            // Positive control: slot 0's row and settings followed the rename.
            Assert.Equal("Aim", Assert.Single(set0.Rows).LayerMask);
            Assert.Equal("Aim=Toggle,All,Button 3", selected.Setting.GyroActivation);
            Assert.Equal(0x00FF00, KeyColor(selected.Config, "Aim", 0x06));

            Assert.Equal(new[] { "Aim", "Shift1" }, set1.Rows.ConvertAll(r => r.LayerMask));
            Assert.Equal(LeftoverText, other.Setting.GyroActivation);
            Assert.Equal(LeftoverText, vm.Pads[1].GyroActivation);
            Assert.Equal(LeftoverColors, other.Config.KeyLighting);
        }

        /// <summary>A device taken off every slot may come back to any of
        /// them. Its settings follow the rename, and one already under the
        /// new name gives way only when no slot has a layer of that
        /// name.</summary>
        [Theory]
        [InlineData(false, "Aim=Hold,Any,Button 3")]
        [InlineData(true, "Shift1=Hold,Any,Button 3;Aim=Hold,Any,Button 9")]
        public void Rename_ADeviceOnNoSlot_ReplacesOnlyWhenNoSlotHasTheNewName(bool aimOnSlot1, string expected)
        {
            var (vm, ss, set0, _) = Slots(new[] { Layer("Shift1") },
                aimOnSlot1 ? new[] { Layer("Aim") } : Array.Empty<ShiftActivator>());
            var parked = new PadSetting { GyroActivation = "Shift1=Hold,Any,Button 3;Aim=Hold,Any,Button 9" };
            var us = new UserSetting { InstanceGuid = Guid.NewGuid(), MapTo = -1 };
            us.SetPadSetting(parked);
            lock (SettingsManager.UserSettings.SyncRoot)
                SettingsManager.UserSettings.Items.Add(us);
            RebuildTabs(vm);

            Rename(vm, ss, set0.ShiftActivators[0], "Aim");

            Assert.Equal(expected, parked.GyroActivation);
        }

        /// <summary>The Gyro card shows Shift1 when it is renamed, with its
        /// pickers bound as PadPage.xaml binds them, in a shown window. The
        /// rename reloads the card, and the tab rebuild takes Shift1 out of
        /// the layer picker's list, which writes null back and shows Base.
        /// Neither writes the card's picks over the renamed text.</summary>
        [Fact]
        public void Rename_WithTheGyroCardShowingTheLayer_KeepsTheRenamedText()
        {
            SettingsPageTests.RunSta(() =>
            {
                var (vm, ss, set0, _) = Slots(new[] { Layer("Shift1") }, Array.Empty<ShiftActivator>());
                var selected = Device(vm, 0, SelectedText, Colors, selected: true);
                RebuildTabs(vm);
                var pad = vm.Pads[0];
                pad.GyroActivationLayer = "Shift1";

                var layerPicker = Picker(pad, nameof(PadViewModel.SwitchLayerChoices),
                    nameof(PadViewModel.GyroActivationLayer), "LayerMask", "LayerName");
                var modePicker = Picker(pad, nameof(PadViewModel.GyroActivationModeChoices),
                    nameof(PadViewModel.GyroActivationMode), "Value", "Display");
                var needsPicker = Picker(pad, nameof(PadViewModel.GyroActivationNeedsChoices),
                    nameof(PadViewModel.GyroActivationNeeds), "Value", "Display");
                var panel = new System.Windows.Controls.StackPanel();
                panel.Children.Add(layerPicker);
                panel.Children.Add(modePicker);
                panel.Children.Add(needsPicker);
                var window = new System.Windows.Window
                {
                    Content = panel, Width = 260, Height = 120, ShowActivated = false, ShowInTaskbar = false,
                    Left = -10000, Top = -10000, WindowStyle = System.Windows.WindowStyle.None,
                };
                try
                {
                    window.Show();
                    Pump(window);
                    Assert.Equal("Shift1", layerPicker.SelectedValue);
                    Assert.Equal("Toggle", modePicker.SelectedValue);
                    Assert.Equal("All", needsPicker.SelectedValue);

                    Rename(vm, ss, set0.ShiftActivators[0], "Aim");
                    Pump(window);

                    // Positive control: the layer picker lost its pick and
                    // wrote back, so the card shows Base.
                    Assert.Equal("Base", pad.GyroActivationLayer);
                    Assert.Equal("Hold", modePicker.SelectedValue);
                    Assert.Equal("Base=Hold,Any,Button 1;Aim=Toggle,All,Button 3|Button 4", pad.GyroActivation);
                    Assert.Equal("Base=Hold,Any,Button 1;Aim=Toggle,All,Button 3|Button 4", selected.Setting.GyroActivation);
                }
                finally { window.Close(); }
            });
        }

        private static System.Windows.Controls.ComboBox Picker(PadViewModel pad, string items, string value,
            string valuePath, string displayPath)
        {
            var picker = new System.Windows.Controls.ComboBox
            {
                DataContext = pad, SelectedValuePath = valuePath, DisplayMemberPath = displayPath,
            };
            picker.SetBinding(System.Windows.Controls.ItemsControl.ItemsSourceProperty,
                new System.Windows.Data.Binding(items));
            picker.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedValueProperty,
                new System.Windows.Data.Binding(value) { Mode = System.Windows.Data.BindingMode.TwoWay });
            return picker;
        }

        private static void Pump(System.Windows.Window window)
            => window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

        /// <summary>The Key Colors card colors Shift1 when it is renamed.
        /// The card keeps no copy of the colors, and the tab rebuild moves
        /// it to Base, since Shift1 is gone. Picked under its new name, the
        /// layer shows the colors it had, and a color given there lands in
        /// the renamed layer beside them.</summary>
        [Fact]
        public void Rename_WithTheKeyColorsCardOnTheLayer_KeepsItsColors()
        {
            var (vm, ss, set0, _) = Slots(new[] { Layer("Shift1") }, Array.Empty<ShiftActivator>());
            var selected = Device(vm, 0, SelectedText, Colors, selected: true);
            RebuildTabs(vm);
            var pad = vm.Pads[0];
            Assert.Same(selected.Config, pad.DeviceConfig);
            var card = pad.KeyColors;
            card.Attach(pad.DeviceConfig, new LightMap(new[]
            {
                new LightInfo(0, LightKind.Key, 0x04, LightKeySource.Device),
                new LightInfo(1, LightKind.Key, 0x06, LightKeySource.Device),
            }), pad.LayerTabs);
            card.SelectedLayerMask = "Shift1";
            card.SetSelection(new[] { 1 });
            Assert.Equal("00FF00", card.PaintHex);

            Rename(vm, ss, set0.ShiftActivators[0], "Aim");

            // Positive control: the card lost Shift1 and shows Base, where
            // the first light is red.
            Assert.Equal("Base", card.SelectedLayerMask);
            card.SetSelection(new[] { 0 });
            Assert.Equal("FF0000", card.PaintHex);

            card.SelectedLayerMask = "Aim";
            card.SetSelection(new[] { 1 });
            Assert.Equal("00FF00", card.PaintHex);
            card.SetSelection(new[] { 0 });
            card.ColorSelection(0x0000FF);
            Assert.Equal("Base>k04=FF0000|Aim>k04=0000FF,k06=00FF00", selected.Config.KeyLighting);
        }

        /// <summary>Add Layer under a name no layer on the slot has drops the
        /// mapping rows a layer gone before left under it on the slot, and
        /// the settings it left on the slot's devices, so the new layer
        /// starts empty. Slot 1's live layer of the same name keeps its
        /// own.</summary>
        [Fact]
        public void AddLayer_DropsLeftoversUnderItsName_OnItsSlotOnly()
        {
            var (vm, ss, set0, set1) = Slots(Array.Empty<ShiftActivator>(), new[] { Layer("Shift 1") });
            set0.Rows.AddRange(new[] { Row("Base"), Row("Shift 1") });
            set1.Rows.Add(Row("Shift 1"));
            set0.WorkshopGyroActivation = "Shift 1=Hold,Any,Button 7";
            var selected = Device(vm, 0, "Base=Hold,Any,Button 1;Shift 1=Hold,Any,Button 9",
                "Base>k04=FF0000|Shift 1>k09=0000FF", selected: true);
            var other = Device(vm, 1, "Shift 1=Toggle,Any,Button 2", "Shift 1>k09=0000FF", selected: true);
            RebuildTabs(vm);

            var added = Layer("Shift 1");
            PadForge.Views.PadPage.AddLayer(set0, 0, added, vm.Pads);
            vm.Pads[0].RebuildLayerTabs(set0.ShiftActivators);
            ss.UpdatePadSettingsFromViewModels();

            Assert.Same(added, Assert.Single(set0.ShiftActivators));
            Assert.Equal("Base", Assert.Single(set0.Rows).LayerMask);
            Assert.Equal("Shift 1", Assert.Single(set1.Rows).LayerMask);
            Assert.Equal("Base=Hold,Any,Button 1", selected.Setting.GyroActivation);
            Assert.Equal("Base=Hold,Any,Button 1", vm.Pads[0].GyroActivation);
            Assert.Equal("", set0.WorkshopGyroActivation);
            Assert.Null(KeyColor(selected.Config, "Shift 1", 0x09));
            Assert.Equal(0xFF0000, KeyColor(selected.Config, "Base", 0x04));

            Assert.Equal("Shift 1=Toggle,Any,Button 2", other.Setting.GyroActivation);
            Assert.Equal(0x0000FF, KeyColor(other.Config, "Shift 1", 0x09));
        }

        /// <summary>A Cycle activator's ring can hold a layer that has no
        /// activator of its own, and the engine engages it, so rows and
        /// settings under that name belong to a live layer. Adding a layer of
        /// that name keeps them.</summary>
        [Fact]
        public void AddLayer_KeepsSettingsOfALayerARingAlreadyHolds()
        {
            var ring = new ShiftActivator { LayerMask = "Gears", LayerName = "Gears", Mode = "Cycle", CycleLayers = "Gears|Shift 1" };
            var (vm, ss, set0, _) = Slots(new[] { ring }, Array.Empty<ShiftActivator>());
            var selected = Device(vm, 0, "Shift 1=Hold,Any,Button 9", "Shift 1>k09=0000FF", selected: true);
            set0.Rows.Add(Row("Shift 1"));
            RebuildTabs(vm);

            PadForge.Views.PadPage.AddLayer(set0, 0, Layer("Shift 1"), vm.Pads);
            ss.UpdatePadSettingsFromViewModels();

            Assert.Equal(2, set0.ShiftActivators.Count);
            Assert.Equal("Shift 1", Assert.Single(set0.Rows).LayerMask);
            Assert.Equal("Shift 1=Hold,Any,Button 9", selected.Setting.GyroActivation);
            Assert.Equal(0x0000FF, KeyColor(selected.Config, "Shift 1", 0x09));
        }

        [Theory]
        // Every entry keyed by the old mask is renamed in place, and the rest keep their text and order.
        [InlineData("Base=Hold,Any,B1;Shift1=Toggle,All,B3;Shift2=Hold,Any,B4", "Shift1", "Aim", false, "Base=Hold,Any,B1;Aim=Toggle,All,B3;Shift2=Hold,Any,B4")]
        // A mask that only starts with the old one is another layer.
        [InlineData("Shift10=Hold,Any,B1", "Shift1", "Aim", false, "Shift10=Hold,Any,B1")]
        // An entry under the new mask stays, and the old one with it, unless it is a leftover.
        [InlineData("Shift1=Hold,Any,B1;Aim=Toggle,Any,B2", "Shift1", "Aim", false, "Shift1=Hold,Any,B1;Aim=Toggle,Any,B2")]
        [InlineData("Shift1=Hold,Any,B1;Aim=Toggle,Any,B2", "Shift1", "Aim", true, "Aim=Hold,Any,B1")]
        [InlineData("Aim=Toggle,Any,B2;Shift1=Hold,Any,B1", "Shift1", "Aim", true, "Aim=Hold,Any,B1")]
        // A leftover goes even when the renamed layer has no entry to take its place.
        [InlineData("Base=Hold,Any,B1;Aim=Toggle,Any,B2", "Shift1", "Aim", true, "Base=Hold,Any,B1")]
        [InlineData("Base=Hold,Any,B1;Aim=Toggle,Any,B2", "Shift1", "Aim", false, "Base=Hold,Any,B1;Aim=Toggle,Any,B2")]
        // A new mask the text cannot use as a key.
        [InlineData("Shift1=Hold,Any,B1", "Shift1", "A;m", true, "Shift1=Hold,Any,B1")]
        [InlineData("Shift1=Hold,Any,B1", "Shift1", "A=m", true, "Shift1=Hold,Any,B1")]
        // Base is never renamed, and nothing is renamed to Base.
        [InlineData("Base=Hold,Any,B1", "Base", "Aim", true, "Base=Hold,Any,B1")]
        [InlineData("Shift1=Hold,Any,B1;Base=Toggle,Any,B2", "Shift1", "Base", true, "Shift1=Hold,Any,B1;Base=Toggle,Any,B2")]
        // A comma in a mask is part of the key.
        [InlineData("Shift1=Hold,Any,B1", "Shift1", "Aim, Fire", false, "Aim, Fire=Hold,Any,B1")]
        [InlineData("", "Shift1", "Aim", true, "")]
        public void GyroActivation_RenameLayer(string text, string oldMask, string newMask, bool replace, string expected)
            => Assert.Equal(expected, GyroActivation.RenameLayer(text, oldMask, newMask, replace));

        [Theory]
        [InlineData("Base=Hold,Any,B1;Shift1=Toggle,All,B3;Shift2=Hold,Any,B4", "Shift1", "Base=Hold,Any,B1;Shift2=Hold,Any,B4")]
        [InlineData("Shift1=Hold,Any,B1", "Shift1", "")]
        [InlineData("Shift10=Hold,Any,B1", "Shift1", "Shift10=Hold,Any,B1")]
        [InlineData("Base=Hold,Any,B1", "Base", "Base=Hold,Any,B1")]
        [InlineData("", "Shift1", "")]
        public void GyroActivation_RemoveLayer(string text, string mask, string expected)
            => Assert.Equal(expected, GyroActivation.RemoveLayer(text, mask));

        [Fact]
        public void KeyColors_RenameLayer_MovesThatLayerOnly()
        {
            var lights = KeyLightingSettings.Parse("Base>k04=FF0000|Shift1>bg=off,k06=00FF00|Shift2>k07=0000FF");
            var renamed = lights.WithLayerRenamed("Shift1", "Aim");
            Assert.Equal("Base>k04=FF0000|Aim>bg=off,k06=00FF00|Shift2>k07=0000FF", renamed.Format());
            Assert.Equal("Aim", renamed.LayerOf("Aim").Mask);

            // A leftover under the new mask gives way only when told it is one.
            Assert.Same(lights, lights.WithLayerRenamed("Shift1", "Shift2"));
            Assert.Equal("Base>k04=FF0000|Shift2>bg=off,k06=00FF00",
                lights.WithLayerRenamed("Shift1", "Shift2", replace: true).Format());
            Assert.Equal("Base>k04=FF0000|Shift1>bg=off,k06=00FF00",
                lights.WithLayerRenamed("Missing", "Shift2", replace: true).Format());

            // Nothing moves onto or off Base, onto a mask the text cannot
            // hold, or from a layer with no colors.
            Assert.Same(lights, lights.WithLayerRenamed("Shift1", "Base", replace: true));
            Assert.Same(lights, lights.WithLayerRenamed("Base", "Aim", replace: true));
            Assert.Same(lights, lights.WithLayerRenamed("Shift1", "Aim, Fire", replace: true));
            Assert.Same(lights, lights.WithLayerRenamed("Missing", "Aim", replace: true));
        }

        [Fact]
        public void KeyColors_RemoveLayer_KeepsBaseAndTheOthers()
        {
            var lights = KeyLightingSettings.Parse("Base>k04=FF0000|Shift1>k06=00FF00|Shift2>k07=0000FF");
            Assert.Equal("Base>k04=FF0000|Shift2>k07=0000FF", lights.WithoutLayer("Shift1").Format());
            Assert.Same(lights, lights.WithoutLayer("Base"));
            Assert.Same(lights, lights.WithoutLayer("Missing"));
        }
    }
}
