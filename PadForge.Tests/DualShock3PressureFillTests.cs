using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Serialization;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// From HIDMaestro 2.4.1 the plain DualShock 3 (SIXAXIS) preset sends
    /// button pressure, and an assignment to it maps the ten pressure rows.
    /// A plain slot saved before that has the ten fields empty, because the
    /// preset had no rows to show. The first load of such a file fills them
    /// as an assignment fills them today, in the live slots and in every
    /// stored profile, so the slot shows the pressure its report carries and
    /// a move to the Full preset keeps it, as the move filled it before. A
    /// file saved after that keeps a row the user cleared cleared. Loaded
    /// through the real settings load, from files in the temp folder.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class DualShock3PressureFillTests : IDisposable
    {
        private const string Plain = "dualshock-3";
        private const string Full = "dualshock-3-full";
        private static readonly string[] Targets = MappingSetMigrator.PressureTargets.ToArray();
        private static readonly string[] Axes = Enumerable.Range(6, 10).Select(i => $"Axis {i}").ToArray();

        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly List<ProfileData> _profiles = SettingsManager.Profiles;
        private readonly string _active = SettingsManager.ActiveProfileId;
        private readonly ProfileData _pendingDefault = SettingsManager.PendingDefaultSnapshot;
        private readonly bool[] _created = SettingsManager.SlotCreated;
        private readonly bool[] _enabled = SettingsManager.SlotEnabled;
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        private readonly SavedSlotOrders _orders = new();
        private readonly List<string> _files = new();

        public void Dispose()
        {
            SettingsManager.UserSettings = _settings;
            SettingsManager.UserDevices = _devices;
            SettingsManager.Profiles = _profiles;
            SettingsManager.ActiveProfileId = _active;
            SettingsManager.PendingDefaultSnapshot = _pendingDefault;
            SettingsManager.SlotCreated = _created;
            SettingsManager.SlotEnabled = _enabled;
            SettingsManager.SlotMappingSets = _sets;
            _orders.Dispose();
            foreach (string file in _files)
                try { File.Delete(file); } catch { }
        }

        private static (MainViewModel Vm, SettingsService Settings) Arrange()
        {
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.Profiles = new List<ProfileData>();
            SettingsManager.ActiveProfileId = null;
            SettingsManager.PendingDefaultSnapshot = null;
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            var vm = new MainViewModel();
            var settings = new SettingsService(vm);
            _ = new InputService(vm) { SettingsService = settings };
            return (vm, settings);
        }

        /// <summary>A DualShock 3 as the file records it: SDL's sixteen
        /// axes, the last ten its pressures, and no open device.</summary>
        private static UserDevice CachedDs3()
        {
            var objects = new List<DeviceObjectItem>();
            for (int a = 0; a < 16; a++)
                objects.Add(new DeviceObjectItem { InputIndex = a, ObjectType = DeviceObjectTypeFlags.AbsoluteAxis });
            objects.Add(new DeviceObjectItem { InputIndex = 0, ObjectType = DeviceObjectTypeFlags.PointOfViewController });
            for (int b = 0; b < 11; b++)
                objects.Add(new DeviceObjectItem { InputIndex = b, ObjectType = DeviceObjectTypeFlags.PushButton });
            return new UserDevice
            {
                InstanceGuid = Guid.NewGuid(), VendorId = 0x054C, ProdId = 0x0268,
                SdlGuid = "ff00788c4c0500006802000000007601", RawAxisCount = 16, RawButtonCount = 22,
                CapType = InputDeviceType.Gamepad,
                DeviceObjects = objects.ToArray(),
            };
        }

        private static PadSetting OldPadSetting()
        {
            var ps = new PadSetting { ButtonA = "Button 0", ButtonB = "Button 1" };
            ps.UpdateChecksum();
            return ps;
        }

        private static MappingSet OldSet(UserDevice ds3)
        {
            var ms = new MappingSet();
            ms.Rows.Add(new MappingRow
            {
                Target = "ButtonA", LayerMask = "Base",
                Sources = new List<MappingSource> { new() { Kind = "Direct", DeviceGuid = ds3.InstanceGuidString, Descriptor = "Button 0" } },
            });
            ms.Rows.Add(new MappingRow
            {
                Target = "ButtonB", LayerMask = "Base",
                Sources = new List<MappingSource> { new() { Kind = "Direct", DeviceGuid = ds3.InstanceGuidString, Descriptor = "Button 1" } },
            });
            return ms;
        }

        private static T[] Slot0<T>(T value, T rest)
        {
            var a = Enumerable.Repeat(rest, InputManager.MaxPads).ToArray();
            a[0] = value;
            return a;
        }

        /// <summary>A stored profile whose slot 0 is a PlayStation slot on
        /// <paramref name="preset"/>, holding the pad with the old setting.</summary>
        private static ProfileData StoredProfile(string id, string preset, UserDevice ds3)
        {
            var ps = OldPadSetting();
            return new ProfileData
            {
                Id = id, Name = id,
                SlotCreated = Slot0(true, false),
                SlotControllerTypes = Slot0((int)VirtualControllerType.PlayStation, 0),
                SlotProfileIds = Slot0(preset, ""),
                Entries = new[] { new ProfileEntry { InstanceGuid = ds3.InstanceGuid, MapTo = 0, PadSettingChecksum = ps.PadSettingChecksum } },
                PadSettings = new[] { ps },
                SlotMappingSets = Slot0(OldSet(ds3), null),
            };
        }

        /// <summary>A PadForge.xml as a build before the fill wrote it: slot
        /// 0 a plain DualShock 3 (SIXAXIS) slot holding the pad, a stored
        /// profile with the same slot, and one whose slot is on the Full
        /// preset. <paramref name="old"/> false keeps the fill's marks, as a
        /// file saved after it holds them.</summary>
        private string File_(UserDevice ds3, bool old)
        {
            var ps = OldPadSetting();
            var us = new UserSetting { InstanceGuid = ds3.InstanceGuid, MapTo = 0, PadSettingChecksum = ps.PadSettingChecksum };
            var app = new AppSettingsData
            {
                SlotCreated = Slot0(true, false),
                SlotEnabled = Slot0(true, false),
                SlotControllerTypes = Slot0((int)VirtualControllerType.PlayStation, 0),
                SlotProfileIds = Slot0(Plain, ""),
            };
            var data = new SettingsFileData
            {
                Devices = new[] { ds3 },
                Settings = new[] { us },
                PadSettings = new[] { ps },
                SlotMappingSets = Slot0(OldSet(ds3), null),
                AppSettings = app,
                Profiles = new[] { StoredProfile("game", Plain, ds3), StoredProfile("race", Full, ds3) },
            };
            var written = new StringWriter();
            new XmlSerializer(typeof(SettingsFileData)).Serialize(written, data);
            string xml = written.ToString();
            if (old) xml = WithoutMarks(xml);
            // A StringWriter names UTF-16, and the file is written as UTF-8.
            xml = xml.Replace("encoding=\"utf-16\"", "encoding=\"utf-8\"");
            string path = Path.Combine(Path.GetTempPath(), "PadForgeDs3Pressure_" + Guid.NewGuid().ToString("N") + ".xml");
            _files.Add(path);
            File.WriteAllText(path, xml);
            return path;
        }

        private static string WithoutMarks(string xml)
        {
            string old = Regex.Replace(xml, @"\s*<DualShock3PressureFilled>\w+</DualShock3PressureFilled>", "");
            Assert.DoesNotContain("DualShock3PressureFilled", old, StringComparison.Ordinal);
            return old;
        }

        private static string Field(PadSetting ps, string target)
            => (string)typeof(PadSetting).GetProperty(target).GetValue(ps);

        private static PadSetting LiveSetting(UserDevice ds3)
        {
            lock (SettingsManager.UserSettings.SyncRoot)
                return SettingsManager.UserSettings.Items.Single(s => s.InstanceGuid == ds3.InstanceGuid && s.MapTo == 0).GetPadSetting();
        }

        private static PadSetting ProfileSetting(ProfileData p)
            => p.PadSettings.Single(s => s.PadSettingChecksum == p.Entries.Single().PadSettingChecksum);

        /// <summary>Each pressure target's Base row in the set reads the
        /// pad's own axis for it, as an assignment's merge writes it.</summary>
        private static void AssertRows(MappingSet ms, UserDevice ds3)
        {
            for (int i = 0; i < Targets.Length; i++)
            {
                var row = ms.Rows.Single(r => r.Target == Targets[i] && (r.LayerMask ?? "Base") == "Base");
                var source = Assert.Single(row.Sources);
                Assert.Equal(ds3.InstanceGuidString, source.DeviceGuid, ignoreCase: true);
                Assert.Equal(Axes[i], source.Descriptor);
            }
        }

        private static void AssertNoPressure(PadSetting ps, MappingSet ms)
        {
            Assert.All(Targets, t => Assert.Equal("", Field(ps, t) ?? ""));
            if (ms != null) Assert.DoesNotContain(ms.Rows, r => MappingSetMigrator.IsPressureTarget(r.Target));
        }

        [Fact]
        public void AnOldFileFillsThePlainSlotsPressure_InTheLiveSlotAndEveryStoredProfile()
        {
            var ds3 = CachedDs3();
            string path = File_(ds3, old: true);
            var (vm, settings) = Arrange();
            settings.LoadFromFile(path);

            var live = LiveSetting(ds3);
            Assert.Equal(Axes, Targets.Select(t => Field(live, t)));
            Assert.Equal(live.ComputeChecksum(), live.PadSettingChecksum);
            AssertRows(SettingsManager.SlotMappingSets[0], ds3);
            // The rest of the slot is as the file had it.
            Assert.Equal("Button 0", live.ButtonA);
            Assert.Equal("Button 1", live.ButtonB);

            var game = SettingsManager.Profiles.Single(p => p.Id == "game");
            Assert.Equal(Axes, Targets.Select(t => Field(ProfileSetting(game), t)));
            AssertRows(game.SlotMappingSets[0], ds3);

            // A Full slot had its rows before, so an empty one is the user's.
            var race = SettingsManager.Profiles.Single(p => p.Id == "race");
            AssertNoPressure(ProfileSetting(race), race.SlotMappingSets[0]);

            // The move to the Full preset keeps every row the fill gave.
            Assert.False(DeviceService.FillEmptyPresetMappingsForSlot(0, Plain, Full));
            Assert.Equal(Axes, Targets.Select(t => Field(LiveSetting(ds3), t)));
            GC.KeepAlive(vm);
        }

        /// <summary>The fill reaches the file, so the next load reads the
        /// rows from it and fills nothing again.</summary>
        [Fact]
        public void TheFilledRowsSurviveASaveAndALoad()
        {
            var ds3 = CachedDs3();
            string path = File_(ds3, old: true);
            var (vm, settings) = Arrange();
            settings.LoadFromFile(path);
            string saved = Path.Combine(Path.GetTempPath(), "PadForgeDs3Pressure_" + Guid.NewGuid().ToString("N") + ".xml");
            _files.Add(saved);
            Assert.True(settings.SaveToFile(saved));
            Assert.Contains("DualShock3PressureFilled", File.ReadAllText(saved), StringComparison.Ordinal);

            var (vm2, settings2) = Arrange();
            settings2.LoadFromFile(saved);
            Assert.Equal(Axes, Targets.Select(t => Field(LiveSetting(ds3), t)));
            AssertRows(SettingsManager.SlotMappingSets[0], ds3);
            var game = SettingsManager.Profiles.Single(p => p.Id == "game");
            Assert.Equal(Axes, Targets.Select(t => Field(ProfileSetting(game), t)));
            AssertRows(game.SlotMappingSets[0], ds3);
            GC.KeepAlive(vm);
            GC.KeepAlive(vm2);
        }

        /// <summary>A file saved after the fill holds its marks, so a plain
        /// slot whose pressure rows the user cleared keeps them cleared, live
        /// and in the stored profile.</summary>
        [Fact]
        public void AFileSavedAfterTheFillKeepsAClearedRowCleared()
        {
            var ds3 = CachedDs3();
            string path = File_(ds3, old: false);
            Assert.Contains("DualShock3PressureFilled", File.ReadAllText(path), StringComparison.Ordinal);
            var (vm, settings) = Arrange();
            settings.LoadFromFile(path);

            AssertNoPressure(LiveSetting(ds3), SettingsManager.SlotMappingSets[0]);
            var game = SettingsManager.Profiles.Single(p => p.Id == "game");
            AssertNoPressure(ProfileSetting(game), game.SlotMappingSets[0]);
            GC.KeepAlive(vm);
        }

        /// <summary>A profile exported before the fill and imported now has
        /// its plain slot filled for a pad this PC knows. One exported after
        /// it keeps what it holds.</summary>
        [Fact]
        public void AnOldProfileImportFillsItsPlainSlot()
        {
            var ds3 = CachedDs3();
            var (vm, _) = Arrange();
            lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(ds3);

            byte[] Archive(bool old)
            {
                var written = new StringWriter();
                new XmlSerializer(typeof(ProfileData)).Serialize(written, StoredProfile("game", Plain, ds3));
                string xml = written.ToString().Replace("encoding=\"utf-16\"", "encoding=\"utf-8\"");
                if (old) xml = WithoutMarks(xml);
                using var memory = new MemoryStream();
                using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
                using (var s = new StreamWriter(zip.CreateEntry("profile.xml").Open()))
                    s.Write(xml);
                return memory.ToArray();
            }

            var imported = ProfileTransfer.Import(Archive(old: true), out _);
            Assert.Equal(Axes, Targets.Select(t => Field(ProfileSetting(imported), t)));
            AssertRows(imported.SlotMappingSets[0], ds3);

            var kept = ProfileTransfer.Import(Archive(old: false), out _);
            AssertNoPressure(ProfileSetting(kept), kept.SlotMappingSets[0]);
            GC.KeepAlive(vm);
        }
    }
}
