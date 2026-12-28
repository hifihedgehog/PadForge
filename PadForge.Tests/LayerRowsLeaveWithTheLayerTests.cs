using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;
using PadPage = PadForge.Views.PadPage;

namespace PadForge.Tests
{
    /// <summary>A mapping list open on a shift layer is saved under that
    /// layer's name, one row for each target, and a change of the open layer
    /// saves the list first. A layer deleted, renamed or left out of loaded
    /// settings while a list was still open on it therefore got its rows
    /// back under a name no layer of the controller had, and a layer added
    /// later under that name started with them. The list goes to Base before
    /// the layer goes. Two Xbox controllers here have the layers Shift1 and
    /// Shift2 each, and the services are wired as the window wires them, so
    /// a change of the open layer saves the lists as it does there.</summary>
    [Collection("SettingsManagerStatics")]
    public sealed class LayerRowsLeaveWithTheLayerTests : IDisposable
    {
        private static readonly Guid Pad = new("6c1f0d52-8a3e-4c56-9b0f-2f5f3a7d1e44");

        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly List<ProfileData> _profiles = SettingsManager.Profiles;
        private readonly string _active = SettingsManager.ActiveProfileId;
        private readonly ProfileData _pendingDefault = SettingsManager.PendingDefaultSnapshot;
        private readonly bool[] _created = SettingsManager.SlotCreated;
        private readonly bool[] _enabled = SettingsManager.SlotEnabled;
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        private readonly Action _afterRefresh = SettingsService.AfterMappingSetsRefreshed;
        private readonly bool _stale = InputService.VmMappingsStale;
        private readonly bool _reloading = InputService.SuppressMappingEditPush;
        private readonly Func<IReadOnlyList<string>> _userPresets = HMaestroProfileCatalog.UserProfilesProvider;
        private readonly SlotOrdersScope _orders = new(xbox: new[] { 0, 1 });

        private readonly MainViewModel _vm;
        private readonly SettingsService _store;
        private readonly InputService _service;

        public LayerRowsLeaveWithTheLayerTests()
        {
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.Profiles = new List<ProfileData>();
            SettingsManager.ActiveProfileId = null;
            SettingsManager.PendingDefaultSnapshot = null;
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            InputService.VmMappingsStale = false;
            InputService.SuppressMappingEditPush = false;
            SettingsManager.UserDevices.Items.Add(new UserDevice
            {
                InstanceGuid = Pad, ProductGuid = Pad, ProductName = "Layer test pad", InstanceName = "Layer test pad",
                IsOnline = true, CapType = InputDeviceType.Gamepad, CapAxeCount = 6, CapButtonCount = 11, CapPovCount = 1,
            });
            foreach (int slot in new[] { 0, 1 })
            {
                SettingsManager.SlotCreated[slot] = SettingsManager.SlotEnabled[slot] = true;
                SettingsManager.SlotMappingSets[slot] = SetWith("Shift1", "Shift2");
                var setting = new UserSetting { InstanceGuid = Pad, ProductGuid = Pad, MapTo = slot };
                setting.SetPadSetting(new PadSetting());
                SettingsManager.UserSettings.Items.Add(setting);
            }

            _vm = new MainViewModel();
            _store = new SettingsService(_vm);
            _service = new InputService(_vm) { SettingsService = _store };
        }

        public void Dispose()
        {
            _orders.Dispose();
            SettingsManager.UserSettings = _settings;
            SettingsManager.UserDevices = _devices;
            SettingsManager.Profiles = _profiles;
            SettingsManager.ActiveProfileId = _active;
            SettingsManager.PendingDefaultSnapshot = _pendingDefault;
            SettingsManager.SlotCreated = _created;
            SettingsManager.SlotEnabled = _enabled;
            SettingsManager.SlotMappingSets = _sets;
            SettingsService.AfterMappingSetsRefreshed = _afterRefresh;
            InputService.VmMappingsStale = _stale;
            InputService.SuppressMappingEditPush = _reloading;
            HMaestroProfileCatalog.UserProfilesProvider = _userPresets;
        }

        private static ShiftActivator Layer(string mask)
            => new() { LayerMask = mask, LayerName = mask, Mode = "Hold", Descriptor = "Button 9", DeviceGuid = Pad.ToString() };

        private static MappingRow Row(string mask, string input) => new()
        {
            Target = "ButtonA", LayerMask = mask,
            Sources = { new MappingSource { Kind = "Direct", Descriptor = input, DeviceGuid = Pad.ToString() } },
        };

        /// <summary>A set with these layers. The A button is mapped to Button
        /// 0 in Base, to Button 1 in the first layer, and so on.</summary>
        private static MappingSet SetWith(params string[] layers)
        {
            var set = new MappingSet();
            set.Rows.Add(Row("Base", "Button 0"));
            for (int i = 0; i < layers.Length; i++)
            {
                set.ShiftActivators.Add(Layer(layers[i]));
                set.Rows.Add(Row(layers[i], "Button " + (i + 1)));
            }
            return set;
        }

        /// <summary>The controller's mapping list, opened on a layer as a
        /// click on its tab opens it.</summary>
        private PadViewModel Open(int slot, string layer)
        {
            var pad = _vm.Pads[slot];
            pad.RebuildLayerTabs(SettingsManager.SlotMappingSets[slot].ShiftActivators);
            pad.ActiveLayerMask = layer;
            Assert.True(pad.MappingsViewLoaded);
            return pad;
        }

        private static MappingItem ButtonA(PadViewModel pad)
            => pad.Mappings.Single(m => m.TargetSettingName == "ButtonA");

        private static string[] Tabs(PadViewModel pad) => pad.LayerTabs.Select(t => t.LayerMask).ToArray();

        /// <summary>The names the slot has mapping rows under.</summary>
        private static string[] Names(int slot)
            => SettingsManager.SlotMappingSets[slot].Rows.Select(r => r.LayerMask).Distinct().OrderBy(m => m, StringComparer.Ordinal).ToArray();

        /// <summary>The input on the A button in a layer, as stored, with its
        /// deadzone.</summary>
        private static (string, int) Stored(int slot, string mask)
        {
            var row = Assert.Single(SettingsManager.SlotMappingSets[slot].Rows, r => r.LayerMask == mask && r.Target == "ButtonA");
            var source = Assert.Single(row.Sources);
            return (source.Descriptor, source.DeadZone);
        }

        /// <summary>The Shift Layer window's OK on a new name for the first
        /// layer of the controller on screen, in its order
        /// (PadPage.ShiftLayer_Configure_Click).</summary>
        private void Rename(PadViewModel onScreen, string newMask)
        {
            var activators = SettingsManager.SlotMappingSets[onScreen.PadIndex].ShiftActivators;
            var layer = activators[0];
            string oldMask = layer.LayerMask;
            using (InputService.EnterMenuEdit())
            {
                layer.LayerMask = layer.LayerName = newMask;
                PadPage.RenameLayer(onScreen, oldMask, layer, _vm.Pads);
                onScreen.RebuildLayerTabs(activators);
                PadPage.RetagMacrosEverywhere(_vm.Pads, oldMask, newMask);
            }
            onScreen.ActiveLayerMask = newMask;
        }

        private static void WithFile(Action<string> action)
        {
            string file = Path.Combine(Path.GetTempPath(), "PadForge-layer-rows-" + Guid.NewGuid().ToString("N") + ".xml");
            try { action(file); }
            finally
            {
                File.Delete(file);
                File.Delete(file + ".bak");
            }
        }

        /// <summary>Delete Layer with the list open on the layer and an edit
        /// not saved yet. Its rows go and stay gone, Base and the other layer
        /// keep theirs, and so does the second controller, whose list is open
        /// on its own layer of the same name.</summary>
        [Fact]
        public void ADelete_TakesTheRowsOfAListOpenOnTheLayer()
        {
            var set = SettingsManager.SlotMappingSets[0];
            var pad = Open(0, "Shift1");
            var other = Open(1, "Shift1");

            // Positive control: a change of the open layer saves the list
            // under the layer it leaves.
            ButtonA(pad).MappingDeadZone = 70;
            pad.ActiveLayerMask = "Shift2";
            Assert.Equal(("Button 1", 70), Stored(0, "Shift1"));

            pad.ActiveLayerMask = "Shift1";
            ButtonA(pad).MappingDeadZone = 80;
            PadPage.DeleteLayer(pad, set, set.ShiftActivators[0], _vm.Pads);

            Assert.Equal("Base", pad.ActiveLayerMask);
            Assert.Equal(new[] { "Base", "Shift2" }, Tabs(pad));
            Assert.Equal("Button 0", ButtonA(pad).SourceDescriptor);
            Assert.Equal(new[] { "Base", "Shift2" }, Names(0));
            _store.UpdatePadSettingsFromViewModels();
            Assert.Equal(new[] { "Base", "Shift2" }, Names(0));
            Assert.Equal(("Button 0", 50), Stored(0, "Base"));
            Assert.Equal(("Button 2", 50), Stored(0, "Shift2"));

            Assert.Equal("Shift1", other.ActiveLayerMask);
            Assert.Equal(("Button 1", 50), Stored(1, "Shift1"));

            // A layer added later under the name starts empty.
            PadPage.AddLayer(set, 0, Layer("Shift1"), _vm.Pads);
            pad.RebuildLayerTabs(set.ShiftActivators);
            pad.ActiveLayerMask = "Shift1";
            Assert.False(ButtonA(pad).HasAnySource);
        }

        /// <summary>A rename reaches a layer of the same name on the second
        /// controller, as an import splits one layer over two. Both lists are
        /// open on it, each with an edit not saved yet. Both follow the layer
        /// with their edits, and no row stays under the old name.</summary>
        [Fact]
        public void ARename_TakesTheRowsOfEveryListOpenOnTheLayer()
        {
            var first = Open(0, "Shift1");
            var second = Open(1, "Shift1");
            ButtonA(first).MappingDeadZone = 70;
            ButtonA(second).MappingDeadZone = 80;

            Rename(first, "Aim");

            foreach (var (pad, deadZone) in new[] { (first, 70), (second, 80) })
            {
                Assert.Equal("Aim", pad.ActiveLayerMask);
                Assert.Equal(new[] { "Base", "Aim", "Shift2" }, Tabs(pad));
                Assert.Equal(new[] { "Aim", "Base", "Shift2" }, Names(pad.PadIndex));
                Assert.Equal(("Button 1", deadZone), Stored(pad.PadIndex, "Aim"));
                Assert.Equal(("Button 1", deadZone), (ButtonA(pad).SourceDescriptor, ButtonA(pad).MappingDeadZone));
            }
        }

        /// <summary>The second controller has a layer of the new name too, so
        /// it keeps both of its layers. Its list stays open on the one it was
        /// open on, and each layer keeps its rows.</summary>
        [Fact]
        public void ARename_LeavesAListOnTheLayerItsControllerKeeps()
        {
            SettingsManager.SlotMappingSets[1] = SetWith("Shift1", "Aim");
            var first = Open(0, "Shift1");
            var second = Open(1, "Shift1");
            ButtonA(second).MappingDeadZone = 80;

            Rename(first, "Aim");

            Assert.Equal("Aim", first.ActiveLayerMask);
            Assert.Equal("Shift1", second.ActiveLayerMask);
            Assert.Equal(new[] { "Base", "Shift1", "Aim" }, Tabs(second));
            Assert.Equal(new[] { "Aim", "Base", "Shift1" }, Names(1));
            Assert.Equal(("Button 1", 80), Stored(1, "Shift1"));
            Assert.Equal(("Button 2", 50), Stored(1, "Aim"));
            Assert.Equal(("Button 1", 80), (ButtonA(second).SourceDescriptor, ButtonA(second).MappingDeadZone));
        }

        /// <summary>Reload on the Settings page, with the list open on a layer
        /// added since the last save. The file has no such layer, so the list
        /// shows Base again and the next save writes nothing under the
        /// layer's name.</summary>
        [Fact]
        public void AReloadOfAFileWithoutTheLayer_ShowsBase()
        {
            WithFile(file =>
            {
                SettingsManager.SlotMappingSets[0] = SetWith();
                Assert.True(_store.SaveToFile(file));
                typeof(SettingsService).GetField("_settingsFilePath", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(_store, file);
                SettingsManager.SlotMappingSets[0] = SetWith("Shift1");
                var pad = Open(0, "Shift1");

                _store.Reload();

                Assert.Equal("Base", pad.ActiveLayerMask);
                Assert.Equal(new[] { "Base" }, Tabs(pad));
                Assert.Equal("Button 0", ButtonA(pad).SourceDescriptor);
                _store.UpdatePadSettingsFromViewModels();
                Assert.Equal(new[] { "Base" }, Names(0));
            });
        }

        /// <summary>The way back to a default profile nobody saved rebuilds
        /// the mappings without layers. The list open on a layer of the
        /// profile it leaves shows Base again, and neither the slot nor the
        /// saved default gets rows under the layer's name.</summary>
        [Fact]
        public void ADefaultProfileWithNoSnapshot_ShowsBase()
        {
            var pad = Open(0, "Shift1");
            Assert.Null(SettingsManager.PendingDefaultSnapshot);

            _service.ApplyDefaultProfile();

            Assert.Equal("Base", pad.ActiveLayerMask);
            Assert.Equal(new[] { "Base" }, Tabs(pad));
            Assert.Equal(new[] { "Base" }, Names(0));
            Assert.All(SettingsManager.PendingDefaultSnapshot.SlotMappingSets[0].Rows, r => Assert.Equal("Base", r.LayerMask));
        }

        /// <summary>Saved layers have their tabs once the file is read, also
        /// when the engine does not start with PadForge.</summary>
        [Fact]
        public void ALoad_GivesTheSavedLayersTheirTabs()
        {
            WithFile(file =>
            {
                Assert.True(_store.SaveToFile(file));

                var vm = new MainViewModel();
                Assert.Equal(new[] { "Base" }, Tabs(vm.Pads[0]));
                new SettingsService(vm).LoadFromFile(file);

                Assert.Equal(new[] { "Base", "Shift1", "Shift2" }, Tabs(vm.Pads[0]));
                Assert.Equal(new[] { "Base", "Shift1", "Shift2" }, Tabs(vm.Pads[1]));
            });
        }
    }
}
