using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Serialization;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The plain DualShock 3 (SIXAXIS) slots the first load after HIDMaestro
    /// 2.4.1 cannot fill from a saved record: a record with no SDL GUID (a
    /// pad last read by a Remote Link peer older than the link's GUID tail,
    /// or by a build before PadForge kept the GUID), a profile entry whose
    /// pad this PC has no record of (a profile from another PC, a record
    /// dropped), and a pad that comes back under another instance. Each is
    /// marked owed. It is filled once the pad connects, or at a change to the
    /// Full preset with the pad there, the change that filled it at
    /// 4702f18cb. Loaded and saved through the real settings service.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class DualShock3PressureOwedTests : IDisposable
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

        private static (MainViewModel Vm, SettingsService Settings, InputService Input) Arrange()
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
            var input = new InputService(vm) { SettingsService = settings };
            return (vm, settings, input);
        }

        private string NewPath()
        {
            string path = Path.Combine(Path.GetTempPath(), "PadForgeDs3Owed_" + Guid.NewGuid().ToString("N") + ".xml");
            _files.Add(path);
            return path;
        }

        /// <summary>A DualShock 3 as a file records it with no SDL GUID:
        /// SDL's sixteen axes, the last ten its pressures, no open device.</summary>
        private static UserDevice RecordWithoutGuid() => new()
        {
            InstanceGuid = Guid.NewGuid(), VendorId = 0x054C, ProdId = 0x0268,
            SdlGuid = "", RawAxisCount = 16, RawButtonCount = 22, CapType = InputDeviceType.Gamepad,
        };

        /// <summary>The pad connected, as SDL's PS3 driver opens it.</summary>
        private static void Connect(UserDevice ud)
        {
            var w = new SdlDeviceWrapper();
            void Set(string name, object value) => typeof(SdlDeviceWrapper).GetProperty(name).SetValue(w, value);
            Set(nameof(SdlDeviceWrapper.VendorId), (ushort)0x054C);
            Set(nameof(SdlDeviceWrapper.ProductId), (ushort)0x0268);
            Set(nameof(SdlDeviceWrapper.RawAxisCount), 16);
            Set(nameof(SdlDeviceWrapper.RawButtonCount), 11);
            ud.Device = w;
            ud.IsOnline = true;
        }

        private static T[] Slot0<T>(T value, T rest)
        {
            var a = Enumerable.Repeat(rest, InputManager.MaxPads).ToArray();
            a[0] = value;
            return a;
        }

        private static MappingSet OldSet(Guid pad)
        {
            var ms = new MappingSet();
            ms.Rows.Add(new MappingRow
            {
                Target = "ButtonA", LayerMask = "Base",
                Sources = new List<MappingSource> { new() { Kind = "Direct", DeviceGuid = pad.ToString(), Descriptor = "Button 0" } },
            });
            return ms;
        }

        /// <summary>A file from before the fill: slot 0 a plain DS3 slot
        /// holding <paramref name="live"/>, and a stored profile "game" whose
        /// slot 0 holds <paramref name="stored"/>, a pad the file has no
        /// record of when <paramref name="storedKnown"/> is false.</summary>
        private string OldFile(UserDevice live, Guid stored, bool storedKnown)
        {
            var ps = new PadSetting { ButtonA = "Button 0" };
            ps.UpdateChecksum();
            var profilePs = ps.CloneDeep();
            var game = new ProfileData
            {
                Id = "game", Name = "game",
                SlotCreated = Slot0(true, false),
                SlotControllerTypes = Slot0((int)VirtualControllerType.PlayStation, 0),
                SlotProfileIds = Slot0(Plain, ""),
                Entries = new[] { new ProfileEntry { InstanceGuid = stored, MapTo = 0, PadSettingChecksum = profilePs.PadSettingChecksum } },
                PadSettings = new[] { profilePs },
                SlotMappingSets = Slot0(OldSet(stored), null),
            };
            var data = new SettingsFileData
            {
                Devices = storedKnown && stored != live.InstanceGuid
                    ? new[] { live, new UserDevice { InstanceGuid = stored, VendorId = 0x054C, ProdId = 0x0268, CapType = InputDeviceType.Gamepad } }
                    : new[] { live },
                Settings = new[] { new UserSetting { InstanceGuid = live.InstanceGuid, MapTo = 0, PadSettingChecksum = ps.PadSettingChecksum } },
                PadSettings = new[] { ps },
                SlotMappingSets = Slot0(OldSet(live.InstanceGuid), null),
                AppSettings = new AppSettingsData
                {
                    SlotCreated = Slot0(true, false),
                    SlotEnabled = Slot0(true, false),
                    SlotControllerTypes = Slot0((int)VirtualControllerType.PlayStation, 0),
                    SlotProfileIds = Slot0(Plain, ""),
                },
                Profiles = new[] { game },
            };
            var written = new StringWriter();
            new XmlSerializer(typeof(SettingsFileData)).Serialize(written, data);
            string xml = System.Text.RegularExpressions.Regex.Replace(written.ToString(),
                @"\s*<DualShock3PressureFilled>\w+</DualShock3PressureFilled>", "");
            xml = xml.Replace("encoding=\"utf-16\"", "encoding=\"utf-8\"");
            string path = NewPath();
            File.WriteAllText(path, xml);
            return path;
        }

        private static string Field(PadSetting ps, string target)
            => (string)typeof(PadSetting).GetProperty(target).GetValue(ps);

        private static UserSetting Live(Guid pad)
        {
            lock (SettingsManager.UserSettings.SyncRoot)
                return SettingsManager.UserSettings.Items.Single(s => s.InstanceGuid == pad && s.MapTo == 0);
        }

        private static void AssertFilled(UserSetting us)
        {
            Assert.Equal(Axes, Targets.Select(t => Field(us.GetPadSetting(), t)));
            Assert.False(us.DualShock3PressureOwed);
            for (int i = 0; i < Targets.Length; i++)
            {
                var row = SettingsManager.SlotMappingSets[0].Rows.Single(r => r.Target == Targets[i] && (r.LayerMask ?? "Base") == "Base");
                Assert.Contains(row.Sources, s => string.Equals(s.DeviceGuid, us.InstanceGuid.ToString(), StringComparison.OrdinalIgnoreCase)
                    && s.Descriptor == Axes[i]);
            }
        }

        /// <summary>A record the load cannot read pressure from is marked
        /// owed with its rows empty, and the pad's connect fills them as the
        /// load would have, into the setting and the set, and the file the
        /// next save writes holds them.</summary>
        [Fact]
        public void ARecordWithoutAGuidIsOwed_AndItsConnectFillsIt()
        {
            var pad = RecordWithoutGuid();
            string path = OldFile(pad, pad.InstanceGuid, storedKnown: true);
            var (vm, settings, _) = Arrange();
            settings.LoadFromFile(path);

            var us = Live(pad.InstanceGuid);
            Assert.All(Targets, t => Assert.Equal("", Field(us.GetPadSetting(), t)));
            Assert.True(us.DualShock3PressureOwed);
            // Offline, nothing is asked yet.
            Assert.Null(DualShock3PressureFill.CompleteOwed(Shape(vm)).Filled);
            Assert.True(us.DualShock3PressureOwed);

            Connect(SettingsManager.FindDeviceByInstanceGuid(pad.InstanceGuid));
            var done = DualShock3PressureFill.CompleteOwed(Shape(vm));
            Assert.True(done.Changed);
            Assert.Equal(new[] { 0 }, done.Filled);
            AssertFilled(us);

            vm.Pads[0].RebuildMappings();
            string saved = NewPath();
            Assert.True(settings.SaveToFile(saved));
            var (vm2, settings2, _) = Arrange();
            settings2.LoadFromFile(saved);
            AssertFilled(Live(pad.InstanceGuid));
            GC.KeepAlive(vm2);
        }

        /// <summary>The owed slot's change to the Full preset with the pad
        /// connected fills the rows, as the change did at 4702f18cb, and ends
        /// the debt.</summary>
        [Fact]
        public void TheChangeToFullFillsAnOwedSlot()
        {
            var pad = RecordWithoutGuid();
            string path = OldFile(pad, pad.InstanceGuid, storedKnown: true);
            var (vm, settings, _) = Arrange();
            settings.LoadFromFile(path);
            var us = Live(pad.InstanceGuid);
            Assert.True(us.DualShock3PressureOwed);

            Connect(SettingsManager.FindDeviceByInstanceGuid(pad.InstanceGuid));
            Assert.True(DeviceService.FillEmptyPresetMappingsForSlot(0, Plain, Full));
            Assert.Equal(Axes, Targets.Select(t => Field(us.GetPadSetting(), t)));
            Assert.False(us.DualShock3PressureOwed);
            GC.KeepAlive(vm);
        }

        /// <summary>A stored profile's pad this PC has no record of is owed
        /// in the profile, the mark is in the file the next save writes, and
        /// applying the profile hands it to the live assignment.</summary>
        [Fact]
        public void AStoredProfilesUnknownPadIsOwedThroughTheFileAndTheApply()
        {
            var live = RecordWithoutGuid();
            var stranger = Guid.NewGuid();
            string path = OldFile(live, stranger, storedKnown: false);
            var (vm, settings, _) = Arrange();
            settings.LoadFromFile(path);
            Assert.True(SettingsManager.Profiles.Single(p => p.Id == "game").Entries.Single().DualShock3PressureOwed);

            string saved = NewPath();
            Assert.True(settings.SaveToFile(saved));
            var (vm2, settings2, input2) = Arrange();
            settings2.LoadFromFile(saved);
            var game = SettingsManager.Profiles.Single(p => p.Id == "game");
            Assert.True(game.Entries.Single().DualShock3PressureOwed);

            input2.ApplyProfile(game);
            Assert.True(Live(stranger).DualShock3PressureOwed);
            GC.KeepAlive(vm);
            GC.KeepAlive(vm2);
        }

        /// <summary>A pad whose saved record answers is filled at the load
        /// and owes nothing.</summary>
        [Fact]
        public void ARecordThatAnswersOwesNothing()
        {
            var pad = RecordWithoutGuid();
            pad.SdlGuid = "ff00788c4c0500006802000000006801";
            string path = OldFile(pad, pad.InstanceGuid, storedKnown: true);
            var (vm, settings, _) = Arrange();
            settings.LoadFromFile(path);
            AssertFilled(Live(pad.InstanceGuid));
            Assert.False(SettingsManager.Profiles.Single(p => p.Id == "game").Entries.Single().DualShock3PressureOwed);
            GC.KeepAlive(vm);
        }

        /// <summary>Step 1's device walk asks for what is owed, after the
        /// Bliss-Box ports' own.</summary>
        [Fact]
        public void TheDeviceWalkCompletesWhatIsOwed()
        {
            string dir = AppContext.BaseDirectory;
            var d = new DirectoryInfo(dir);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "PadForge.sln"))) d = d.Parent;
            Assert.NotNull(d);
            string source = File.ReadAllText(Path.Combine(d.FullName, "PadForge.App", "Services", "InputService.cs"));
            // The call in the device walk's handler (OnDevicesUpdated), right
            // after the Bliss-Box ports' own.
            int owed = source.IndexOf("                CompleteOwedDualShock3Pressure();", StringComparison.Ordinal);
            Assert.True(owed > 0);
            int bliss = source.LastIndexOf("                CompleteOwedBlissBoxMappings();", owed, StringComparison.Ordinal);
            Assert.True(bliss > 0 && owed - bliss < 300);
            int handler = source.LastIndexOf("private void OnDevicesUpdated(", owed, StringComparison.Ordinal);
            Assert.True(handler > 0 && handler > source.LastIndexOf("\n        private ", bliss, StringComparison.Ordinal) - 1);
        }

        private static Func<int, (VirtualControllerType, string)> Shape(MainViewModel vm)
            => slot => (vm.Pads[slot].OutputType, vm.Pads[slot].ProfileId);
    }
}
