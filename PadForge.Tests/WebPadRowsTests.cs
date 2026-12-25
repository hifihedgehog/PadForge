using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading;
using PadForge.Common.Input;
using PadForge.Engine.Data;
using PadForge.Engine.Menus;
using PadForge.Services;
using PadForge.ViewModels;

namespace PadForge.Tests
{
    /// <summary>
    /// What the web controller keeps of a pad that left. Its main address
    /// takes any client in the network, and a pad's ID and layout come from
    /// the address the client opens. So the rows in the settings file, the
    /// numbers in the pads' names and the length of both have a bound, and
    /// no row that the user has a use for goes for it.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class WebPadRowsTests : IDisposable
    {
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly List<ProfileData> _profiles = SettingsManager.Profiles;
        private readonly ProfileData _default = SettingsManager.PendingDefaultSnapshot;
        private readonly GlobalMacroData[] _shortcuts = SettingsManager.GlobalMacros;
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        private readonly ControllerDatabaseMine _mine = ControllerDatabaseMine.Current;
        private readonly (Guid Old, Guid New)[] _takenOver = TakenOver();

        public WebPadRowsTests()
        {
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.Profiles = new List<ProfileData>();
            SettingsManager.PendingDefaultSnapshot = null;
            SettingsManager.GlobalMacros = null;
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            ControllerDatabaseMine.Current = ControllerDatabaseMine.Empty;
        }

        public void Dispose()
        {
            SettingsManager.UserDevices = _devices;
            SettingsManager.UserSettings = _settings;
            SettingsManager.Profiles = _profiles;
            SettingsManager.PendingDefaultSnapshot = _default;
            SettingsManager.GlobalMacros = _shortcuts;
            SettingsManager.SlotMappingSets = _sets;
            ControllerDatabaseMine.Current = _mine;
            TakenOver(_takenOver);
        }

        /// <summary>The rows that new connections took over and that the window
        /// has not carried over yet, replaced with
        /// <paramref name="now"/>.</summary>
        private static (Guid Old, Guid New)[] TakenOver(params (Guid Old, Guid New)[] now)
        {
            lock (InputManager.PendingDeviceGuidMigrationsLock)
            {
                var before = InputManager.PendingDeviceGuidMigrations.ToArray();
                InputManager.PendingDeviceGuidMigrations.Clear();
                InputManager.PendingDeviceGuidMigrations.AddRange(now);
                return before;
            }
        }

        private static UserDevice Row(string path, int day)
        {
            var row = new UserDevice
            {
                InstanceGuid = Guid.NewGuid(),
                DevicePath = path,
                DateUpdated = new DateTime(2026, 1, 1).AddDays(day),
            };
            SettingsManager.UserDevices.Items.Add(row);
            return row;
        }

        private static ProfileData ProfileOf(UserDevice row)
            => new() { Entries = new[] { new ProfileEntry { InstanceGuid = row.InstanceGuid } } };

        [Fact]
        public void PadsNothingUses_LeaveTheSixtyFourRowsSeenLast()
        {
            // The oldest rows of all are the ones the user has a use for.
            var assigned = Row("web://xbox360:a", 0);
            var inAProfile = Row("web://ds4:b", 0);
            var inTheDefault = Row("web://gamepad:c", 0);
            var named = Row("web://custom:d:d", 0);
            named.DisplayName = "Tablet";
            var connected = Row("web://touchpad:e", 0);
            connected.IsOnline = true;
            var usb = Row(@"\\?\hid#vid_045e&pid_028e", 0);
            SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = assigned.InstanceGuid, MapTo = 0 });
            SettingsManager.Profiles.Add(ProfileOf(inAProfile));
            SettingsManager.PendingDefaultSnapshot = ProfileOf(inTheDefault);
            var kept = new[] { assigned, inAProfile, inTheDefault, named, connected, usb };

            // The newest comes first, so the order in the list decides nothing.
            var others = Enumerable.Range(1, 200).Reverse().Select(day => Row("web://xbox360:" + day, day)).ToArray();
            Assert.Equal(200 - SettingsManager.MostUnusedRows, SettingsManager.DropUnusedNetworkRows());
            Assert.Equal(kept.Concat(others.Take(SettingsManager.MostUnusedRows)), SettingsManager.UserDevices.Items);
            Assert.Equal(0, SettingsManager.DropUnusedNetworkRows());
        }

        /// <summary>Rows that nothing uses, one more than are kept, each seen
        /// after every row before it. The first of them goes.</summary>
        private static UserDevice[] OneTooMany()
            => Enumerable.Range(1, SettingsManager.MostUnusedRows + 1).Select(day => Row("web://made-up:" + day, day)).ToArray();

        private static MappingSet SetOf(string device)
            => new() { Rows = { new MappingRow { Target = "ButtonA", Sources = { new MappingSource { DeviceGuid = device } } } } };

        /// <summary>A pad that has no assignment and that the configuration
        /// names in one place alone: its row stays, however long ago it was
        /// seen.</summary>
        [Theory]
        [InlineData("mapping row")]
        [InlineData("layer activator")]
        [InlineData("menu")]
        [InlineData("settings of another device")]
        [InlineData("profile shortcut")]
        [InlineData("mapping row of a saved profile")]
        [InlineData("macro of a saved profile")]
        [InlineData("macro action of a saved profile")]
        [InlineData("haptic mirror of a saved profile")]
        [InlineData("mapping row of the default profile")]
        [InlineData("own controller mapping")]
        [InlineData("live macro")]
        [InlineData("input list of a controller")]
        [InlineData("row a new connection took over")]
        public void APadTheConfigurationNames_KeepsItsRow(string place)
        {
            var row = Row("web://xbox360:a", 0);
            string id = row.InstanceGuid.ToString();
            object live = null;
            switch (place)
            {
                case "mapping row":
                    SettingsManager.SlotMappingSets[0] = SetOf(id);
                    break;
                case "layer activator":
                    SettingsManager.SlotMappingSets[0] = new MappingSet { ShiftActivators = { new ShiftActivator { DeviceGuid = id } } };
                    break;
                case "menu":
                    SettingsManager.SlotMappingSets[0] = new MappingSet { Menus = { new MenuDefinitionEntry { DeviceGuid = id } } };
                    break;
                case "settings of another device":
                    var other = new UserSetting { InstanceGuid = Guid.NewGuid(), MapTo = 0 };
                    other.SetPadSetting(new PadSetting { GyroAimEngageDeviceGuid = id });
                    SettingsManager.UserSettings.Items.Add(other);
                    break;
                case "profile shortcut":
                    SettingsManager.GlobalMacros = new[] { new GlobalMacroData { TriggerEntries = new[] { new TriggerButtonEntry { DeviceInstanceGuid = row.InstanceGuid } } } };
                    break;
                case "mapping row of a saved profile":
                    SettingsManager.Profiles.Add(new ProfileData { SlotMappingSets = new[] { SetOf(id) } });
                    break;
                case "macro of a saved profile":
                    SettingsManager.Profiles.Add(new ProfileData { Macros = new[] { new MacroData { TriggerInputs = "in:" + id + ":btn:3" } } });
                    break;
                case "macro action of a saved profile":
                    SettingsManager.Profiles.Add(new ProfileData { Macros = new[] { new MacroData { Actions = new[] { new ActionData { SourceDeviceGuid = id } } } } });
                    break;
                case "haptic mirror of a saved profile":
                    SettingsManager.Profiles.Add(new ProfileData { DeviceSlotConfigs = new[] { new DeviceSlotConfigData { AudioMirrorEngageDeviceGuid = id } } });
                    break;
                case "mapping row of the default profile":
                    SettingsManager.PendingDefaultSnapshot = new ProfileData { SlotMappingSets = new[] { SetOf(id) } };
                    break;
                case "own controller mapping":
                    string bare = row.InstanceGuid.ToString("N");
                    Assert.True(SdlMappingRow.TryParse(bare + ",Pad,a:b0,platform:Windows,", out var mapping, out _));
                    ControllerDatabaseMine.Current = ControllerDatabaseMine.Empty.With(new ControllerDatabaseMineRow(bare, mapping,
                        DateTime.UnixEpoch, null, row.InstanceGuid, Array.Empty<ControllerDatabaseBefore>()));
                    break;
                case "live macro":
                    live = new[] { new[] { new MacroItem { TriggerDeviceGuid = row.InstanceGuid } } };
                    break;
                case "input list of a controller":
                    live = new HashSet<string> { "any", id };
                    break;
                default:
                    var before = Guid.NewGuid();
                    SettingsManager.SlotMappingSets[0] = SetOf(before.ToString());
                    TakenOver((before, row.InstanceGuid));
                    break;
            }
            var others = OneTooMany();
            Assert.Equal(1, SettingsManager.DropUnusedNetworkRows(live));
            Assert.Equal(others.Skip(1).Prepend(row), SettingsManager.UserDevices.Items);
        }

        /// <summary>A pad that the user set something on: its row stays, however
        /// long ago it was seen.</summary>
        [Theory]
        [InlineData(nameof(UserDevice.DisplayName), "Tablet")]
        [InlineData(nameof(UserDevice.IsEnabled), false)]
        [InlineData(nameof(UserDevice.HiddenFromList), true)]
        [InlineData(nameof(UserDevice.HidHideEnabled), true)]
        [InlineData(nameof(UserDevice.ConsumeInputEnabled), true)]
        [InlineData(nameof(UserDevice.ForceRawJoystickMode), true)]
        [InlineData(nameof(UserDevice.TouchpadOnlyInPadForge), true)]
        [InlineData(nameof(UserDevice.QuickChargeEnabled), true)]
        [InlineData(nameof(UserDevice.IdleDisconnectSeconds), 300)]
        [InlineData(nameof(UserDevice.MouseDpi), 1600)]
        [InlineData(nameof(UserDevice.GunCalibration), "1,2,3,4")]
        [InlineData(nameof(UserDevice.FalconCalibration), "60,60,60")]
        [InlineData(nameof(UserDevice.WheelCalibration), "1")]
        public void APadTheUserSetSomethingOn_KeepsItsRow(string setting, object value)
        {
            var row = Row("web://xbox360:a", 0);
            typeof(UserDevice).GetProperty(setting).SetValue(row, value);
            var others = OneTooMany();
            Assert.Equal(1, SettingsManager.DropUnusedNetworkRows());
            Assert.Equal(others.Skip(1).Prepend(row), SettingsManager.UserDevices.Items);
        }

        /// <summary>A linked PC picks the IDs of its devices. Each PC has the
        /// bound for itself, so one that makes them up costs another PC no
        /// row.</summary>
        [Fact]
        public void EachLinkedPc_LeavesItsOwnSixtyFourRowsSeenLast()
        {
            var assigned = Row("peer://ab12cd34/a", 0);
            SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = assigned.InstanceGuid, MapTo = 0 });
            var another = Enumerable.Range(1, 30).Select(day => Row("peer://ef56ab78/" + day, day)).ToArray();
            var others = Enumerable.Range(1, 200).Reverse().Select(day => Row($"peer://ab12cd34/{day}/x", 100 + day)).ToArray();
            Assert.Equal(200 - SettingsManager.MostUnusedRows, SettingsManager.DropUnusedNetworkRows());
            Assert.Equal(new[] { assigned }.Concat(another).Concat(others.Take(SettingsManager.MostUnusedRows)), SettingsManager.UserDevices.Items);
        }

        [Theory]
        [InlineData("xbox360", "xbox360")]
        [InlineData("DualSense", "dualsense")]
        [InlineData("gamepad", "gamepad")]
        [InlineData("custom:a1b2c3d4e5f6", "custom:a1b2c3d4e5f6")]
        [InlineData(null, "xbox360")]
        [InlineData("made-up", "xbox360")]
        [InlineData("custom:made-up", "xbox360")]
        [InlineData("menus", "xbox360")]
        [InlineData("play", "xbox360")]
        public void ALayoutNoPageOffers_IsTheDefaultOne(string named, string key)
            => Assert.Equal(key, WebControllerServer.LayoutKeyOf(named));

        [Fact]
        public void PadsThatLeft_GiveUpTheirNumbers_AndAConnectedOneKeepsItsOwn()
        {
            using var listener = new Listener();
            using var server = new WebControllerServer(_ => null, () => listener);
            Assert.True(server.Start(18080));
            Assert.Equal(1, server.AllocateClientNumber(server.Generation, "ds4:here", "ds4"));
            const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic;
            object session = Activator.CreateInstance(typeof(WebControllerServer).GetNestedType("ClientSession", BindingFlags.NonPublic),
                new object[] { null, null, null });
            var clients = (IDictionary)typeof(WebControllerServer).GetField("_clients", inside).GetValue(server);
            clients.Add("ds4:here", session);
            try
            {
                var numbers = (IDictionary)typeof(WebControllerServer).GetField("_clientPadIds", inside).GetValue(server);
                for (int i = 0; i < 1000; i++)
                {
                    Assert.NotNull(server.AllocateClientNumber(server.Generation, "xbox360:" + i, "xbox360"));
                    Assert.InRange(numbers.Count, 1, WebControllerServer.MostNumberedPads);
                }
                Assert.Equal(1, server.AllocateClientNumber(server.Generation, "ds4:here", "ds4"));
                Assert.Equal(2, server.AllocateClientNumber(server.Generation, "ds4:next", "ds4"));
            }
            finally { clients.Clear(); }
        }

        /// <summary>A listener that nobody reaches.</summary>
        private sealed class Listener : IWebControllerListener, IDisposable
        {
            private readonly ManualResetEventSlim _closed = new();
            public bool IsListening { get; private set; }
            public void Start(string prefix) => IsListening = true;
            public void AddPrefix(string prefix) { }
            public HttpListenerContext GetContext()
            {
                _closed.Wait(TimeSpan.FromSeconds(10));
                throw new HttpListenerException();
            }
            public void Stop() { IsListening = false; _closed.Set(); }
            public void Close() => Stop();
            public void Dispose() => _closed.Set();
        }
    }
}
