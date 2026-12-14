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
    /// added later under a deleted one's name took over its settings.</summary>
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

        private sealed class Bench
        {
            public MainViewModel Vm;
            public SettingsService Ss;
            public MappingSet Set0, Set1;
            public PadSetting Selected, Second, OtherSlot;
            public DeviceSlotConfig SelectedColors, OtherSlotColors;
        }

        /// <summary>Slot 0 has layer Shift1 and two devices: the selected
        /// one and a second. Slot 1 holds its own Shift1, as a split
        /// import's twin does, with one device. Each device's gyro
        /// activation and key colors name Shift1, and slot 0 carries an
        /// import's gyro stamp that no device has taken yet.</summary>
        private static Bench Arrange()
        {
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            Array.Clear(SettingsManager.SlotCreated, 0, SettingsManager.SlotCreated.Length);
            SettingsManager.SlotCreated[0] = true;
            SettingsManager.SlotCreated[1] = true;

            var b = new Bench
            {
                Set0 = new MappingSet
                {
                    ShiftActivators = new List<ShiftActivator> { new() { LayerMask = "Shift1", LayerName = "Shift1" } },
                    WorkshopGyroActivation = StampText,
                },
                Set1 = new MappingSet
                {
                    ShiftActivators = new List<ShiftActivator> { new() { LayerMask = "Shift1", LayerName = "Shift1" } },
                },
            };
            SettingsManager.SlotMappingSets[0] = b.Set0;
            SettingsManager.SlotMappingSets[1] = b.Set1;

            Guid selected = Guid.NewGuid(), second = Guid.NewGuid(), other = Guid.NewGuid();
            b.Selected = AddDevice(selected, 0, SelectedText);
            b.Second = AddDevice(second, 0, SecondText);
            b.OtherSlot = AddDevice(other, 1, OtherSlotText);

            b.Vm = new MainViewModel();
            b.Ss = new SettingsService(b.Vm);

            // The pad must have a selected device, or the save's push skips
            // it and the view model's stale text never reaches the device.
            var pad0 = b.Vm.Pads[0];
            var mapped0 = new PadViewModel.MappedDeviceInfo { InstanceGuid = selected };
            pad0.MappedDevices.Add(mapped0);
            pad0.MappedDevices.Add(new PadViewModel.MappedDeviceInfo { InstanceGuid = second });
            pad0.SelectedMappedDevice = mapped0;
            pad0.GyroActivation = SelectedText;
            pad0.EnsureDeviceSlotConfigsForMappedDevices();
            b.SelectedColors = pad0.PeekDeviceConfig(selected);
            b.SelectedColors.KeyLighting = Colors;

            var pad1 = b.Vm.Pads[1];
            var mapped1 = new PadViewModel.MappedDeviceInfo { InstanceGuid = other };
            pad1.MappedDevices.Add(mapped1);
            pad1.SelectedMappedDevice = mapped1;
            pad1.GyroActivation = OtherSlotText;
            pad1.EnsureDeviceSlotConfigsForMappedDevices();
            b.OtherSlotColors = pad1.PeekDeviceConfig(other);
            b.OtherSlotColors.KeyLighting = Colors;

            foreach (var pad in b.Vm.Pads)
            {
                var set = SettingsManager.SlotMappingSets[pad.PadIndex];
                if (set != null) pad.RebuildLayerTabs(set.ShiftActivators);
            }
            return b;
        }

        private static PadSetting AddDevice(Guid guid, int slot, string gyroActivation)
        {
            lock (SettingsManager.UserDevices.SyncRoot)
                SettingsManager.UserDevices.Items.Add(new UserDevice { InstanceGuid = guid, IsOnline = true });
            var ps = new PadSetting { GyroActivation = gyroActivation };
            var us = new UserSetting { InstanceGuid = guid, MapTo = slot };
            us.SetPadSetting(ps);
            lock (SettingsManager.UserSettings.SyncRoot)
                SettingsManager.UserSettings.Items.Add(us);
            return ps;
        }

        /// <summary>The Shift Layer window's OK on a new name, in its order:
        /// the activator takes the new mask, the rename runs everywhere,
        /// every pad's tabs rebuild, the macros retag last, and the save
        /// pushes the view models down.</summary>
        [Fact]
        public void Rename_CarriesTheLayersGyroActivationAndKeyColors()
        {
            var b = Arrange();
            var renamed = b.Set0.ShiftActivators[0];
            renamed.LayerMask = "Aim";
            renamed.LayerName = "Aim";

            PadForge.Views.PadPage.RenameMaskEverywhere("Shift1", "Aim", renamed, b.Vm.Pads);
            foreach (var pad in b.Vm.Pads)
            {
                var set = SettingsManager.SlotMappingSets[pad.PadIndex];
                if (set != null) pad.RebuildLayerTabs(set.ShiftActivators);
            }
            PadForge.Views.PadPage.RetagMacrosEverywhere(b.Vm.Pads, "Shift1", "Aim");
            b.Ss.UpdatePadSettingsFromViewModels();

            // Same-window positive control: the rename itself landed on
            // both slots' activators.
            Assert.Equal("Aim", b.Set1.ShiftActivators[0].LayerMask);

            Assert.Equal("Base=Hold,Any,Button 1;Aim=Toggle,All,Button 3|Button 4", b.Selected.GyroActivation);
            Assert.Equal("Base=Hold,Any,Button 1;Aim=Toggle,All,Button 3|Button 4", b.Vm.Pads[0].GyroActivation);
            Assert.Equal("Aim=Toggle,Any,Button 2", b.Second.GyroActivation);
            Assert.Equal("Aim=Hold,All,Button 5", b.OtherSlot.GyroActivation);
            Assert.Equal("Aim=Hold,Any,Button 7", b.Set0.WorkshopGyroActivation);

            foreach (var cfg in new[] { b.SelectedColors, b.OtherSlotColors })
            {
                var lights = KeyLightingSettings.Parse(cfg.KeyLighting);
                Assert.Null(lights.LayerOf("Shift1"));
                Assert.Equal(0x00FF00, lights.LayerOf("Aim")?.Keys[0x06]);
                Assert.Equal(0xFF0000, lights.LayerOf("Base")?.Keys[0x04]);
            }
        }

        /// <summary>Delete Layer on slot 0, in ConfirmAndDeleteLayer's order:
        /// the delete, the tabs, then the save. Slot 0's devices lose the
        /// layer's gyro activation and key colors, as the slot loses its
        /// rows. Slot 1 keeps its own Shift1 and everything keyed to it.</summary>
        [Fact]
        public void Delete_DropsTheLayersGyroActivationAndKeyColors_OnItsSlotOnly()
        {
            var b = Arrange();

            PadForge.Views.PadPage.ExecuteLayerDelete(b.Set0, b.Set0.ShiftActivators[0], "Shift1", b.Vm.Pads);
            b.Vm.Pads[0].RebuildLayerTabs(b.Set0.ShiftActivators);
            b.Ss.UpdatePadSettingsFromViewModels();

            // Positive control: the delete removed slot 0's activator.
            Assert.Empty(b.Set0.ShiftActivators);

            Assert.Equal("Base=Hold,Any,Button 1", b.Selected.GyroActivation);
            Assert.Equal("Base=Hold,Any,Button 1", b.Vm.Pads[0].GyroActivation);
            Assert.Equal("", b.Second.GyroActivation);
            Assert.Equal("", b.Set0.WorkshopGyroActivation);
            var lights = KeyLightingSettings.Parse(b.SelectedColors.KeyLighting);
            Assert.Null(lights.LayerOf("Shift1"));
            Assert.Equal(0xFF0000, lights.LayerOf("Base")?.Keys[0x04]);

            Assert.Equal(OtherSlotText, b.OtherSlot.GyroActivation);
            Assert.Equal(OtherSlotText, b.Vm.Pads[1].GyroActivation);
            Assert.Equal(0x00FF00, KeyLightingSettings.Parse(b.OtherSlotColors.KeyLighting).LayerOf("Shift1")?.Keys[0x06]);
        }

        [Theory]
        // Every entry keyed by the old mask is renamed in place, and the rest keep their text and order.
        [InlineData("Base=Hold,Any,B1;Shift1=Toggle,All,B3;Shift2=Hold,Any,B4", "Shift1", "Aim", "Base=Hold,Any,B1;Aim=Toggle,All,B3;Shift2=Hold,Any,B4")]
        // A mask that only starts with the old one is another layer.
        [InlineData("Shift10=Hold,Any,B1", "Shift1", "Aim", "Shift10=Hold,Any,B1")]
        // An entry already keyed by the new mask is never overwritten.
        [InlineData("Shift1=Hold,Any,B1;Aim=Toggle,Any,B2", "Shift1", "Aim", "Shift1=Hold,Any,B1;Aim=Toggle,Any,B2")]
        // A new mask the text cannot use as a key.
        [InlineData("Shift1=Hold,Any,B1", "Shift1", "A;m", "Shift1=Hold,Any,B1")]
        [InlineData("Shift1=Hold,Any,B1", "Shift1", "A=m", "Shift1=Hold,Any,B1")]
        // Base is never renamed, and nothing is renamed to Base.
        [InlineData("Base=Hold,Any,B1", "Base", "Aim", "Base=Hold,Any,B1")]
        [InlineData("Shift1=Hold,Any,B1", "Shift1", "Base", "Shift1=Hold,Any,B1")]
        // A comma in a mask is part of the key.
        [InlineData("Shift1=Hold,Any,B1", "Shift1", "Aim, Fire", "Aim, Fire=Hold,Any,B1")]
        [InlineData("", "Shift1", "Aim", "")]
        public void GyroActivation_RenameLayer(string text, string oldMask, string newMask, string expected)
        {
            string renamed = GyroActivation.RenameLayer(text, oldMask, newMask);
            Assert.Equal(expected, renamed);
            if (renamed != text)
                Assert.Equal(GyroActivation.Parse(text)[oldMask].Mode, GyroActivation.Parse(renamed)[newMask].Mode);
        }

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

            // Nothing moves onto a mask that has colors, onto or off Base,
            // onto a mask the text cannot hold, or from a layer with none.
            Assert.Same(lights, lights.WithLayerRenamed("Shift1", "Shift2"));
            Assert.Same(lights, lights.WithLayerRenamed("Shift1", "Base"));
            Assert.Same(lights, lights.WithLayerRenamed("Base", "Aim"));
            Assert.Same(lights, lights.WithLayerRenamed("Shift1", "Aim, Fire"));
            Assert.Same(lights, lights.WithLayerRenamed("Missing", "Aim"));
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
