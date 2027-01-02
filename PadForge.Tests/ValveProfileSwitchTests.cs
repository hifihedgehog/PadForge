using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common.BlissBox;
using PadForge.Engine.Data;
using PadForge.Engine.RemoteLink;
using PadForge.Models2D;
using PadForge.Services;
using PadForge.ViewModels;
using HIDMaestro;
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
        private readonly bool[] _created = SettingsManager.SlotCreated, _enabled = SettingsManager.SlotEnabled;
        private readonly List<ProfileData> _profiles = SettingsManager.Profiles;
        private readonly string _active = SettingsManager.ActiveProfileId;
        private readonly ProfileData _pendingDefault = SettingsManager.PendingDefaultSnapshot;
        private readonly List<int> _xbox = SettingsManager.XboxSlotOrder, _extended = SettingsManager.ExtendedSlotOrder;
        private readonly Action _afterRefresh = SettingsService.AfterMappingSetsRefreshed;
        private static readonly FieldInfo Ports = typeof(BlissBoxRuntime).GetField("_ports", BindingFlags.NonPublic | BindingFlags.Static);
        private readonly object _ports = Ports.GetValue(null);
        private readonly bool _readsPorts = BlissBoxApi.Enabled;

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
            SettingsManager.Profiles = _profiles;
            SettingsManager.ActiveProfileId = _active;
            SettingsManager.PendingDefaultSnapshot = _pendingDefault;
            (SettingsManager.XboxSlotOrder, SettingsManager.ExtendedSlotOrder) = (_xbox, _extended);
            SettingsService.AfterMappingSetsRefreshed = _afterRefresh;
            (SettingsManager.SlotCreated, SettingsManager.SlotEnabled) = (_created, _enabled);
            SettingsManager.SlotCreated[Pad] = _savedCreated;
            SettingsManager.StampNintendoWire(Pad, null);
            BlissBoxApi.Enabled = _readsPorts;
            if (!ReferenceEquals(Ports.GetValue(null), _ports)) LeavePort(_ports);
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

        /// <summary>The 2015 pad has no Quick Access button and none of the
        /// four rear buttons. The 2026 pad has them, so nothing was ever bound
        /// there and only the automap can fill them. The right stick's click is
        /// the 2015 pad's right click, which is empty here and stays so. The
        /// D-pad moves by its role, from the hat to the four buttons at
        /// 18-21.</summary>
        [Fact]
        public void SwitchingToAProfileWithMoreControlsAutoMapsTheNewOnes()
        {
            var vm = ExtendedSlot();
            var ps = Arrange(SC2015, withDevice: true,
                ("RawPov0Up", "POV 0 Up"), ("RawPov0Down", "POV 0 Down"),
                ("RawPov0Left", "POV 0 Left"), ("RawPov0Right", "POV 0 Right"));
            var before = Raw(Default(SC2015)).Keys.Select(t => t == RowOf("RightThumbButton", SC2015)
                ? RowOf("RightThumbButton", SC2026) : NintendoPreviewMap.TranslateRawTarget(t, SC2015, SC2026)).ToHashSet();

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
            // No service is here to give the slot's set its motion rows.
            SettingsService.AfterMappingSetsRefreshed = null;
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
            if (touch) Empty(nameof(PadSetting.TouchpadX1));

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
        private static string RawRows(int slot = Pad)
            => Lines(SettingsManager.SlotMappingSets[slot].Rows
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

        /// <summary>A gamepad is on the slot before its preset is picked, as
        /// the page leads to it. Two numbered presets differ in how many
        /// sticks and triggers they have, so the automap puts the same input
        /// on other rows, and picking one after the other maps the pad as a
        /// new slot on that preset would.</summary>
        [Fact]
        public void TheAutomapsRowsAreMadeAgainBetweenTwoNumberedPresets()
        {
            var pad = NumberedSlotWithAGamepad(null, out var service);
            string custom = RawRows();
            foreach (string preset in new[] { "logitech-f310", "logitech-g29", "logitech-f710", Numbered })
            {
                pad.ProfileId = preset;
                Assert.Equal(Automap(preset, pad.ExtendedConfig), RawRows());
                Save(pad, service);
                Assert.Equal(Automap(preset, pad.ExtendedConfig), RawRows());
            }
            Assert.Equal(custom, RawRows());
        }

        /// <summary>One row the user changed keeps every row of the pad where
        /// it is, between two numbered presets as well.</summary>
        [Fact]
        public void RowsTheUserChangedStayBetweenTwoNumberedPresets()
        {
            var pad = NumberedSlotWithAGamepad(null, out var service);
            SettingsManager.SlotMappingSets[Pad].Rows.Single(r => r.Target == "RawBtn5").Sources[0].Descriptor = "Button 9";
            Save(pad, service);
            string mine = RawRows();
            foreach (string preset in new[] { "logitech-f310", Numbered })
            {
                pad.ProfileId = preset;
                Assert.Equal(mine, RawRows());
            }
        }

        /// <summary>A gamepad's right trigger is the accelerator of a wheel or
        /// a pedal set and its left one the brake, whichever row each pedal
        /// has. A clutch gets no input. The T-Rudder has a brake under each
        /// foot, and each trigger has the one on its side. A controller saved
        /// through 7.0.0 has other rows on some wheels, and a gamepad put on it
        /// is mapped the same way.</summary>
        [Fact]
        public void AGamepadsRightTriggerIsTheAcceleratorAndItsLeftOneTheBrake()
        {
            NumberedSlotWithAGamepad(null, out _);
            var wrong = new List<string>();
            int accelerators = 0;
            foreach (var profile in HMaestroProfileCatalog.ExtendedProfiles)
                foreach (var rows in new[] { HMaestroProfileCatalog.RowsOf(profile), HMaestroProfileCatalog.SavedRowsOf(profile) })
                {
                    var layout = new ExtendedSlotConfig { TriggerCount = 0, ThumbstickCount = rows.Sticks.Length };
                    layout.TriggerCount = rows.Triggers.Length;
                    layout.ComputeAxisLayout(out _, out _, out int[] triggers);
                    var made = Raw(SettingsManager.CreateDefaultPadSetting(SettingsManager.FindDeviceByInstanceGuid(Dev),
                        VirtualControllerType.Extended, profile.Id, layout));
                    foreach (var pedal in profile.AsWheel()?.Pedals ?? profile.AsPedals()?.Pedals ?? [])
                    {
                        int row = Array.IndexOf(rows.Triggers, pedal.Axis);
                        if (row < 0) continue;
                        string expected = pedal.Role switch
                        {
                            HMAxisRole.Accelerator or HMAxisRole.Throttle => "Axis 5",
                            HMAxisRole.Brake when profile.Id == "thrustmaster-t-rudder-pedals" && rows.Triggers.Length == 2 && pedal.Axis == HMAxis.X => "Axis 5",
                            HMAxisRole.Brake => "Axis 2",
                            _ => null,
                        };
                        string got = made.GetValueOrDefault("RawAxis" + triggers[row]);
                        if (got != expected) wrong.Add($"{profile.Id}, {pedal.Role} on {pedal.Axis}: {got ?? "nothing"}");
                        if (pedal.Role == HMAxisRole.Accelerator) accelerators++;
                    }
                }
            Assert.Equal(Array.Empty<string>(), wrong);
            Assert.True(accelerators > 40, accelerators.ToString());
        }

        /// <summary>The slot on a wheel's preset as 7.0.0 saved it: the sticks
        /// and triggers of the preset's page then, and the rows of an automap
        /// that gave the pedals the triggers in the order of the page.</summary>
        private static PadViewModel WheelMappedThrough700(string wheel, int sticks, int triggers, string pedals, out SettingsService service)
        {
            var pad = NumberedSlotWithAGamepad(null, out service);
            pad.ProfileId = wheel;
            var layout = pad.ExtendedConfig;
            layout.TriggerCount = 0;
            (layout.ThumbstickCount, layout.TriggerCount) = (sticks, triggers);
            layout.ComputeAxisLayout(out _, out _, out int[] at);
            var ps = SettingsManager.CreateDefaultPadSetting(SettingsManager.FindDeviceByInstanceGuid(Dev), VirtualControllerType.Extended, wheel, layout);
            foreach (int trigger in at) ps.SetRawMapping("RawAxis" + trigger, null);
            foreach (string row in pedals.Split(", ")) ps.SetRawMapping(row.Split('=')[0], row.Split('=')[1]);
            ps.FlushRawMappings();
            ps.UpdateChecksum();
            SettingsManager.UserSettings.Items[0].SetPadSetting(ps);
            SettingsManager.SlotMappingSets[Pad].Rows.Clear();
            SettingsService.RefreshMappingSetsFromLegacy();
            Assert.Contains(pedals, RawRows());
            return pad;
        }

        /// <summary>A gamepad that 7.0.0 mapped on a wheel keeps its rows, and
        /// they count as the automap's: another preset maps it again. The
        /// accelerator and the brake were the G29's two trigger rows and the
        /// G920's, and the T150's were the clutch and the accelerator.</summary>
        [Theory]
        [InlineData("logitech-g29", 1, 2, "RawAxis2=Axis 2, RawAxis3=Axis 5")]
        [InlineData("logitech-g920", 2, 2, "RawAxis2=Axis 2, RawAxis3=Axis 3, RawAxis4=Axis 4, RawAxis5=Axis 5")]
        [InlineData("thrustmaster-t150", 0, 2, "RawAxis0=Axis 2, RawAxis1=Axis 5")]
        public void AGamepadMappedOnAWheelThrough700IsMappedAgain(string wheel, int sticks, int triggers, string pedals)
        {
            foreach (string next in new[] { Numbered, "logitech-f310", "thrustmaster-t300rs", SInput })
            {
                var pad = WheelMappedThrough700(wheel, sticks, triggers, pedals, out _);
                pad.ProfileId = next;
                Assert.Equal(Automap(next, next == SInput ? null : pad.ExtendedConfig), RawRows());
            }
        }

        /// <summary>The input a row had in 7.0.0 is the one that stays off when
        /// the user cleared the row. The accelerator's was the left
        /// trigger, and the right one goes on to the next preset.</summary>
        [Fact]
        public void APedalClearedOnAWheelThrough700TakesItsOwnTriggerAlong()
        {
            var pad = WheelMappedThrough700("logitech-g29", 1, 2, "RawAxis2=Axis 2, RawAxis3=Axis 5", out _);
            Empty("RawAxis2");
            pad.ProfileId = Numbered;
            string all = Automap(Numbered, pad.ExtendedConfig);
            Assert.Contains("=Axis 5", all);
            Assert.Equal(Without("Axis 2", all), RawRows());
        }

        /// <summary>A preset on which the automap has no row for a gamepad
        /// leaves the rows it has: the presets without any control, and an RC
        /// adapter for a gamepad without sticks. None of the rows shows there,
        /// and back on Custom the gamepad does what it did, with a row the
        /// user tuned and a row he cleared too.</summary>
        [Theory]
        [InlineData("untouched")]
        [InlineData("tuned")]
        [InlineData("cleared")]
        [InlineData("without sticks")]
        public void APresetWithoutARowForTheGamepadKeepsItsRowsForTheWayBack(string gamepad)
        {
            var presets = HMaestroProfileCatalog.ExtendedProfiles.Where(p =>
            {
                var layout = new ExtendedSlotConfig();
                PadViewModel.SeedExtendedConfigFromProfile(layout, p);
                return layout.ThumbstickCount + layout.TriggerCount + layout.PovCount + layout.ButtonCount == 0;
            }).Select(p => p.Id).ToList();
            Assert.Contains("gamecube-adapter-hid", presets);
            var pad = NumberedSlotWithAGamepad(null, out var service);
            var rows = SettingsManager.SlotMappingSets[Pad].Rows;
            if (gamepad == "tuned") rows.Single(r => r.Target == "RawAxis1").Sources[0].Invert = true;
            if (gamepad == "cleared") Empty("RawBtn5");
            if (gamepad == "without sticks")
            {
                presets.Add("phoenixrc-pxrc");
                var device = SettingsManager.FindDeviceByInstanceGuid(Dev);
                device.DeviceObjects = device.DeviceObjects.Where(o => o.ObjectType != DeviceObjectTypeFlags.AbsoluteAxis).ToArray();
                for (int i = 0; i < 6; i++) Empty("RawAxis" + i);
            }
            Save(pad, service);
            string Mine() => string.Join(", ", SettingsManager.SlotMappingSets[Pad].Rows
                .Where(r => r.Target.StartsWith("Raw", StringComparison.Ordinal) && r.Sources.Count > 0)
                .Select(r => r.Target + "=" + string.Join("+", r.Sources.Select(s => (s.Invert ? "inverted " : "") + s.Descriptor)))
                .OrderBy(r => r, StringComparer.Ordinal));
            string mine = Mine();
            Assert.Contains(gamepad switch { "tuned" => "RawAxis1=inverted Axis 1,", "cleared" => "RawBtn4=Button 4, RawBtn6=Button 6,", _ => "RawBtn4=Button 4, RawBtn5=Button 5," }, mine);

            var lost = new List<string>();
            foreach (string preset in presets)
            {
                pad.ProfileId = preset;
                Assert.DoesNotContain(pad.Mappings, m => m.TargetSettingName.StartsWith("RawBtn", StringComparison.Ordinal));
                Save(pad, service);
                pad.ProfileId = Numbered;
                if (Mine() != mine) lost.Add($"{preset}: {Mine()}");
                Save(pad, service);
            }
            Assert.Equal(Array.Empty<string>(), lost);
        }

        /// <summary>From such a preset the way on maps the gamepad as the way
        /// from Custom does, whichever preset came before it, and a row the
        /// user cleared stays empty. A gamepad put on the slot there has no
        /// row, and the pick of a preset with named controls maps it.</summary>
        [Theory]
        [InlineData(Numbered)]
        [InlineData("logitech-g29")]
        [InlineData(SInput)]
        public void APresetWithoutARowForTheGamepadIsPassedOver(string before)
        {
            var wrong = new List<string>();
            foreach (string after in new[] { Numbered, "logitech-g29", SInput, Deck })
                foreach (bool cleared in new[] { false, true })
                {
                    var pad = NumberedSlotWithAGamepad(null, out var service);
                    if (cleared) Empty("RawBtn10");
                    foreach (string preset in new[] { before, "gamecube-adapter-hid" })
                    {
                        Save(pad, service);
                        pad.ProfileId = preset;
                    }
                    Guid second = WithASecondGamepad(pad, service);

                    pad.ProfileId = after;

                    bool named = NintendoPreviewMap.IsLettered(after);
                    string all = Automap(after, named ? null : pad.ExtendedConfig);
                    string want = cleared ? string.Join(", ", all.Split(", ").Where(r => !r.EndsWith("=Button 10", StringComparison.Ordinal))) : all;
                    Assert.Equal(cleared, want != all);
                    if (RowsOf(Dev) != want) wrong.Add($"{after}{(cleared ? ", Guide cleared" : "")}: {RowsOf(Dev)}\n   in place of {want}");
                    if (named && RowsOf(second) != all) wrong.Add($"{after}, put on the slot there: {RowsOf(second)}\n   in place of {all}");
                }
            Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        }

        /// <summary>A row the user cleared on Custom stays empty when a
        /// numbered preset comes next that has rows for the gamepad and no
        /// control for that one: on the way back, and on a third preset
        /// between them, with the control or without it.</summary>
        [Theory]
        [InlineData(null)]
        [InlineData("logitech-g29")]
        [InlineData("logitech-momo-racing")]
        [InlineData(SInput)]
        public void AClearedRowStaysEmptyPastAPresetWithoutItsControl(string third)
        {
            var wrong = new List<string>();
            foreach (var (target, input) in new[] { ("RawBtn10", "Button 10"), ("RawBtn12", "Button 12"), ("RawPov0Up", "POV 0 Up"), ("RawAxis2", "Axis 2") })
            {
                var pad = NumberedSlotWithAGamepad(null, out var service);
                Empty(target);
                Save(pad, service);
                string mine = RawRows();
                Assert.Equal(Without(input, Automap(Numbered, pad.ExtendedConfig)), mine);
                foreach (string preset in PresetsWithout(input))
                {
                    pad.ProfileId = preset;
                    Assert.Equal(Automap(preset, pad.ExtendedConfig), RawRows());
                    Save(pad, service);
                    if (third != null)
                    {
                        pad.ProfileId = third;
                        string want = Without(input, Automap(third, NintendoPreviewMap.IsLettered(third) ? null : pad.ExtendedConfig));
                        if (RawRows() != want) wrong.Add($"{input} past {preset}, on {third}: {RawRows()}\n   in place of {want}");
                        Save(pad, service);
                    }
                    pad.ProfileId = Numbered;
                    if (RawRows() != mine)
                    {
                        wrong.Add($"{input} past {preset}, back on Custom: {RawRows()}\n   in place of {mine}");
                        Empty(target);
                    }
                    Save(pad, service);
                }
            }
            Assert.True(wrong.Count == 0, wrong.Count + "\n" + string.Join("\n", wrong));
        }

        /// <summary>The way back can be days later. PadForge is closed on the
        /// preset between and started again, and the row is still empty. A
        /// gamepad with nothing cleared leaves no word of it in the settings
        /// file.</summary>
        [Theory]
        [InlineData("RawBtn10", "Button 10")]
        [InlineData(null, null)]
        public void AClearedRowStaysEmptyOverARestartOnThePresetBetween(string target, string input)
        {
            var pad = NumberedSlotWithAGamepad(null, out var service);
            if (target != null) Empty(target);
            Save(pad, service);
            string mine = RawRows();
            pad.ProfileId = "ibuffalo-snes";
            Save(pad, service);
            string between = RawRows();

            pad = Restart(ref service, out string file);

            Assert.Equal(("ibuffalo-snes", between), (pad.ProfileId, RawRows()));
            pad.ProfileId = Numbered;
            Assert.Equal(mine, RawRows());
            Assert.Equal(target != null, file.Contains($"<UnmappedInputs>{input}</UnmappedInputs>", StringComparison.Ordinal));
            Assert.Equal(target != null, file.Contains("UnmappedInputs", StringComparison.Ordinal));
        }

        /// <summary>PadForge is closed and started again: the settings file is
        /// written, and a new service reads it.</summary>
        private static PadViewModel Restart(ref SettingsService service, out string file)
        {
            string path = Path.Combine(Path.GetTempPath(), "PadForgePresetSwitch_" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                Assert.True(service.SaveToFile(path));
                file = File.ReadAllText(path);
                SettingsManager.UserSettings = new SettingsCollection();
                SettingsManager.UserDevices = new DeviceCollection();
                SettingsManager.Profiles = new List<ProfileData>();
                SettingsManager.ActiveProfileId = null;
                SettingsManager.PendingDefaultSnapshot = null;
                SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
                SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
                SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
                SettingsManager.StampNintendoWire(Pad, null);
                var main = new MainViewModel();
                service = new SettingsService(main);
                service.LoadFromFile(path);
                return main.Pads[Pad];
            }
            finally { File.Delete(path); }
        }

        /// <summary>A profile holds what was cleared with its rows. A game's
        /// profile saved with every row there has the Guide button, and back
        /// from it the row cleared before is still empty, after a restart
        /// under the game's profile as well.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AClearedRowStaysEmptyOverAnotherProfileAndBack(bool restart)
        {
            var pad = SlotAmongOthers(out var service, out var profiles);
            var game = profiles.SnapshotCurrentProfile();
            (game.Id, game.Name) = ("game", "Game");
            SettingsManager.Profiles.Add(game);
            string mine = ClearGuideAndPickAPresetWithoutIt(pad, service);

            Assert.Equal("ok Game", profiles.ExternalActivate("game"));
            Assert.Null(SettingsManager.UserSettings.Items.Single().UnmappedInputs);
            if (restart)
            {
                pad = Restart(ref service, out _);
                profiles = Profiles(service);
            }
            pad.ProfileId = "ibuffalo-snes";
            Save(pad, service);
            pad.ProfileId = Numbered;
            Assert.Contains("RawBtn10=Button 10", RawRows());

            Assert.Equal("ok default", profiles.ExternalDeactivate());
            Assert.Equal("ibuffalo-snes", pad.ProfileId);
            pad.ProfileId = Numbered;
            Assert.Equal(mine, RawRows());
        }

        /// <summary>A save under a named profile writes its cleared rows with
        /// it, and the load reads them there.</summary>
        [Fact]
        public void TheFileHoldsTheClearedRowsOfTheProfileInForce()
        {
            var pad = SlotAmongOthers(out var service, out var profiles);
            var own = profiles.SnapshotCurrentProfile();
            (own.Id, own.Name) = ("own", "Own");
            SettingsManager.Profiles.Add(own);
            Assert.Equal("ok Own", profiles.ExternalActivate("own"));
            ClearGuideAndPickAPresetWithoutIt(pad, service);

            Restart(ref service, out _);

            Assert.Equal("Button 10", Assert.Single(SettingsManager.Profiles.Single(p => p.Id == "own").Entries).UnmappedInputs);
        }

        /// <summary>The deletion of a controller moves the ones after it up,
        /// and what was cleared goes with its own.</summary>
        [Fact]
        public void AClearedRowStaysEmptyWhenAControllerBeforeItIsDeleted()
        {
            var pad = SlotAmongOthers(out var service, out var profiles);
            string mine = ClearGuideAndPickAPresetWithoutIt(pad, service);

            SettingsManager.SlotCreated[0] = false;
            Assert.True(profiles.CompactSlotsForGaps());

            var setting = SettingsManager.UserSettings.Items.Single();
            Assert.Equal((Pad - 1, "Button 10"), (setting.MapTo, setting.UnmappedInputs));
            ViewModelOf(service).Pads[Pad - 1].ProfileId = Numbered;
            Assert.Equal(mine, RawRows(Pad - 1));
        }

        /// <summary>The user clears Guide on Custom and picks a preset without
        /// it. The answer is Custom's rows after the clear.</summary>
        private static string ClearGuideAndPickAPresetWithoutIt(PadViewModel pad, SettingsService service)
        {
            Empty("RawBtn10");
            Save(pad, service);
            string mine = RawRows();
            Assert.DoesNotContain("Button 10", mine);
            pad.ProfileId = "ibuffalo-snes";
            Save(pad, service);
            return mine;
        }

        /// <summary>The slot of <see cref="NumberedSlotWithAGamepad"/> with a
        /// controller on each slot before it, so that a loaded profile leaves
        /// it its number, and the service that switches profiles.</summary>
        private static PadViewModel SlotAmongOthers(out SettingsService service, out InputService profiles)
        {
            (SettingsManager.SlotCreated, SettingsManager.SlotEnabled) = (new bool[InputManager.MaxPads], new bool[InputManager.MaxPads]);
            for (int i = 0; i <= Pad; i++) SettingsManager.SlotCreated[i] = SettingsManager.SlotEnabled[i] = true;
            SettingsManager.Profiles = new List<ProfileData>();
            (SettingsManager.ActiveProfileId, SettingsManager.PendingDefaultSnapshot) = (null, null);
            (SettingsManager.XboxSlotOrder, SettingsManager.ExtendedSlotOrder) = (Enumerable.Range(0, Pad).ToList(), new List<int> { Pad });
            var pad = NumberedSlotWithAGamepad(null, out service);
            profiles = Profiles(service);
            return pad;
        }

        private static InputService Profiles(SettingsService service) => new(ViewModelOf(service)) { SettingsService = service };

        private static MainViewModel ViewModelOf(SettingsService service)
            => (MainViewModel)typeof(SettingsService).GetField("_mainVm",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(service);

        /// <summary>Past such a preset the next one has the rows it gets
        /// straight from Custom: with a gamepad whose one extra button, Share,
        /// is cleared, with a trigger and a paddle cleared, with a row of the
        /// user's own beside the cleared Guide button, and with rows an older
        /// version's change of type made for eleven buttons, which a preset
        /// with named controls completes. The Steam Controller of 2015 has no
        /// place for the paddle either. A restart on the preset between
        /// changes none of it.</summary>
        [Theory]
        [InlineData("Share", null, false)]
        [InlineData("trigger and paddle", null, false)]
        [InlineData("trigger and paddle", SC2015, false)]
        [InlineData("own row and Guide", null, false)]
        [InlineData("eleven buttons", null, false)]
        [InlineData("Share", null, true)]
        [InlineData("trigger and paddle", null, true)]
        [InlineData("trigger and paddle", SC2015, true)]
        [InlineData("own row and Guide", null, true)]
        [InlineData("eleven buttons", null, true)]
        public void APresetWithoutAControlIsPassedOver(string start, string named, bool restart)
        {
            string From(string between, string to)
            {
                var pad = NumberedSlotWithAGamepad(start == "eleven buttons" ? new ExtendedSlotConfig() : null, out var service);
                if (start == "Share")
                {
                    var device = SettingsManager.FindDeviceByInstanceGuid(Dev);
                    device.DeviceObjects = device.DeviceObjects
                        .Where(o => o.ObjectType != DeviceObjectTypeFlags.PushButton || o.InputIndex < 12).ToArray();
                    for (int i = 11; i < pad.ExtendedConfig.ButtonCount; i++) Empty("RawBtn" + i);
                }
                if (start == "trigger and paddle") { Empty("RawAxis2"); Empty("RawBtn14"); }
                if (start == "own row and Guide")
                {
                    Empty("RawBtn10");
                    SettingsManager.SlotMappingSets[Pad].Rows.Single(r => r.Target == "RawBtn5").Sources[0].Descriptor = "Button 9";
                }
                Save(pad, service);
                if (between != null) pad.ProfileId = between;
                Save(pad, service);
                if (between != null && restart) pad = Restart(ref service, out _);
                pad.ProfileId = to;
                return RawRows();
            }

            var wrong = new List<string>();
            // Between two presets with named controls the rows move by role,
            // so past one of those only a numbered preset is asked.
            foreach (string to in new[] { Numbered, "logitech-g29", SInput, Deck }.Where(p => named == null || !NintendoPreviewMap.IsLettered(p)))
                foreach (string between in named != null ? new[] { named } : new[] { "ibuffalo-snes", "logitech-momo-racing", "phoenixrc-pxrc" })
                {
                    string want = From(null, to), got = From(between, to);
                    if (got != want) wrong.Add($"{to} past {between}: {got}\n   in place of {want}");
                }
            Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        }

        /// <summary>A cleared row counts until a row reads its input or the
        /// gamepad gets its rows anew. Back on Custom the gamepad is mapped
        /// whole.</summary>
        [Theory]
        [InlineData("bound by hand")]
        [InlineData("Map All")]
        [InlineData("a paste")]
        [InlineData("mapped again")]
        [InlineData("put back on the slot")]
        public void AClearedRowCountsUntilTheGamepadGetsItsRowsAnew(string how)
        {
            var pad = NumberedSlotWithAGamepad(null, out var service);
            Empty("RawBtn10");
            Save(pad, service);
            pad.ProfileId = "ibuffalo-snes";
            Save(pad, service);
            switch (how)
            {
                case "bound by hand":
                    pad.ProfileId = "logitech-g29";
                    Save(pad, service);
                    var guide = pad.Mappings.Single(m => m.TargetSettingName == "RawBtn10");
                    guide.PrimarySourceDeviceGuid = Dev.ToString();
                    guide.LoadDescriptor("Button 10");
                    service.PushUiExtraSourcesIntoSlotMappingSets();
                    pad.ProfileId = "ibuffalo-snes";
                    break;
                case "Map All":
                    bool saves = false;
                    pad.ConfigItemDirtyCallback = () => saves = true;
                    pad.IsMapAllActive = true;
                    pad.MapAllCurrentIndex = pad.Mappings.Count;
                    typeof(PadViewModel).GetMethod("AdvanceMapAll",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(pad, null);
                    Assert.Equal((false, true), (pad.IsMapAllActive, saves));
                    break;
                case "a paste":
                    // The paste finds the slot's device by its product.
                    SettingsManager.FindDeviceByInstanceGuid(Dev).ProductGuid = SettingsManager.UserSettings.Items[0].ProductGuid = Dev;
                    InputService.ApplySlotMappingSetFromRows(Pad, SettingsManager.SlotMappingSets[Pad].Rows.ToList());
                    break;
                case "mapped again":
                    SettingsService.MapSlotAgain(Pad, VirtualControllerType.Extended, pad.ProfileId, pad.ExtendedConfig);
                    break;
                case "put back on the slot":
                    var setting = SettingsManager.UserSettings.Items[0];
                    setting.MapTo = -1;
                    Assert.Same(setting, SettingsManager.AssignDeviceToSlot(Dev, Pad));
                    break;
            }
            Save(pad, service);

            pad.ProfileId = Numbered;

            Assert.Equal(Automap(Numbered, pad.ExtendedConfig), RawRows());
        }

        /// <summary>Clear All on the preset between is the user's word on that
        /// preset's rows, and what was cleared before it no longer counts: a
        /// preset with named controls maps the Guide button, which the preset
        /// between has no row for, and none of the inputs cleared with it. One
        /// row cleared there joins the one cleared on Custom.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ClearAllOnThePresetBetweenForgetsTheRowClearedBefore(bool all)
        {
            var pad = NumberedSlotWithAGamepad(null, out var service);
            Empty("RawBtn10");
            Save(pad, service);
            pad.ProfileId = "ibuffalo-snes";
            Save(pad, service);
            if (all) pad.ClearMappingsCommand.Execute(null);
            else pad.ClearMappingRows(pad.Mappings.Where(m => m.TargetSettingName == "RawBtn3").ToList());
            service.FlushPendingDeviceEdits();

            pad.ProfileId = SInput;

            string rows = RawRows();
            Assert.DoesNotContain("=Button 3", rows);
            Assert.Equal(all, rows.Contains("RawBtn16=Button 10", StringComparison.Ordinal));
            Assert.Equal(!all, rows.Contains("=Button 0", StringComparison.Ordinal));
            Assert.Contains("=Button 9", rows);
        }

        /// <summary>The numbered presets that map the arranged gamepad and have
        /// no control for one of its inputs.</summary>
        private static List<string> PresetsWithout(string input)
        {
            var presets = HMaestroProfileCatalog.ExtendedProfiles.Where(p => !NintendoPreviewMap.IsLettered(p.Id))
                .Where(p =>
                {
                    var layout = new ExtendedSlotConfig();
                    PadViewModel.SeedExtendedConfigFromProfile(layout, p);
                    string rows = Automap(p.Id, layout);
                    return rows.Length > 0 && Without(input, rows) == rows;
                }).Select(p => p.Id).ToList();
            Assert.NotEmpty(presets);
            return presets;
        }

        /// <summary>The rows less the ones that read an input.</summary>
        private static string Without(string input, string rows)
            => string.Join(", ", rows.Split(", ").Where(r => !r.EndsWith("=" + input, StringComparison.Ordinal)));

        /// <summary>A preset with the same rows as the one before it writes
        /// none of them.</summary>
        [Fact]
        public void APresetOfTheSameShapeWritesNoRow()
        {
            var pad = NumberedSlotWithAGamepad(null, out _);
            var probe = new PadViewModel(Pad + 1) { OutputType = VirtualControllerType.Extended };
            var gamepads = HMaestroProfileCatalog.ExtendedProfiles
                .Where(p => p.Id != Numbered && !NintendoPreviewMap.IsLettered(p.Id) && HMaestroProfileCatalog.RowsOf(p).Fit(2, 2)).ToList();
            var (first, second) = (
                from a in gamepads
                from b in gamepads
                where a.Id != b.Id && (a.ButtonCount, a.HasHat) == (b.ButtonCount, b.HasHat)
                select (a.Id, b.Id)).First();
            pad.ProfileId = first;
            var before = SettingsManager.SlotMappingSets[Pad].Rows.SelectMany(r => r.Sources).ToList();
            Assert.NotEmpty(before);

            pad.ProfileId = second;

            var after = SettingsManager.SlotMappingSets[Pad].Rows.SelectMany(r => r.Sources).ToList();
            Assert.Equal(before.Count, after.Count);
            for (int i = 0; i < before.Count; i++) Assert.Same(before[i], after[i]);
        }

        /// <summary>A second gamepad beside the first, both as the automap
        /// left them.</summary>
        private static Guid WithASecondGamepad(PadViewModel pad, SettingsService service, bool touchpads = true)
        {
            var first = SettingsManager.FindDeviceByInstanceGuid(Dev);
            var id = new Guid("aaaaaaaa-bbbb-cccc-dddd-eeeeffff0022");
            SettingsManager.UserDevices.Items.Add(new UserDevice
            {
                InstanceGuid = id, ProductName = "Second pad", CapType = first.CapType, IsOnline = true, DeviceObjects = first.DeviceObjects,
                HasTouchpad = first.HasTouchpad && touchpads, CapTouchpadCount = touchpads ? first.CapTouchpadCount : 0,
                HasGyro = first.HasGyro && touchpads, HasAccel = first.HasAccel && touchpads,
            });
            var setting = new UserSetting { InstanceGuid = id, MapTo = Pad };
            setting.SetPadSetting(SettingsManager.CreateDefaultPadSetting(SettingsManager.FindDeviceByInstanceGuid(id),
                pad.OutputType, pad.ProfileId, pad.ExtendedConfig));
            SettingsManager.UserSettings.Items.Add(setting);
            SettingsService.RefreshMappingSetsFromLegacy();
            Save(pad, service);
            return id;
        }

        private static string RowsOf(Guid device)
            => Lines(SettingsManager.SlotMappingSets[Pad].Rows
                .Where(r => r.Target.StartsWith("Raw", StringComparison.Ordinal))
                .SelectMany(r => r.Sources.Where(s => s.DeviceGuid == device.ToString())
                    .Select(s => KeyValuePair.Create(r.Target, s.Descriptor))));

        /// <summary>Two gamepads on one slot, and a row on which the user
        /// asks for both of them. The row is his, so both pads keep their
        /// rows and the row keeps its way to combine them. Without such a row
        /// both are mapped again.</summary>
        [Theory]
        [InlineData("AND")]
        [InlineData("XOR")]
        [InlineData("Average")]
        [InlineData("Custom")]
        [InlineData(null)]
        public void ARowWithAWayToCombineOfTheUsersStays(string mode)
        {
            var pad = NumberedSlotWithAGamepad(null, out var service);
            Guid second = WithASecondGamepad(pad, service);
            var numbered = new ExtendedSlotConfig { ButtonCount = pad.ExtendedConfig.ButtonCount };
            MappingRow Row(string target) => SettingsManager.SlotMappingSets[Pad].Rows.Single(r => r.Target == target);
            string target = mode == "Average" ? "RawAxis0" : "RawBtn0";
            if (mode != null) Row(target).CombineMode = mode;
            Save(pad, service);
            Assert.Equal(2, Row(target).Sources.Count);
            Assert.Equal(RowsOf(Dev), RowsOf(second));

            pad.ProfileId = SInput;

            void Holds(string preset, ExtendedSlotConfig layout)
            {
                foreach (var device in new[] { Dev, second })
                    if (mode == null) Assert.Equal(Automap(preset, layout), RowsOf(device));
                    // The fill adds a row where the new preset has a control
                    // the old one lacks. It takes none away.
                    else Assert.Empty(Automap(Numbered, numbered).Split(", ").Except(RowsOf(device).Split(", ")));
                if (mode != null) Assert.Equal((mode, 2), (Row(target).CombineMode, Row(target).Sources.Count));
            }
            Holds(SInput, null);

            Save(pad, service);
            pad.ProfileId = Numbered;
            Holds(Numbered, numbered);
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

        /// <summary>A preset between can lack the control whose row the user
        /// cleared, and the row is still empty when a preset has it again.
        /// Every other row is as on the same way with nothing cleared, on each
        /// preset. The motion rows are the slot's own on every preset. The
        /// longer ways lead over a preset that maps the input to another
        /// control, and over the Custom preset's numbers from there.</summary>
        [Theory]
        [InlineData(VirtualControllerType.Extended, Deck, "ButtonQuickAccess", SC2015)]
        [InlineData(VirtualControllerType.Extended, Deck, "ButtonQuickAccess", SInput)]
        [InlineData(VirtualControllerType.Extended, Deck, "Paddle1", SC2015)]
        [InlineData(VirtualControllerType.Extended, Deck, "Paddle4", SC2015)]
        [InlineData(VirtualControllerType.Extended, Deck, "Paddle1", SC2015 + " " + Numbered)]
        [InlineData(VirtualControllerType.Extended, SInput, "ButtonShare", Deck)]
        [InlineData(VirtualControllerType.Extended, SInput, "ButtonShare", SC2015 + " " + SC2026)]
        [InlineData(VirtualControllerType.Extended, SC2015, "LeftGrip", SC2026)]
        [InlineData(VirtualControllerType.Extended, SC2026, "LeftGripTouch", Deck)]
        [InlineData(VirtualControllerType.Extended, SC2026, "TouchpadX1", Deck)]
        [InlineData(VirtualControllerType.Extended, SC2026, "TouchpadContact2", Numbered)]
        [InlineData(VirtualControllerType.Extended, SC2026, "MotionGyro", Numbered)]
        [InlineData(VirtualControllerType.Nintendo, "switch2-pro-controller", "ButtonC", "switch-pro")]
        [InlineData(VirtualControllerType.Nintendo, "switch2-pro-controller", "RightPaddle", "switch-pro-usb")]
        [InlineData(VirtualControllerType.PlayStation, "dualsense-edge", "RightPaddle", "dualsense")]
        [InlineData(VirtualControllerType.PlayStation, "dualsense-edge", "LeftFunction", "dualshock-4-v2 dualshock-3")]
        [InlineData(VirtualControllerType.PlayStation, "dualsense", "ButtonMute", "dualshock-4-v2")]
        [InlineData(VirtualControllerType.PlayStation, "dualsense", "TouchpadClick", "dualshock-3")]
        [InlineData(VirtualControllerType.PlayStation, "dualshock-3", "PressureButtonA", "dualshock-4-v2")]
        public void AClearedRowStaysEmptyPastAPresetWithoutThatControl(VirtualControllerType type, string preset, string control, string between)
        {
            string[] way = [preset, .. between.Split(' '), preset];
            var all = Along(type, control, false, way);
            var mine = Along(type, control, true, way);

            Assert.Equal(way.Select((on, i) => WithoutRow(RowOf(control, on), all[i])), mine);
            Assert.NotEqual(all[^1], mine[^1]);
        }

        /// <summary>The 2015 Steam Controller clicks its right stick with its
        /// right pad, so the row of the stick's click is the pad's there. With
        /// the click cleared on the Deck that row is empty, and the Deck has
        /// the rows it had, without one for the right pad's click.</summary>
        [Fact]
        public void ARightStickClickClearedOnTheDeckClicksNoPadPastThe2015Controller()
        {
            string[] way = [Deck, SC2015, Deck];
            var all = Along(VirtualControllerType.Extended, "RightThumbButton", false, way);
            var mine = Along(VirtualControllerType.Extended, "RightThumbButton", true, way);

            Assert.Equal(("RawBtn9", "RawBtn13"), (RowOf("RightThumbButton", Deck), RowOf("RightThumbButton", SC2015)));
            Assert.Contains("RawBtn13=Button 9", all[1]);
            string left = WithoutRow("RawBtn9", all[0]);
            Assert.NotEqual(all[0], left);
            Assert.Equal(new[] { left, WithoutRow("RawBtn13", all[1]), left }, mine);
        }

        /// <summary>The 2015 Steam Controller has one right click where the
        /// other wires have the right stick's click and the right pad's. Past
        /// it each has what it had: the automap's inputs of a gamepad without
        /// touchpads and of one with two, an input of the user's on the stick's
        /// click, alone and beside the gamepad's own, and nothing on a click the
        /// user cleared. The stick's click came back on the pad's place and the
        /// automap filled the stick's anew, so one press was both.</summary>
        [Theory]
        [InlineData(Deck, false, "", "Button 9")]
        [InlineData(SC2026, false, "", "Button 9")]
        [InlineData(SInput, false, "", "Button 9")]
        [InlineData("steam-deck-composite", true, "", "Button 9")]
        [InlineData(SC2026, true, "", "Button 9")]
        [InlineData(Deck, false, "own input", "Button 20")]
        [InlineData(Deck, true, "own input", "Button 20")]
        [InlineData(Deck, false, "second input", "Button 20 Button 9")]
        [InlineData(Deck, true, "second input", "Button 20 Button 9")]
        [InlineData(Deck, true, "stick cleared", "Button 17")]
        [InlineData(Deck, true, "pad cleared", "Button 9")]
        [InlineData(Deck, true, "both cleared", "")]
        public void BothRightClicksComeBackPastThe2015Controller(string preset, bool touchpads, string change, string between)
        {
            var pad = SlotOn(VirtualControllerType.Extended, preset, touchpads ? "TouchpadX1" : "RightThumbButton", out var service);
            string stick = RowOf("RightThumbButton", preset), click = RowOf("RightTouchpadClick", preset);
            if (change == "own input") FillRow(pad, service, stick, "Button 20");
            if (change == "second input") AddInput(pad, service, stick, "Button 20");
            if (change is "stick cleared" or "both cleared") ClearRow(pad, service, stick);
            if (change is "pad cleared" or "both cleared") ClearRow(pad, service, click);
            string before = Shown(pad);

            Pick(pad, service, SC2015);
            Assert.Equal(between, string.Join(" ", Shown(pad).Split(", ").Where(r => r.StartsWith("RawBtn13=", StringComparison.Ordinal))
                .Select(r => r.Substring(9).Replace("Button ", "Button_"))).Replace('_', ' '));
            Pick(pad, service, preset);

            Assert.Equal(before, Shown(pad));
        }

        /// <summary>PadForge is closed on the 2015 preset and started again.
        /// The settings file names the control the right click was.</summary>
        [Fact]
        public void BothRightClicksComeBackOverARestartOnThe2015Preset()
        {
            var pad = SlotOn(VirtualControllerType.Extended, Deck, "TouchpadX1", out var service);
            FillRow(pad, service, RowOf("RightThumbButton", Deck), "Button 20");
            string before = Shown(pad);
            Pick(pad, service, SC2015);

            pad = Restart(ref service, out string file);

            Assert.Contains("CameFrom=\"RightThumbButton=Button 20\"", file, StringComparison.Ordinal);
            Pick(pad, service, Deck);
            Assert.Equal(before, Shown(pad));
            Assert.All(SettingsManager.SlotMappingSets[Pad].Rows, r => Assert.Null(r.CameFrom));
        }

        /// <summary>The right clicks of the shift layers, one switched off on
        /// its layer among them, and an opposite pair with the stick's click
        /// come back as well.</summary>
        [Fact]
        public void TheRightClicksOfTheLayersAndOfAPairComeBackPastThe2015Controller()
        {
            var pad = SlotOn(VirtualControllerType.Extended, Deck, "RightThumbButton", out var service);
            var set = SettingsManager.SlotMappingSets[Pad];
            foreach (var (layer, target, input) in new[]
                { ("Shift1", "RawBtn9", "Button 20"), ("Shift2", "RawBtn9", null), ("Shift3", "RawBtn17", "Button 21"), ("Shift4", "RawBtn17", null) })
                set.Rows.Add(OnLayer(layer, target, input));
            set.SocdPairs = "8:9";
            string before = Layers();

            Pick(pad, service, SC2015);
            Assert.Equal(("Shift1 RawBtn13=Button 20, Shift2 RawBtn13=off, Shift3 RawBtn13=Button 21, Shift4 RawBtn13=off", "8:13"),
                (Layers(), SettingsManager.SlotMappingSets[Pad].SocdPairs));
            Pick(pad, service, Deck);

            Assert.Equal((before, "8:9"), (Layers(), SettingsManager.SlotMappingSets[Pad].SocdPairs));
        }

        private static MappingRow OnLayer(string layer, string target, string input) => new()
        {
            Target = target, LayerMask = layer, NoInherit = input == null,
            Sources = input == null ? new() : new() { new MappingSource { DeviceGuid = Dev.ToString(), Descriptor = input } },
        };

        private static string Layers()
            => string.Join(", ", SettingsManager.SlotMappingSets[Pad].Rows.Where(r => r.LayerMask != "Base")
                .Select(r => $"{r.LayerMask} {r.Target}={(r.Sources.Count == 0 ? "off" : string.Join("+", r.Sources.Select(s => s.Descriptor)))}")
                .OrderBy(r => r, StringComparer.Ordinal));

        /// <summary>A slot made on the 2015 preset has the next preset's rows
        /// as a slot made there. Its right click is the stick's on a gamepad
        /// without touchpads and the pad's on one with two, and cleared it
        /// leaves that one empty.</summary>
        [Theory]
        [InlineData(false, Deck)]
        [InlineData(true, Deck)]
        [InlineData(false, SInput)]
        [InlineData(true, SC2026)]
        public void ARightClickMadeOnThe2015PresetIsTheOneTheAutomapPutThere(bool touchpads, string next)
        {
            string gamepad = touchpads ? "TouchpadX1" : "RightThumbButton";
            string made = Along(VirtualControllerType.Extended, gamepad, false, next)[0];
            Assert.Equal(made, Along(VirtualControllerType.Extended, gamepad, false, SC2015, next)[1]);

            var pad = SlotOn(VirtualControllerType.Extended, SC2015, gamepad, out var service);
            ClearRow(pad, service, "RawBtn13");
            Pick(pad, service, next);

            string empty = RowOf(touchpads ? "RightTouchpadClick" : "RightThumbButton", next);
            Assert.Contains(empty + "=", made);
            Assert.Equal(WithoutRow(empty, made), Shown(pad));
        }

        /// <summary>A gamepad with two touchpads and one without on a slot of
        /// the 2015 preset: the right click has the pad's click of the one and
        /// the stick's of the other, and on the Deck each has the rows of a
        /// gamepad alone there. An input the user puts beside them on the 2015
        /// preset clicks the pad, whose name the row has.</summary>
        [Fact]
        public void TheRightClickOfTwoUnlikeGamepadsParts()
        {
            string two = Along(VirtualControllerType.Extended, "TouchpadX1", false, Deck)[0];
            string none = Along(VirtualControllerType.Extended, "RightThumbButton", false, Deck)[0];
            var pad = SlotOn(VirtualControllerType.Extended, SC2015, "TouchpadX1", out var service);
            Guid second = WithASecondGamepad(pad, service, touchpads: false);
            AddInput(pad, service, "RawBtn13", "Button 20");
            Assert.Equal(3, SettingsManager.SlotMappingSets[Pad].Rows.Single(r => r.Target == "RawBtn13").Sources.Count);

            Pick(pad, service, Deck);

            Assert.Equal((Lines(two.Split(", ").Append("RawBtn17=Button 20").Select(r => KeyValuePair.Create(r.Split('=')[0], r.Split('=')[1]))), none),
                (Shown(pad, Dev), Shown(pad, second)));
        }

        /// <summary>A right click row that names no control goes by its inputs.
        /// One that combines them in the user's own way stays whole and goes
        /// with the first.</summary>
        [Theory]
        [InlineData("", "RawBtn9=Button 9", "Button 9")]
        [InlineData("", "RawBtn9=Gamepad RightStick", "Gamepad RightStick")]
        [InlineData("", "RawBtn17=Button 20", "Button 20")]
        [InlineData("", "RawBtn17=Button 20, RawBtn9=Button 9", "Button 9", "Button 20")]
        [InlineData("OR", "RawBtn17=Button 20, RawBtn9=Button 9", "Button 20", "Button 9")]
        [InlineData("AND", "RawBtn9=Button 20, RawBtn9=Button 9", "Button 9", "Button 20")]
        [InlineData("AND", "RawBtn17=Button 20, RawBtn17=Button 9", "Button 20", "Button 9")]
        public void ARightClickThatNamesNoControlGoesByItsInputs(string mode, string landed, params string[] inputs)
        {
            var row = new MappingRow { Target = "RawBtn13", CombineMode = mode, Sources = inputs.Select(i => new MappingSource { Descriptor = i }).ToList() };

            var rows = SettingsManager.MoveRawRows(new[] { row }, new NintendoPreviewMap.WireMove(SC2015, Deck));

            Assert.Equal(landed, Lines(rows.SelectMany(r => r.Sources.Select(s => KeyValuePair.Create(r.Target, s.Descriptor)))));
            Assert.All(rows, r => Assert.Equal(mode, r.CombineMode));
        }

        /// <summary>A layer of the 2015 preset that switches the right click
        /// off switches both off on the Deck.</summary>
        [Fact]
        public void ARightClickSwitchedOffOnALayerIsBothOnAWireWithBoth()
        {
            var rows = SettingsManager.MoveRawRows(new[] { OnLayer("Shift1", "RawBtn13", null) }, new NintendoPreviewMap.WireMove(SC2015, Deck));

            Assert.Equal(new[] { ("RawBtn17", "Shift1", true, 0), ("RawBtn9", "Shift1", true, 0) },
                rows.Select(r => (r.Target, r.LayerMask, r.NoInherit, r.Sources.Count)).OrderBy(r => r.Target, StringComparer.Ordinal));
        }

        private const string Both = "RawBtn13=Button 17, RawBtn13=Button 9";

        private static string RightClick(string rows)
            => string.Join(", ", rows.Split(", ").Where(r => r.StartsWith("RawBtn13=", StringComparison.Ordinal)));

        /// <summary>A Steam Deck on the 2015 preset has the clicks of its right
        /// stick and its right trackpad on the one place. On the next preset it
        /// has the rows that the gamepad with two touchpads has there, which the
        /// automap makes the same way, and back on the 2015 preset both
        /// clicks.</summary>
        [Theory]
        [InlineData(Deck)]
        [InlineData(SC2026)]
        [InlineData(SInput)]
        [InlineData(Numbered)]
        [InlineData("logitech-g29")]
        public void BothRightClicksOfASteamDeckAreTheAutomaps(string next)
        {
            var all = Along(VirtualControllerType.Extended, "Steam Deck", false, SC2015, next);

            Assert.Equal(Both, RightClick(all[0]));
            Assert.Equal(Along(VirtualControllerType.Extended, "TouchpadX1", false, SC2015, next)[1], all[1]);
            Assert.Contains("=Button 9", all[1]);
        }

        /// <summary>PadForge through 7.1.1 gave a Steam Deck the trackpad's
        /// click alone on the 2015 preset. Those rows are the automap's too, and
        /// a numbered preset maps the Deck again.</summary>
        [Fact]
        public void ARightClickFromBeforeBothIsStillTheAutomaps()
        {
            string made = Along(VirtualControllerType.Extended, "TouchpadX1", false, SC2015, Numbered)[1];
            var pad = SlotOn(VirtualControllerType.Extended, SC2015, "Steam Deck", out var service);
            SettingsManager.SlotMappingSets[Pad].Rows.Single(r => r.Target == "RawBtn13").Sources.RemoveAll(s => s.Descriptor != "Button 17");
            Show(pad, service);
            Assert.Equal("RawBtn13=Button 17", RightClick(Shown(pad)));

            Pick(pad, service, Numbered);

            Assert.Equal(made, Shown(pad));
        }

        /// <summary>The user empties the one place of both clicks. The next
        /// preset has neither.</summary>
        [Theory]
        [InlineData(Deck)]
        [InlineData(SInput)]
        [InlineData(Numbered)]
        public void BothRightClicksOfASteamDeckStayCleared(string next)
        {
            string made = Along(VirtualControllerType.Extended, "Steam Deck", false, SC2015, next)[1];
            var pad = SlotOn(VirtualControllerType.Extended, SC2015, "Steam Deck", out var service);
            ClearRow(pad, service, "RawBtn13");
            Pick(pad, service, next);

            var left = made.Split(", ").Where(r => !r.EndsWith("=Button 9", StringComparison.Ordinal) && !r.EndsWith("=Button 17", StringComparison.Ordinal));
            Assert.Equal(string.Join(", ", left), Shown(pad));
            Assert.NotEqual(made, Shown(pad));
        }

        /// <summary>A trackpad's click that the user took off a numbered preset
        /// does not come back beside the right stick's.</summary>
        [Fact]
        public void ATrackpadClickClearedOnANumberedPresetStaysCleared()
        {
            var pad = SlotOn(VirtualControllerType.Extended, "logitech-g29", "Steam Deck", out var service);
            Assert.Contains("RawBtn17=Button 17", Shown(pad));
            ClearRow(pad, service, "RawBtn17");
            Pick(pad, service, SC2015);

            Assert.Equal("RawBtn13=Button 9", RightClick(Shown(pad)));
        }

        /// <summary>A numbered preset has a row for each of the two right
        /// clicks of a Steam Deck, the 2015 preset one place for both. The
        /// click the user left has that place without the one he cleared, and
        /// each time he is back on the numbered preset its rows are as he left
        /// them. On a gamepad without a right trackpad of its own the place
        /// belongs to the one click that the automap puts there.</summary>
        [Theory]
        [InlineData("logitech-g29", "Steam Deck", Both)]
        [InlineData("logitech-g29", "Steam Deck", "RawBtn13=Button 17", "RawBtn9")]
        [InlineData("logitech-g29", "Steam Deck", "RawBtn13=Button 9", "RawBtn17")]
        [InlineData("logitech-g29", "Steam Deck", "", "RawBtn9", "RawBtn17")]
        [InlineData(Numbered, "Steam Deck", Both)]
        [InlineData(Numbered, "Steam Deck", "RawBtn13=Button 17", "RawBtn9")]
        [InlineData("logitech-g29", "RightThumbButton", "RawBtn13=Button 9")]
        [InlineData("logitech-g29", "RightThumbButton", "", "RawBtn9")]
        [InlineData("logitech-g29", "TouchpadX1", "RawBtn13=Button 17", "RawBtn9")]
        [InlineData("logitech-g29", "TouchpadX1", "", "RawBtn17")]
        public void ARightClickClearedOnANumberedPresetLeavesTheOtherThePlace(string numbered, string gamepad, string place, params string[] cleared)
        {
            var pad = SlotOn(VirtualControllerType.Extended, numbered, gamepad, out var service);
            foreach (string target in cleared) ClearRow(pad, service, target);
            string left = Shown(pad);

            for (int time = 0; time < 2; time++)
            {
                Pick(pad, service, SC2015);
                Assert.Equal(place, RightClick(Shown(pad)));
                Pick(pad, service, numbered);
                Assert.Equal(left, Shown(pad));
            }
        }

        /// <summary>The same for a click cleared on the Deck's preset, whose
        /// rows name their controls, with a numbered preset between it and the
        /// 2015 one.</summary>
        [Theory]
        [InlineData("Steam Deck", Both)]
        [InlineData("Steam Deck", "RawBtn13=Button 17", "RawBtn9")]
        [InlineData("Steam Deck", "RawBtn13=Button 9", "RawBtn17")]
        [InlineData("Steam Deck", "", "RawBtn9", "RawBtn17")]
        [InlineData("TouchpadX1", "RawBtn13=Button 17", "RawBtn9")]
        [InlineData("RightThumbButton", "", "RawBtn9")]
        public void ARightClickClearedOnTheDeckPresetLeavesTheOtherThePlace(string gamepad, string place, params string[] cleared)
        {
            foreach (string between in new[] { "logitech-g29", Numbered })
            {
                var pad = SlotOn(VirtualControllerType.Extended, Deck, gamepad, out var service);
                foreach (string target in cleared) ClearRow(pad, service, target);
                string left = Shown(pad);

                Pick(pad, service, between);
                string there = Shown(pad);
                Pick(pad, service, SC2015);
                Assert.Equal((between, place), (between, RightClick(Shown(pad))));
                Pick(pad, service, between);
                Assert.Equal((between, there), (between, Shown(pad)));
                Pick(pad, service, SC2015);
                Pick(pad, service, Deck);
                Assert.Equal((between, left), (between, Shown(pad)));
            }
        }

        /// <summary>A row the user bound keeps a numbered preset's rows at
        /// their numbers on the 2015 preset. Where that leaves the one place of
        /// both right clicks empty, the fill gives it the clicks he did not
        /// clear, and the way back clears none of them.</summary>
        [Theory]
        [InlineData(Both)]
        [InlineData("RawBtn13=Button 17", "Button 9")]
        [InlineData("RawBtn13=Button 9", "Button 17")]
        [InlineData("", "Button 9", "Button 17")]
        public void TheFillGivesThePlaceOfBothRightClicksTheOneTheUserLeft(string place, params string[] cleared)
        {
            var pad = SlotOn(VirtualControllerType.Extended, "logitech-g29", "Steam Deck", out var service);
            FillRow(pad, service, "RawBtn0", "Button 20");
            foreach (string input in cleared.Append("Button 13")) ClearRow(pad, service, input.Replace("Button ", "RawBtn"));

            Pick(pad, service, SC2015);
            Assert.Equal(place, RightClick(Shown(pad)));
            Pick(pad, service, "logitech-g29");

            string rows = Shown(pad);
            Assert.Contains("RawBtn0=Button 20", rows);
            Assert.Equal(cleared, new[] { "Button 9", "Button 17" }.Where(input => !rows.Contains("=" + input, StringComparison.Ordinal)));
        }

        /// <summary>The Custom preset has the same rows with the 2015 preset
        /// between and without it. On a gamepad with two touchpads the right
        /// click holds the stick's click where the automap puts the pad's, and
        /// that counted as a row the user had changed: the rows kept the 2015
        /// preset's numbers.</summary>
        [Theory]
        [InlineData("RightThumbButton")]
        [InlineData("TouchpadX1")]
        public void ThePresetBetweenLeavesTheCustomPresetsRowsAsTheyAre(string gamepad)
            => Assert.Equal(Along(VirtualControllerType.Extended, gamepad, false, Deck, Numbered)[1],
                Along(VirtualControllerType.Extended, gamepad, false, Deck, SC2015, Numbered)[2]);

        /// <summary>Past a preset without the control, the next one lacks the
        /// rows it lacks straight from the first. A numbered preset maps the
        /// cleared input nowhere in both cases.</summary>
        [Theory]
        [InlineData(VirtualControllerType.Extended, Deck, "ButtonQuickAccess", SC2015, SC2026)]
        [InlineData(VirtualControllerType.Extended, Deck, "ButtonQuickAccess", SC2015, "logitech-g29")]
        [InlineData(VirtualControllerType.Extended, Deck, "Paddle4", SC2015, SInput)]
        [InlineData(VirtualControllerType.Extended, Deck, "Paddle4", SC2015, Numbered)]
        [InlineData(VirtualControllerType.Extended, SC2026, "TouchpadX1", Numbered, SInput)]
        [InlineData(VirtualControllerType.Extended, SC2026, "TouchpadY2", Deck, "steam-deck-composite")]
        [InlineData(VirtualControllerType.PlayStation, "dualsense-edge", "LeftPaddle", "dualsense", "dualsense-edge-bt")]
        [InlineData(VirtualControllerType.PlayStation, "dualshock-3-full", "PressureDPadUp", "dualshock-4-v2", "dualshock-3")]
        public void PastAPresetWithoutTheControlTheRowsAreAsStraightFromTheFirst(
            VirtualControllerType type, string first, string control, string between, string next)
        {
            List<string> Lacks(params string[] way)
            {
                var all = Along(type, control, false, way)[^1].Split(", ");
                var mine = Along(type, control, true, way)[^1].Split(", ");
                Assert.Empty(mine.Except(all));
                return all.Except(mine).ToList();
            }
            var straight = Lacks(first, next);
            Assert.NotEmpty(straight);
            Assert.Equal(straight, Lacks(first, between, next));
        }

        /// <summary>PadForge is closed on the preset between and started
        /// again. The settings file names the control the user cleared.</summary>
        [Theory]
        [InlineData(VirtualControllerType.Extended, Deck, "ButtonQuickAccess", SC2015, "ButtonQuickAccess=Button 11")]
        [InlineData(VirtualControllerType.Extended, SC2026, "TouchpadX1", Deck, "TouchpadX1=Touchpad 0 Finger 0 X")]
        [InlineData(VirtualControllerType.PlayStation, "dualsense-edge", "RightPaddle", "dualsense", "RightPaddle=Button 12")]
        public void AClearedControlStaysEmptyOverARestartOnThePresetBetween(
            VirtualControllerType type, string preset, string control, string between, string kept)
        {
            string all = Along(type, control, false, preset, between, preset)[^1], target = RowOf(control, preset);
            Assert.Contains(target + "=", all);
            var pad = SlotOn(type, preset, control, out var service);
            ClearRow(pad, service, target);
            Pick(pad, service, between);

            pad = Restart(ref service, out string file);

            Assert.Contains($"<UnmappedInputs>{kept}</UnmappedInputs>", file, StringComparison.Ordinal);
            Assert.Equal((type, between), (pad.OutputType, pad.ProfileId));
            Pick(pad, service, preset);
            Assert.Equal(WithoutRow(target, all), Shown(pad));
        }

        /// <summary>A row the user fills again is no cleared one. It comes
        /// back past a preset without the control, as every other row
        /// does.</summary>
        [Theory]
        [InlineData(VirtualControllerType.Extended, Deck, "ButtonQuickAccess", SC2015)]
        [InlineData(VirtualControllerType.Extended, SC2026, "TouchpadX1", Deck)]
        [InlineData(VirtualControllerType.PlayStation, "dualsense-edge", "RightPaddle", "dualsense")]
        public void ARowTheUserFilledAgainIsNoClearedOne(VirtualControllerType type, string preset, string control, string between)
        {
            var all = Along(type, control, false, preset, between, preset, between, preset);
            var pad = SlotOn(type, preset, control, out var service);
            string target = RowOf(control, preset);
            string input = SettingsManager.SlotMappingSets[Pad].Rows.Single(r => r.Target == target).Sources.Single().Descriptor;
            ClearRow(pad, service, target);
            Pick(pad, service, between);
            Pick(pad, service, preset);
            Assert.NotEqual(all[2], Shown(pad));
            FillRow(pad, service, target, input);
            Assert.Equal(all[2], Shown(pad));

            Pick(pad, service, between);
            Assert.Null(SettingsManager.UserSettings.Items.Single().UnmappedInputs);
            Pick(pad, service, preset);

            Assert.Equal(all[4], Shown(pad));
        }

        /// <summary>On a numbered preset the user gives the input of a cleared
        /// control a row. That is his word on the control as well, and the
        /// preset that has it maps it.</summary>
        [Fact]
        public void AnInputTheUserBindsOnANumberedPresetFillsItsControlAgain()
        {
            var pad = SlotOn(VirtualControllerType.Extended, Deck, "ButtonQuickAccess", out var service);
            string all = Shown(pad);
            ClearRow(pad, service, RowOf("ButtonQuickAccess", Deck));
            Pick(pad, service, Numbered);
            Assert.DoesNotContain("=Button 11,", Shown(pad));
            FillRow(pad, service, "RawBtn11", "Button 11");

            Pick(pad, service, Deck);

            Assert.Equal(all, Shown(pad));
        }

        /// <summary>Two gamepads on one slot with nothing cleared. The second
        /// one's part of each row is in the slot's set alone, and no preset
        /// takes that for a cleared row: each has the rows of a gamepad alone
        /// on the slot, on every preset, and neither one's setting names
        /// anything.</summary>
        [Theory]
        [InlineData(VirtualControllerType.Extended, "TouchpadX1",
            SC2026 + " " + Deck + " " + SInput + " " + Numbered + " steam-deck-composite " + SC2026)]
        [InlineData(VirtualControllerType.Extended, "Paddle1", Deck + " " + SC2015 + " " + SInput + " " + SC2026 + " " + Deck)]
        [InlineData(VirtualControllerType.Nintendo, "ButtonC", "switch2-pro-controller switch-pro switch2-pro-controller")]
        [InlineData(VirtualControllerType.PlayStation, "TouchpadX1",
            "dualsense-edge dualsense dualshock-4-v2 dualshock-3 dualsense-edge")]
        public void TwoGamepadsWithNothingClearedKeepEveryRow(VirtualControllerType type, string control, string presets)
        {
            string[] way = presets.Split(' ');
            var alone = Along(type, control, false, way);
            var pad = SlotOn(type, way[0], control, out var service);
            Guid second = WithASecondGamepad(pad, service);
            Show(pad, service);
            for (int i = 0; i < way.Length; i++)
            {
                Pick(pad, service, way[i]);
                Assert.Equal((alone[i], alone[i]), (Shown(pad, Dev), Shown(pad, second)));
                Assert.All(SettingsManager.UserSettings.Items, us => Assert.Null(us.UnmappedInputs));
            }
        }

        /// <summary>A pad leaves its Bliss-Box port, and other presets are
        /// picked with nothing in the port. Each one shows the rows it shows
        /// with the pad in the port the whole time, and the pad's return adds
        /// none. With nothing in the port the automap names no row to hold the
        /// slot's against: a row the user cleared filled again with the pad's
        /// return, and past a numbered preset the rows kept the numbers of the
        /// one before, which are other controls.</summary>
        [Theory]
        [InlineData(VirtualControllerType.Extended, "ButtonGuide", Deck + " " + SC2026 + " " + Deck)]
        [InlineData(VirtualControllerType.Extended, "ButtonGuide", Deck + " " + SC2015 + " " + SInput)]
        [InlineData(VirtualControllerType.Extended, "RightThumbButton", Deck + " " + SC2015 + " " + Deck)]
        [InlineData(VirtualControllerType.Extended, "RightThumbButton", SC2015 + " " + Deck + " " + Numbered)]
        [InlineData(VirtualControllerType.Extended, "ButtonGuide", Deck + " " + Numbered + " " + SInput)]
        [InlineData(VirtualControllerType.Extended, "RawBtn10", Numbered + " " + Deck + " " + Numbered)]
        [InlineData(VirtualControllerType.Extended, "RawBtn10", Numbered + " ibuffalo-snes " + Numbered)]
        [InlineData(VirtualControllerType.Extended, "", Deck + " " + Numbered + " " + SC2015 + " " + Deck)]
        [InlineData(VirtualControllerType.Nintendo, "ButtonGuide", "switch-pro switch2-pro-controller switch-pro")]
        [InlineData(VirtualControllerType.Nintendo, "", "switch-pro switch2-pro-controller switch-pro")]
        [InlineData(VirtualControllerType.PlayStation, "PressureButtonA", "dualshock-3-full dualsense dualshock-3-full")]
        [InlineData(VirtualControllerType.PlayStation, "", "dualshock-3-full dualsense dualshock-3-full")]
        [InlineData(VirtualControllerType.PlayStation, "", "dualsense dualshock-3-full")]
        public void WithNothingInItsPortAPadsRowsGoAsWithThePadInIt(VirtualControllerType type, string control, string presets)
        {
            string[] way = presets.Split(' ');
            var there = Port(type, control, "stays", way);
            if (control.Length > 0)
            {
                // The user cleared a row the pad has, and no preset gives it back.
                string all = Port(type, "", "stays", way)[0];
                Assert.Equal(WithoutRow(RowOf(control, way[0]), all), there[0]);
                Assert.NotEqual(all, there[0]);
            }
            Assert.DoesNotContain("", there);

            Assert.Equal(there, Port(type, control, "is away", way));
            Assert.Equal(there, Port(type, control, "comes and goes", way));
        }

        /// <summary>The rows a page shows on each preset of a way, and once more
        /// with the DualShock 2 in the port at its end. The pad was plugged into
        /// the port of a new slot, and the user cleared a control's row, none
        /// for "".</summary>
        private static List<string> Port(VirtualControllerType type, string control, string thePad, params string[] way)
        {
            var pad = SlotOn(type, way[0], "Port", out var service);
            PlugIn(pad, service);
            if (control.Length > 0) ClearRow(pad, service, RowOf(control, way[0]));
            var shown = way.Select(preset =>
            {
                if (thePad != "stays") TakeOut();
                Pick(pad, service, preset);
                string rows = Shown(pad);
                if (thePad == "comes and goes") PlugIn(pad, service);
                Assert.Equal(rows, Shown(pad));
                return rows;
            }).ToList();
            if (thePad == "is away") PlugIn(pad, service);
            shown.Add(Shown(pad));
            Assert.Equal((BlissBoxOwedMapping.None, null, "121 4 8"), Owed());
            return shown;
        }

        private static (BlissBoxOwedMapping, string[], string) Owed()
        {
            var us = SettingsManager.UserSettings.Items.Single();
            return (us.BlissBoxOwed, us.BlissBoxKeptTargets, us.BlissBoxMappedFor);
        }

        /// <summary>PadForge is closed with nothing in the port and started
        /// again. The settings file names the controller the rows were made
        /// for, and the port's inputs are not listed yet.</summary>
        [Theory]
        [InlineData(VirtualControllerType.Extended, "ButtonGuide", Deck, SC2026)]
        [InlineData(VirtualControllerType.Extended, "ButtonGuide", Deck, Numbered)]
        [InlineData(VirtualControllerType.PlayStation, "PressureButtonA", "dualshock-3-full", "dualsense")]
        public void AnEmptyPortsRowsGoAsWithThePadInItAfterARestart(VirtualControllerType type, string control, string first, string next)
        {
            var there = Port(type, control, "stays", first, next, first);
            var pad = SlotOn(type, first, "Port", out var service);
            PlugIn(pad, service);
            ClearRow(pad, service, RowOf(control, first));
            TakeOut();

            pad = Restart(ref service, out string file);
            Assert.Contains("<BlissBoxMappedFor>121 4 8</BlissBoxMappedFor>", file, StringComparison.Ordinal);
            Pick(pad, service, next);
            Assert.Equal(there[1], Shown(pad));

            pad = Restart(ref service, out _);
            Pick(pad, service, first);
            Assert.Equal(there[2], Shown(pad));
            PlugIn(pad, service);
            Assert.Equal(there[3], Shown(pad));
        }

        /// <summary>A Super Nintendo pad left the port, another preset was
        /// picked, and a DualShock 2 comes. It gets the inputs the first pad
        /// lacks, as in 7.0.0, and what the user cleared of the first one stays
        /// empty.</summary>
        [Theory]
        [InlineData(VirtualControllerType.Extended, Deck, SC2026)]
        [InlineData(VirtualControllerType.Extended, Deck, Numbered)]
        [InlineData(VirtualControllerType.Extended, Numbered, Deck)]
        [InlineData(VirtualControllerType.Nintendo, "switch-pro", "switch2-pro-controller")]
        public void APadWithMoreControlsGetsTheRestOfItsRowsAfterTheChange(VirtualControllerType type, string from, string to)
        {
            Dictionary<string, string> On(string preset, byte controller)
            {
                var slot = SlotOn(type, preset, "Port", out var its);
                PlugIn(slot, its, controller);
                return Shown(slot).Split(", ").Select(r => r.Split('=')).ToDictionary(r => r[0], r => r[1]);
            }
            string target = from == Numbered ? "RawBtn0" : RowOf("ButtonA", from), cleared = On(from, SuperNintendo)[target];
            var first = On(to, SuperNintendo);
            var rest = On(to, DualShock2).Where(r => !first.ContainsKey(r.Key)).ToList();
            var left = first.Where(r => r.Value != cleared).ToList();
            Assert.NotEmpty(rest);
            Assert.Equal(first.Count - 1, left.Count);

            var pad = SlotOn(type, from, "Port", out var service);
            PlugIn(pad, service, SuperNintendo);
            ClearRow(pad, service, target);
            TakeOut();
            Pick(pad, service, to);
            Assert.Equal(Lines(left), Shown(pad));
            PlugIn(pad, service);

            Assert.Equal(Lines(left.Concat(rest)), Shown(pad));
            Assert.Equal((BlissBoxOwedMapping.None, null, "121 4 8"), Owed());
        }

        /// <summary>Clear All with nothing in the port is the user's word on
        /// every row, as with the pad in it: the next preset has none, and the
        /// pad's return maps none. The rows of the first preset are read once
        /// more on the way back.</summary>
        [Theory]
        [InlineData(VirtualControllerType.Extended, Deck, SC2026)]
        [InlineData(VirtualControllerType.Extended, Deck, Numbered)]
        [InlineData(VirtualControllerType.Extended, Numbered, Deck)]
        [InlineData(VirtualControllerType.Nintendo, "switch-pro", "switch2-pro-controller")]
        public void ClearAllWithNothingInThePortStaysClear(VirtualControllerType type, string from, string to)
        {
            List<string> Ways(bool away)
            {
                var pad = SlotOn(type, from, "Port", out var service);
                PlugIn(pad, service);
                if (away) TakeOut();
                pad.ClearMappingsCommand.Execute(null);
                service.FlushPendingDeviceEdits();
                Assert.Equal("", Shown(pad));
                Pick(pad, service, to);
                var shown = new List<string> { Shown(pad) };
                if (away) PlugIn(pad, service);
                shown.Add(Shown(pad));
                return shown;
            }

            var there = Ways(away: false);
            Assert.Equal(there[0], there[1]);
            Assert.Equal(there, Ways(away: true));
            Assert.DoesNotContain("=Button 0", there[0]);
        }

        /// <summary>A Super Nintendo pad is in the port while the preset
        /// changes, and the slot's rows are a DualShock 2's. What the user
        /// cleared of a control only the DualShock 2 has stays empty once that
        /// one is back, past a preset without the control as well, and between
        /// a named and a numbered preset its rows go to their
        /// controls.</summary>
        [Theory]
        [InlineData("ButtonGuide", Deck + " " + SC2026 + " " + Deck)]
        [InlineData("RightThumbButton", Deck + " " + SC2015 + " " + Deck)]
        [InlineData("ButtonGuide", Deck + " " + Numbered + " " + Deck)]
        [InlineData("RawBtn10", Numbered + " " + Deck + " " + Numbered)]
        [InlineData("", Deck + " " + Numbered + " " + SC2026)]
        public void AnotherPadInThePortLeavesTheRowsOfTheFirstAsTheyWere(string control, string presets)
        {
            string[] way = presets.Split(' ');
            var there = Port(VirtualControllerType.Extended, control, "stays", way);
            var pad = SlotOn(VirtualControllerType.Extended, way[0], "Port", out var service);
            PlugIn(pad, service);
            if (control.Length > 0) ClearRow(pad, service, RowOf(control, way[0]));
            PlugIn(pad, service, SuperNintendo);
            Assert.Equal("121 4 8", Owed().Item3);

            Pick(pad, service, way[1]);
            Assert.Equal(there[1], Shown(pad));
            Assert.Equal("27 4 8", Owed().Item3);
            PlugIn(pad, service);
            Pick(pad, service, way[2]);

            Assert.Equal(there[2], Shown(pad));
        }

        /// <summary>The rows a page shows on each preset of a way that starts
        /// on a new slot. With <paramref name="clear"/> the user clears the
        /// control's row on the first one.</summary>
        private static List<string> Along(VirtualControllerType type, string control, bool clear, params string[] way)
        {
            var pad = SlotOn(type, way[0], control, out var service);
            if (clear) ClearRow(pad, service, RowOf(control, way[0]));
            return way.Select(preset =>
            {
                Pick(pad, service, preset);
                return Shown(pad);
            }).ToList();
        }

        /// <summary>A slot of a type on a preset with the arranged gamepad on
        /// it, mapped as an assignment there maps it, in a grid that shows
        /// it. The gamepad has what feeds the control.</summary>
        private static PadViewModel SlotOn(VirtualControllerType type, string preset, string control, out SettingsService service)
        {
            SettingsManager.StampNintendoWire(Pad, null);
            var main = new MainViewModel();
            service = new SettingsService(main);
            var pad = main.Pads[Pad];
            pad.OutputType = type;
            pad.ProfileId = preset;
            SettingsManager.SlotCreated[Pad] = true;
            Arrange(preset, withDevice: true, Array.Empty<(string, string)>());
            var ud = SettingsManager.FindDeviceByInstanceGuid(Dev);
            if (control.StartsWith("Touchpad", StringComparison.Ordinal) || control.StartsWith("Motion", StringComparison.Ordinal) || control == "Steam Deck")
                (ud.HasTouchpad, ud.CapTouchpadCount, ud.HasGyro, ud.HasAccel) = (true, 2, true, true);
            if (control == "Steam Deck") (ud.VendorId, ud.ProdId) = (0x28DE, 0x1205);
            if (control == "LeftGripTouch") ud.CapSenseChannelMask = 15;
            if (control.StartsWith("Pressure", StringComparison.Ordinal))
            {
                // A DualShock 3 PadForge read before: its ten pressures are
                // the axes 6 to 15.
                (ud.VendorId, ud.ProdId, ud.RawAxisCount, ud.SdlGuid) = (0x054C, 0x0268, 16, "ff00788c4c0500006802000000007601");
                ud.DeviceObjects = ud.DeviceObjects.Concat(Enumerable.Range(6, 10).Select(i => Obj(i, DeviceObjectTypeFlags.AbsoluteAxis))).ToArray();
            }
            if (control == "Port")
            {
                BlissBoxApi.Enabled = true;
                (ud.VendorId, ud.ProdId, ud.CapType, ud.DevicePath) = (0x16D0, 0x0D04, InputDeviceType.Joystick, PortPath);
                TakeOut();
            }
            SettingsManager.UserSettings.Items[0].SetPadSetting(
                SettingsManager.CreateDefaultPadSetting(ud, type, preset, pad.ExtendedConfig));
            if (control == "Port") BlissBoxRuntime.NoteOwedDefault(SettingsManager.UserSettings.Items[0], ud, fresh: true);
            SettingsService.RefreshMappingSetsFromLegacy();
            Show(pad, service);
            return pad;
        }

        private const string PortPath = "hid#vid_16d0&pid_0d04#padforge-test-preset-switch";
        private const byte DualShock2 = BlissBoxControllers.TypeDualShock2, SuperNintendo = 27;

        /// <summary>The inputs of a Bliss-Box port read raw, the twelve
        /// pressures of a DualShock 2 among them.</summary>
        private static DeviceObjectItem[] PortInputs(bool pressure)
            => Enumerable.Range(0, pressure ? 20 : 8).Select(i => Obj(i, DeviceObjectTypeFlags.AbsoluteAxis))
                .Concat(Enumerable.Range(0, 24).Select(i => Obj(i, DeviceObjectTypeFlags.PushButton)))
                .Append(Obj(0, DeviceObjectTypeFlags.PointOfViewController)).ToArray();

        /// <summary>A controller is plugged into the port. The runtime finds the
        /// port by its path and its session names the controller, and no worker
        /// runs. Then the port completes what it owes the slot, as
        /// InputService.CompleteOwedBlissBoxMappings does.</summary>
        private static void PlugIn(PadViewModel pad, SettingsService service, byte controller = DualShock2)
        {
            var ud = SettingsManager.FindDeviceByInstanceGuid(Dev);
            LeavePort(null);
            var port = new BlissBoxPort(PortPath, BlissBoxProtocol.PlayerOneProductId, Dev, 1);
            typeof(BlissBoxSession).GetField("_info", BindingFlags.NonPublic | BindingFlags.Instance)
                .SetValue(port.Session, new BlissBoxInfo(controller, 0, 4, 86, 1));
            Ports.SetValue(null, new[] { port });
            ud.DeviceObjects = PortInputs(pressure: controller == DualShock2);
            ud.Device = new RemotePeerDevice(new RemotePeerDeviceInfo
            {
                PeerFingerprintHex = "0123456789abcdef0123456789abcdef", PeerLocalDeviceId = "port", Name = "Port",
                NumAxes = 8, NumButtons = 24, InputDeviceType = InputDeviceType.Joystick,
                VendorId = ud.VendorId, ProductId = ud.ProdId,
            });
            var map = BlissBoxRuntime.GamepadMapFor(ud);
            Assert.Same(BlissBoxControllers.GamepadMap(controller, 4, 8), map);
            service.FlushPendingDeviceEdits();
            DeviceService.AutoMapIdentifiedPort(ud, map, _ => (pad.OutputType, pad.ProfileId, pad.ExtendedConfig), out _);
            DeviceService.NoteMappedFor(ud, map);
            SettingsService.RefreshMappingSetsFromLegacy();
            Show(pad, service);
        }

        /// <summary>The controller leaves the port, which lists its own inputs
        /// again.</summary>
        private static void TakeOut()
        {
            var ud = SettingsManager.FindDeviceByInstanceGuid(Dev);
            LeavePort(null);
            (ud.Device, ud.DeviceObjects) = (null, PortInputs(pressure: false));
            Assert.Null(BlissBoxRuntime.GamepadMapFor(ud));
            Assert.True(BlissBoxRuntime.DefaultOwed(ud));
        }

        /// <summary>Ends the test's port. The runtime has the ports given, none
        /// with null.</summary>
        private static void LeavePort(object ports)
        {
            foreach (var port in (BlissBoxPort[])Ports.GetValue(null))
                if (port.Path == PortPath) port.Dispose();
            Ports.SetValue(null, ports ?? Array.Empty<BlissBoxPort>());
        }

        /// <summary>The grid shows the slot's rows, and what it holds is
        /// written to the devices' settings.</summary>
        private static void Show(PadViewModel pad, SettingsService service)
        {
            InputService.RefreshMappingsToViewModel(pad);
            service.FlushPendingDeviceEdits();
        }

        private static void Pick(PadViewModel pad, SettingsService service, string preset)
        {
            pad.ProfileId = preset;
            Show(pad, service);
        }

        private static void ClearRow(PadViewModel pad, SettingsService service, string target)
        {
            pad.ClearMappingRows(new[] { pad.Mappings.Single(m => m.TargetSettingName == target) });
            service.FlushPendingDeviceEdits();
        }

        private static void FillRow(PadViewModel pad, SettingsService service, string target, string input)
        {
            var row = pad.Mappings.Single(m => m.TargetSettingName == target);
            row.PrimarySourceDeviceGuid = Dev.ToString();
            row.LoadDescriptor(input);
            service.FlushPendingDeviceEdits();
        }

        /// <summary>A second input of the first gamepad on a row.</summary>
        private static void AddInput(PadViewModel pad, SettingsService service, string target, string input)
        {
            SettingsManager.SlotMappingSets[Pad].Rows.Single(r => r.Target == target).Sources
                .Add(new MappingSource { DeviceGuid = Dev.ToString(), Descriptor = input });
            Show(pad, service);
        }

        /// <summary>The row of a control on a preset, by its name where the
        /// preset has no raw row for it.</summary>
        private static string RowOf(string control, string preset)
            => (NintendoPreviewMap.IsLettered(preset) ? NintendoPreviewMap.ToRaw(control, preset) : null) ?? control;

        private static string WithoutRow(string target, string rows)
            => string.Join(", ", rows.Split(", ").Where(r => !r.StartsWith(target + "=", StringComparison.Ordinal)));

        /// <summary>What the first gamepad, or the one given, feeds of the
        /// rows the page shows.</summary>
        private static string Shown(PadViewModel pad, Guid? device = null)
        {
            var shown = pad.Mappings.Select(m => m.TargetSettingName).ToHashSet();
            string guid = (device ?? Dev).ToString();
            return Lines(SettingsManager.SlotMappingSets[Pad].Rows.Where(r => shown.Contains(r.Target))
                .SelectMany(r => r.Sources.Where(s => string.Equals(s.DeviceGuid, guid, StringComparison.OrdinalIgnoreCase))
                    .Select(s => KeyValuePair.Create(r.Target, s.Descriptor))));
        }

        /// <summary>Empties a row as the grid does: the row stays without a
        /// source, and the device's own entry follows it.</summary>
        private static void Empty(string target)
        {
            SettingsManager.SlotMappingSets[Pad].Rows.Single(r => r.Target == target).Sources = new List<MappingSource>();
            var ps = SettingsManager.UserSettings.Items[0].GetPadSetting();
            SettingsService.SetPadSettingProperty(ps, target, null);
            ps.FlushRawMappings();
        }
    }
}
