using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The writers that change a live mapping set or pad setting in place
    /// while the window is hidden: the grid's push (the 250 ms autosave tick
    /// after an edit made just before the window went to the tray), the pad
    /// settings' push, the merge from the legacy entries and the re-key of
    /// the sources that name a device. Each reports the change once it is
    /// made, so a quiet slot decided on before it is decided again from the
    /// written rows.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class SlotQuietInPlaceEditTests : IDisposable
    {
        private static readonly Guid Pad = new("2a000000-0000-4000-8000-0000000000a2");
                private static readonly Guid Gone = new("2c000000-0000-4000-8000-0000000000c2");

        private readonly bool _stale = InputService.VmMappingsStale;
        private readonly bool _suppress = InputService.SuppressMappingEditPush;

        public void Dispose()
        {
            InputService.VmMappingsStale = _stale;
            InputService.SuppressMappingEditPush = _suppress;
        }

        /// <summary>A row's sources swapped in place for a count that rises
        /// while its key is held, as the grid's push swaps them, and the swap
        /// reported as the writers report it: the slot is decided again and
        /// turns impure, so the count rises with no input moving.</summary>
        [Fact]
        public void ASourceSwappedInPlaceAndReported_IsDecidedOnAgain()
        {
            var skipped = SlotQuietScript.Compare(new[] { Pad }, () =>
            {
                var set = new MappingSet();
                set.Rows.Add(SlotQuietScript.Row("ButtonA", "Button 0"));
                set.Rows.Add(SlotQuietScript.Row("RightThumbAxisY", "Axis 3"));
                return set;
            }, rig => pass =>
            {
                if (pass == 3) rig.Pads[0].Pad.UpdateButton(6, true);
                if (pass == 7)
                {
                    string pad = Pad.ToString();
                    var row = SettingsManager.SlotMappingSets[0].Rows.Single(r => r.Target == "RightThumbAxisY");
                    row.Sources = new List<MappingSource>
                    {
                        new()
                        {
                            Kind = "Incremental", DeviceGuid = pad, Descriptor = "", ParamUp = "Button 6", ParamDown = "Button 7",
                            ParamUpDeviceGuid = pad, ParamDownDeviceGuid = pad, ParamRate = 0.5, ParamMin = -1, ParamMax = 1,
                        },
                    };
                    InputManager.NoteConfigurationEdited();
                }
                if (pass == 12) rig.Pads[0].Pad.UpdateButton(6, false);
            }, 16, engine: false, out var full);
            // The count rises with the reuse off while the key stays held.
            Assert.NotEqual(full[8].Outputs[0].ThumbRY, full[11].Outputs[0].ThumbRY);
            Assert.Contains(6, skipped);
            Assert.DoesNotContain(skipped, p => p >= 7);
        }

        /// <summary>The user's chain: a new input for A picked in the grid,
        /// pushed by the autosave tick while the window is in the tray. The
        /// new input is a button already held, so only running the rows shows
        /// the edit.</summary>
        [Fact]
        public void AGridEditPushedWhileHidden_ReachesTheOutputs()
        {
            InputService.VmMappingsStale = false;
            InputService.SuppressMappingEditPush = false;
            var skipped = SlotQuietScript.Compare(new[] { Pad }, () =>
            {
                var set = new MappingSet();
                set.Rows.Add(SlotQuietScript.Row("ButtonA", "Button 0"));
                return set;
            }, rig =>
            {
                var vm = new MainViewModel();
                var ss = new SettingsService(vm);
                typeof(InputService).GetMethod("RefreshMappingsCore", BindingFlags.NonPublic | BindingFlags.Static)!
                    .Invoke(null, new object[] { vm.Pads[0] });
                vm.Pads[0].MappingsViewLoaded = true;
                // The grid's rows reach the set once before the run.
                ss.PushUiExtraSourcesIntoSlotMappingSets();
                return pass =>
                {
                    if (pass == 3) rig.Pads[0].Pad.UpdateButton(1, true);
                    if (pass == 7)
                    {
                        vm.Pads[0].Mappings.Single(m => m.TargetSettingName == "ButtonA").SourceDescriptor = "Button 1";
                        ss.PushUiExtraSourcesIntoSlotMappingSets();
                        var row = SettingsManager.SlotMappingSets[0].Rows.Single(r => r.Target == "ButtonA" && r.LayerMask == "Base");
                        Assert.Equal("Button 1", row.Sources[0].Descriptor);
                    }
                };
            }, 14, engine: false, out var full);
            Assert.True(full[7].Outputs[0].IsButtonPressed(PadForge.Engine.Gamepad.A));
            Assert.Contains(6, skipped);
            Assert.Contains(13, skipped);
        }

        /// <summary>Each writer that changes a live set or pad setting in
        /// place reports it.</summary>
        [Fact]
        public void EachInPlaceWriter_ReportsTheChange()
        {
            InputService.VmMappingsStale = false;
            InputService.SuppressMappingEditPush = false;
            var set = new MappingSet();
            set.Rows.Add(SlotQuietScript.Row("ButtonA", "Button 0"));
            using var rig = new SlotQuietTests.Rig(new[] { Pad }, set, () => new PadSetting());
            var vm = new MainViewModel();
            var ss = new SettingsService(vm);
            typeof(InputService).GetMethod("RefreshMappingsCore", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, new object[] { vm.Pads[0] });
            vm.Pads[0].MappingsViewLoaded = true;
            var writers = new (string Name, Action Write)[]
            {
                ("the grid's push", ss.PushUiExtraSourcesIntoSlotMappingSets),
                ("the pad settings' push", ss.UpdatePadSettingsFromViewModels),
                ("the flush before a device change", ss.FlushPendingDeviceEdits),
                ("the merge from the legacy entries", SettingsService.RefreshMappingSetsFromLegacy),
                ("the re-key of the sources", () => InputService.RemapDeviceGuidsInSlotMappingSets(
                    new Dictionary<string, string> { [Gone.ToString()] = Pad.ToString() })),
            };
            foreach (var (name, write) in writers)
            {
                int before = InputManager.ConfigurationGeneration;
                write();
                Assert.True(InputManager.ConfigurationGeneration != before, name);
            }
        }
    }
}
