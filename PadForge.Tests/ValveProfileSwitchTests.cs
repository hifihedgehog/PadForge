using System;
using System.Collections.Generic;
using System.Linq;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Models2D;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Switching an Extended slot from one Steam profile to another.
    ///
    /// <para>The three Valve wires are as unlike each other as the two
    /// Switch wires are, and they live under Extended, where the ProfileId
    /// setter did neither of the two things such a change needs. It never
    /// MOVED what was already bound (Nintendo has had that since the wire
    /// stamp landed, gated on the output type, so Valve never saw it), and
    /// it never AUTOMAPPED the targets the new wire adds. Both halves are
    /// gated on the wire stamp so a launch restore still touches
    /// nothing.</para>
    /// </summary>
    // Mutates SettingsManager statics, which are process-global.
    [Collection("SettingsManagerStatics")]
    public class ValveProfileSwitchTests : IDisposable
    {
        private const string Deck = "steam-deck";
        private const string SC2015 = "steam-controller";
        private const string SC2026 = "steam-controller-2";
        private const int Pad = 11;
        private static readonly Guid Dev = new("aaaaaaaa-bbbb-cccc-dddd-eeeeffff0011");

        private readonly SettingsCollection _savedSettings;
        private readonly MappingSet[] _savedSets;
        private readonly DeviceCollection _savedDevices;
        private readonly bool _savedCreated = SettingsManager.SlotCreated[Pad];

        public ValveProfileSwitchTests()
        {
            _savedSettings = SettingsManager.UserSettings;
            _savedSets = SettingsManager.SlotMappingSets;
            _savedDevices = SettingsManager.UserDevices;
        }

        public void Dispose()
        {
            SettingsManager.UserSettings = _savedSettings;
            SettingsManager.SlotMappingSets = _savedSets;
            SettingsManager.UserDevices = _savedDevices;
            SettingsManager.SlotCreated[Pad] = _savedCreated;
            SettingsManager.StampNintendoWire(Pad, null);
        }

        private static DeviceObjectItem Obj(int idx, DeviceObjectTypeFlags kind)
            => new() { InputIndex = idx, ObjectType = kind };

        /// <summary>A slot carrying the given raw bindings under the given
        /// wire, with a gamepad-shaped device assigned so the automap has
        /// something to bind from.</summary>
        private static PadSetting Arrange(string wire, bool withDevice,
            params (string Target, string Source)[] rows)
        {
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices = new DeviceCollection();

            if (withDevice)
            {
                var objs = new List<DeviceObjectItem>();
                for (int i = 0; i < 6; i++) objs.Add(Obj(i, DeviceObjectTypeFlags.AbsoluteAxis));
                for (int i = 0; i < 22; i++) objs.Add(Obj(i, DeviceObjectTypeFlags.PushButton));
                objs.Add(Obj(0, DeviceObjectTypeFlags.PointOfViewController));
                var ud = new UserDevice
                {
                    InstanceGuid = Dev,
                    CapType = (int)InputDeviceType.Gamepad,
                    DeviceObjects = objs.ToArray(),
                };
                lock (SettingsManager.UserDevices.SyncRoot)
                    SettingsManager.UserDevices.Items.Add(ud);
            }

            var ps = new PadSetting();
            foreach (var (t, src) in rows) ps.SetRawMapping(t, src);
            ps.FlushRawMappings();
            ps.UpdateChecksum();

            var us = new UserSetting { InstanceGuid = Dev, MapTo = Pad };
            us.SetPadSetting(ps);
            lock (SettingsManager.UserSettings.SyncRoot)
                SettingsManager.UserSettings.Items.Add(us);

            var ms = new MappingSet();
            foreach (var (t, src) in rows)
                ms.Rows.Add(new MappingRow
                {
                    Target = t,
                    Sources = new List<MappingSource>
                    {
                        new MappingSource { DeviceGuid = Dev.ToString(), Descriptor = src },
                    },
                });
            var sets = new MappingSet[InputManager.MaxPads];
            sets[Pad] = ms;
            SettingsManager.SlotMappingSets = sets;

            SettingsManager.StampNintendoWire(Pad, wire);
            return ps;
        }

        /// <summary>An Extended slot, built BEFORE the arrange. Setting
        /// OutputType assigns that type's default profile, and that
        /// assignment runs through this very setter, so a VM built after the
        /// stamp would consume it before the test ever changed a
        /// profile.</summary>
        private static PadViewModel ExtendedSlot()
            => new PadViewModel(Pad) { OutputType = VirtualControllerType.Extended };

        private static Dictionary<string, string> Raw(PadSetting ps)
            => (ps.RawMappingEntries ?? Array.Empty<RawMappingEntry>())
                .Where(e => !string.IsNullOrEmpty(e.Value))
                .ToDictionary(e => e.Key, e => e.Value);

        /// <summary>Deck to 2015: Steam moves from index 10 to 9, and the
        /// left pad click from 16 to 12. Left alone, index 10 on the 2015
        /// wire is the LEFT GRIP and index 16 is off the end of it.</summary>
        [Fact]
        public void SwitchingValveProfilesMovesTheBindingsToTheNewWire()
        {
            var vm = ExtendedSlot();
            var ps = Arrange(Deck, withDevice: false,
                ("RawBtn10", "Button 11"),     // Deck: Steam
                ("RawBtn16", "Button 17"));    // Deck: left pad click

            vm.ProfileId = SC2015;

            var raw = Raw(ps);
            Assert.Equal("Button 11", raw["RawBtn9"]);    // 2015: Steam
            Assert.Equal("Button 17", raw["RawBtn12"]);   // 2015: left pad click
            Assert.False(raw.ContainsKey("RawBtn10"));
            Assert.False(raw.ContainsKey("RawBtn16"));
        }

        /// <summary>The grid reads MappingSet rows, not PadSetting entries,
        /// so a translation that moved only the settings would leave every
        /// moved binding without a row.</summary>
        [Fact]
        public void TheSlotsMappingRowsMoveWithIt()
        {
            var vm = ExtendedSlot();
            Arrange(Deck, withDevice: false,
                ("RawBtn10", "Button 11"),
                ("RawBtn16", "Button 17"));

            vm.ProfileId = SC2015;

            var targets = SettingsManager.SlotMappingSets[Pad].Rows.Select(r => r.Target).ToList();
            Assert.Contains("RawBtn9", targets);
            Assert.Contains("RawBtn12", targets);
            Assert.DoesNotContain("RawBtn10", targets);
        }

        /// <summary>The 2015 pad has no right-stick click and no Quick Access
        /// button. The 2026 pad has both, so nothing was ever bound there and
        /// only the automap can fill them. The D-pad moves by its role, from
        /// the hat to the four buttons at 18-21.</summary>
        [Fact]
        public void SwitchingToAProfileWithMoreControlsAutoMapsTheNewOnes()
        {
            var vm = ExtendedSlot();
            var ps = Arrange(SC2015, withDevice: true,
                ("RawPov0Up", "POV 0 Up"), ("RawPov0Down", "POV 0 Down"),
                ("RawPov0Left", "POV 0 Left"), ("RawPov0Right", "POV 0 Right"));
            var before = Raw(Default(SC2015)).Keys.Select(t => NintendoPreviewMap.TranslateRawTarget(t, SC2015, SC2026)).ToHashSet();

            vm.ProfileId = SC2026;

            var raw = Raw(ps);
            Assert.Equal(new[] { "POV 0 Up", "POV 0 Down", "POV 0 Left", "POV 0 Right" },
                new[] { raw["RawBtn18"], raw["RawBtn19"], raw["RawBtn20"], raw["RawBtn21"] });
            var added = Raw(Default(SC2026)).Where(r => !before.Contains(r.Key)).ToList();
            Assert.NotEmpty(added);
            foreach (var (target, input) in added)
                Assert.True(raw.TryGetValue(target, out string has) && has == input,
                    target + " is a control the 2026 pad adds and came up empty, so the profile "
                    + "change never ran the automap for the controls it added");
        }

        /// <summary>A row the user cleared stays empty on the next preset,
        /// and the controls that preset adds still fill. The fill took each
        /// empty row for one the outgoing preset never had, so the Guide
        /// button a user had taken off came back with a pick of another
        /// preset. A D-pad cleared on a hat stays cleared on four buttons,
        /// and the motion pair and the trackpads count as rows too.</summary>
        [Theory]
        [InlineData(VirtualControllerType.Extended, SC2015, SC2026)]
        [InlineData(VirtualControllerType.Extended, Deck, SC2026)]
        [InlineData(VirtualControllerType.Extended, SC2026, SC2015)]
        [InlineData(VirtualControllerType.Extended, "steam-deck-composite", SInput)]
        [InlineData(VirtualControllerType.Extended, Deck, "steam-deck-composite")]
        [InlineData(VirtualControllerType.Nintendo, "switch-pro", "switch2-pro-controller")]
        [InlineData(VirtualControllerType.Nintendo, "switch2-pro-controller", "switch-pro")]
        public void ARowTheUserClearedStaysEmptyOnTheNextPreset(VirtualControllerType type, string from, string to)
        {
            var vm = new PadViewModel(Pad) { OutputType = type, ProfileId = from };
            Arrange(from, withDevice: true);
            var ud = SettingsManager.FindDeviceByInstanceGuid(Dev);
            (ud.HasTouchpad, ud.CapTouchpadCount, ud.HasGyro, ud.HasAccel) = (true, 2, true, true);
            var ps = Default(from, type);
            SettingsManager.UserSettings.Items[0].SetPadSetting(ps);
            SettingsService.RefreshMappingSetsFromLegacy();
            string[] roles = { "ButtonGuide", "ButtonA", "DPadUp", "LeftThumbAxisX" };
            foreach (var role in roles) Empty(NintendoPreviewMap.ToRaw(role, from));
            ps.MotionGyro = string.Empty;
            bool touch = !string.IsNullOrEmpty(ps.TouchpadX1);
            ps.TouchpadX1 = string.Empty;

            vm.ProfileId = to;

            var cleared = roles.Select(role => NintendoPreviewMap.ToRaw(role, to)).ToHashSet();
            var all = Raw(Default(to, type)).Keys;
            Assert.Equal(all.Where(r => !cleared.Contains(r)).OrderBy(r => r, StringComparer.Ordinal),
                Raw(ps).Where(r => !string.IsNullOrEmpty(r.Value)).Select(r => r.Key).OrderBy(r => r, StringComparer.Ordinal));
            Assert.Equal(4, all.Count(cleared.Contains));
            Assert.True(string.IsNullOrEmpty(ps.MotionGyro));
            Assert.Equal("Motion Accel", ps.MotionAccel);
            // The plain Deck preset has no trackpad rows to clear, so the
            // next preset fills its own.
            Assert.Equal(touch ? string.Empty : Default(to, type).TouchpadX1 ?? string.Empty, ps.TouchpadX1 ?? string.Empty);
        }

        private static PadSetting Default(string preset, VirtualControllerType type = VirtualControllerType.Extended)
            => SettingsManager.CreateDefaultPadSetting(SettingsManager.FindDeviceByInstanceGuid(Dev), type, preset);

        /// <summary>A launch restore stamps the incoming wire first, so the
        /// setter must do NOTHING: no move, and no refill of a target the
        /// user deliberately cleared.</summary>
        [Fact]
        public void ARestoreNeitherMovesNorRefills()
        {
            var vm = ExtendedSlot();
            var ps = Arrange(SC2026, withDevice: true, ("RawBtn10", "Button 11"));

            vm.ProfileId = SC2026;

            var raw = Raw(ps);
            Assert.Equal("Button 11", raw["RawBtn10"]);
            Assert.Single(raw);
        }

        /// <summary>An unlettered Extended profile has numbered rows and no
        /// role table. NintendoPreviewMap falls back to the Switch Pro table
        /// for an id it does not know, so translating one would move its
        /// bindings onto a wire that has nothing to do with it.</summary>
        [Fact]
        public void ANumberedProfileIsNeverTranslated()
        {
            var vm = ExtendedSlot();
            var ps = Arrange(HMaestroProfileCatalog.CustomProfileId, withDevice: false,
                ("RawBtn10", "Button 11"),
                ("RawBtn16", "Button 17"));

            vm.ProfileId = SC2026;

            var raw = Raw(ps);
            Assert.Equal("Button 11", raw["RawBtn10"]);
            Assert.Equal("Button 17", raw["RawBtn16"]);
        }

        private const string SInput = "sinput";
        private const string Numbered = HMaestroProfileCatalog.CustomProfileId;

        /// <summary>The raw rows the automap gives the arranged gamepad on a
        /// preset.</summary>
        private static string Automap(string preset, ExtendedSlotConfig layout)
            => Lines(Raw(SettingsManager.CreateDefaultPadSetting(SettingsManager.FindDeviceByInstanceGuid(Dev),
                VirtualControllerType.Extended, preset, layout)));

        /// <summary>The slot's raw rows that have a source.</summary>
        private static string RawRows()
            => Lines(SettingsManager.SlotMappingSets[Pad].Rows
                .Where(r => r.Target.StartsWith("Raw", StringComparison.Ordinal) && r.Sources.Count > 0)
                .Select(r => KeyValuePair.Create(r.Target, Assert.Single(r.Sources).Descriptor)));

        private static string Lines(IEnumerable<KeyValuePair<string, string>> rows)
            => string.Join(", ", rows.Select(r => r.Key + "=" + r.Value).OrderBy(r => r, StringComparer.Ordinal));

        /// <summary>An Extended slot on the Custom preset with a gamepad on
        /// it: the rows the automap makes, in a grid that shows them and has
        /// been saved once.</summary>
        private static PadViewModel NumberedSlotWithAGamepad(ExtendedSlotConfig madeOver, out SettingsService service)
        {
            var main = new MainViewModel();
            service = new SettingsService(main);
            var pad = main.Pads[Pad];
            pad.OutputType = VirtualControllerType.Extended;
            Assert.Equal(Numbered, pad.ProfileId);
            SettingsManager.SlotCreated[Pad] = true;
            Arrange(Numbered, withDevice: true, Array.Empty<(string, string)>());
            SettingsManager.UserSettings.Items[0].SetPadSetting(SettingsManager.CreateDefaultPadSetting(
                SettingsManager.FindDeviceByInstanceGuid(Dev), VirtualControllerType.Extended,
                Numbered, madeOver ?? pad.ExtendedConfig));
            SettingsService.RefreshMappingSetsFromLegacy();
            Save(pad, service);
            return pad;
        }

        /// <summary>The grid reads the rows and a save writes them back.</summary>
        private static void Save(PadViewModel pad, SettingsService service)
        {
            InputService.RefreshMappingsToViewModel(pad);
            service.PushUiExtraSourcesIntoSlotMappingSets();
        }

        /// <summary>The Custom preset numbers its buttons, and the automap
        /// puts a gamepad on them in SDL's order: the left bumper is raw
        /// button 4, which is D-pad Up on SInput's wire. A pad whose rows are
        /// still the ones the automap made is mapped again for the preset
        /// that was picked, and again on the way back. A change of type made
        /// those rows over the layout the slot had before, eleven buttons
        /// long, and they count the same.</summary>
        [Theory]
        [InlineData(SInput, false)]
        [InlineData(SInput, true)]
        [InlineData(SC2015, false)]
        [InlineData(SC2026, false)]
        [InlineData(Deck, false)]
        public void TheAutomapsRowsAreMadeAgainBetweenNumberedAndNamedControls(string named, bool typeChange)
        {
            var pad = NumberedSlotWithAGamepad(typeChange ? new ExtendedSlotConfig() : null, out var service);
            var numbered = new ExtendedSlotConfig { ButtonCount = pad.ExtendedConfig.ButtonCount };
            Assert.Equal(Automap(Numbered, typeChange ? new ExtendedSlotConfig() : numbered), RawRows());

            pad.ProfileId = named;
            Assert.Equal(Automap(named, null), RawRows());

            Save(pad, service);
            pad.ProfileId = Numbered;
            Assert.Equal(Automap(Numbered, numbered), RawRows());
        }

        /// <summary>One row the user changed makes the pad's rows the user's,
        /// and every one of them keeps its number.</summary>
        [Fact]
        public void RowsTheUserChangedKeepTheirNumbers()
        {
            var pad = NumberedSlotWithAGamepad(null, out _);
            SettingsManager.SlotMappingSets[Pad].Rows.Single(r => r.Target == "RawBtn5").Sources[0].Descriptor = "Button 9";

            pad.ProfileId = SInput;

            Assert.Contains("RawBtn4=Button 4, RawBtn5=Button 9, RawBtn6=Button 6,", RawRows());
        }

        /// <summary>An input whose row the user emptied gets none on the way
        /// back to numbers.</summary>
        [Fact]
        public void AnEmptiedRowStaysEmptyOnTheWayBackToNumbers()
        {
            var pad = NumberedSlotWithAGamepad(null, out var service);
            pad.ProfileId = SInput;
            Save(pad, service);
            Empty("RawBtn16");   // SInput: Guide

            pad.ProfileId = Numbered;

            string rows = RawRows();
            Assert.DoesNotContain("=Button 10", rows);
            Assert.Contains("RawBtn4=Button 4, RawBtn5=Button 5, RawBtn6=Button 6,", rows);
        }

        /// <summary>From numbers to names the input counts, since a numbered
        /// row has no role: the Guide button and the left trigger whose rows
        /// the user emptied on Custom get none on SInput, whether the rest is
        /// mapped again or, with a row of the user's own, keeps its numbers.
        /// Half of the trigger on another row does not bring its own row
        /// back.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AnEmptiedRowStaysEmptyOnTheWayToNames(bool ownRow)
        {
            var pad = NumberedSlotWithAGamepad(null, out _);
            Empty("RawBtn10");
            Empty("RawAxis2");
            if (ownRow)
            {
                SettingsManager.SlotMappingSets[Pad].Rows.Single(r => r.Target == "RawAxis5").Sources[0].Descriptor = "IHAxis 2";
                var ps = SettingsManager.UserSettings.Items[0].GetPadSetting();
                ps.SetRawMapping("RawAxis5", "IHAxis 2");
                ps.FlushRawMappings();
            }

            pad.ProfileId = SInput;

            string rows = RawRows();
            Assert.DoesNotContain("=Button 10", rows);
            Assert.DoesNotContain("=Axis 2", rows);
            Assert.Contains(ownRow ? "RawAxis5=IHAxis 2" : "RawAxis5=Axis 5", rows);
        }

        /// <summary>Empties a row as the grid does: the row stays without a
        /// source, and the device's own entry follows it.</summary>
        private static void Empty(string target)
        {
            SettingsManager.SlotMappingSets[Pad].Rows.Single(r => r.Target == target).Sources = new List<MappingSource>();
            var ps = SettingsManager.UserSettings.Items[0].GetPadSetting();
            ps.SetRawMapping(target, null);
            ps.FlushRawMappings();
        }
    }
}
