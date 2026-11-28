using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Serialization;
using PadForge.Common.Input;
using PadForge.Common.Input.Peripherals;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// What the settings load adds to the live slots after the slots' grids
    /// are built reaches the file: the motion rows the load backfills for a
    /// gyro pad (SettingsService.EnsureMotionRowsForAllSlots), and the vendor
    /// row the load assigns for a shipped lighting switch
    /// (PeripheralSwitchMigration.AssignLive). The save pushes each built
    /// grid into its slot's set, so a grid built before the change writes
    /// the rows it had back over the set. Loaded, saved and loaded again
    /// through the real settings service, from files in the temp folder.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class LoadTimeSetChangeSaveTests : IDisposable
    {
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly List<ProfileData> _profiles = SettingsManager.Profiles;
        private readonly string _active = SettingsManager.ActiveProfileId;
        private readonly ProfileData _pendingDefault = SettingsManager.PendingDefaultSnapshot;
        private readonly bool[] _created = SettingsManager.SlotCreated;
        private readonly bool[] _enabled = SettingsManager.SlotEnabled;
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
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

        private string NewPath()
        {
            string path = Path.Combine(Path.GetTempPath(), "PadForgeLoadTimeSet_" + Guid.NewGuid().ToString("N") + ".xml");
            _files.Add(path);
            return path;
        }

        private static T[] Slot0<T>(T value, T rest)
        {
            var a = Enumerable.Repeat(rest, InputManager.MaxPads).ToArray();
            a[0] = value;
            return a;
        }

        /// <summary>A file whose slot 0 is a DualSense slot holding a gyro
        /// pad, its set carrying the pad's A button and no motion row, and
        /// <paramref name="appXml"/> added to its app settings.</summary>
        private string File_(UserDevice pad, string appXml = "")
        {
            var ps = new PadSetting { ButtonA = "Button 0" };
            ps.UpdateChecksum();
            var ms = new MappingSet();
            ms.Rows.Add(new MappingRow
            {
                Target = "ButtonA", LayerMask = "Base",
                Sources = new List<MappingSource> { new() { Kind = "Direct", DeviceGuid = pad.InstanceGuidString, Descriptor = "Button 0" } },
            });
            var data = new SettingsFileData
            {
                Devices = new[] { pad },
                Settings = new[] { new UserSetting { InstanceGuid = pad.InstanceGuid, MapTo = 0, PadSettingChecksum = ps.PadSettingChecksum } },
                PadSettings = new[] { ps },
                SlotMappingSets = Slot0(ms, null),
                AppSettings = new AppSettingsData
                {
                    SlotCreated = Slot0(true, false),
                    SlotEnabled = Slot0(true, false),
                    SlotControllerTypes = Slot0((int)VirtualControllerType.PlayStation, 0),
                    SlotProfileIds = Slot0("dualsense", ""),
                },
            };
            var written = new StringWriter();
            new XmlSerializer(typeof(SettingsFileData)).Serialize(written, data);
            string xml = written.ToString().Replace("encoding=\"utf-16\"", "encoding=\"utf-8\"");
            if (appXml.Length > 0)
            {
                int at = xml.IndexOf("</AppSettings>", StringComparison.Ordinal);
                Assert.True(at > 0);
                xml = xml.Insert(at, appXml);
            }
            string path = NewPath();
            File.WriteAllText(path, xml);
            return path;
        }

        private static UserDevice GyroPad() => new()
        {
            InstanceGuid = Guid.NewGuid(), VendorId = 0x054C, ProdId = 0x0CE6,
            CapType = InputDeviceType.Gamepad, HasGyro = true, HasAccel = true,
        };

        private static MappingRow MotionRow(string target)
            => SettingsManager.SlotMappingSets[0]?.Rows.FirstOrDefault(r => r.Target == target && (r.LayerMask ?? "Base") == "Base");

        /// <summary>The load backfills the gyro pad's two motion rows, and
        /// they are in the file the next save writes: the reload has both,
        /// each with the pad's source. An empty motion row in the file reads
        /// as the user's off switch, which the backfill never refills.</summary>
        [Fact]
        public void TheMotionRowsTheLoadBackfillsReachTheFile()
        {
            var pad = GyroPad();
            string path = File_(pad);
            var (vm, settings) = Arrange();
            settings.LoadFromFile(path);
            foreach (var target in new[] { MappingSetMigrator.MotionGyroTarget, MappingSetMigrator.MotionAccelTarget })
                Assert.Contains(MotionRow(target).Sources, s => string.Equals(s.DeviceGuid, pad.InstanceGuidString, StringComparison.OrdinalIgnoreCase));

            string saved = NewPath();
            Assert.True(settings.SaveToFile(saved));
            var (vm2, settings2) = Arrange();
            settings2.LoadFromFile(saved);
            foreach (var target in new[] { MappingSetMigrator.MotionGyroTarget, MappingSetMigrator.MotionAccelTarget })
            {
                var row = MotionRow(target);
                Assert.NotNull(row);
                Assert.Contains(row.Sources, s => string.Equals(s.DeviceGuid, pad.InstanceGuidString, StringComparison.OrdinalIgnoreCase));
            }
            GC.KeepAlive(vm);
            GC.KeepAlive(vm2);
        }

        /// <summary>A file from before #494 with the Razer Chroma mirror on
        /// gets the Chroma row assigned to its DualSense slot at the load, and
        /// the reload of the next save still has it there.</summary>
        [Fact]
        public void TheVendorRowTheLoadAssignsReachesTheFile()
        {
            var pad = GyroPad();
            string path = File_(pad, "<EnableChromaLightbar>true</EnableChromaLightbar>");
            var chroma = PeripheralOutputRow.IdentityFor(PeripheralRowKind.RazerChroma);
            var (vm, settings) = Arrange();
            settings.LoadFromFile(path);
            lock (SettingsManager.UserSettings.SyncRoot)
                Assert.Contains(SettingsManager.UserSettings.Items, s => s.InstanceGuid == chroma && s.MapTo == 0);

            string saved = NewPath();
            Assert.True(settings.SaveToFile(saved));
            var (vm2, settings2) = Arrange();
            settings2.LoadFromFile(saved);
            lock (SettingsManager.UserSettings.SyncRoot)
                Assert.Contains(SettingsManager.UserSettings.Items, s => s.InstanceGuid == chroma && s.MapTo == 0);
            // The pad's own rows are as the file had them.
            Assert.Contains(SettingsManager.SlotMappingSets[0].Rows, r => r.Target == "ButtonA" && r.Sources.Count == 1);
            GC.KeepAlive(vm);
            GC.KeepAlive(vm2);
        }
    }
}
