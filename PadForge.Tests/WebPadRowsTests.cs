using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading;
using PadForge.Common.Input;
using PadForge.Engine.Data;
using PadForge.Services;

namespace PadForge.Tests
{
    /// <summary>
    /// What the web controller keeps of a pad that left. Its main address
    /// takes any client in the network, and a pad's ID and layout come from
    /// the address the client opens. So the rows in the settings file, the
    /// numbers in the pads' names and the length of both have a bound, and
    /// nothing that the user assigned goes for it.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class WebPadRowsTests : IDisposable
    {
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly List<ProfileData> _profiles = SettingsManager.Profiles;
        private readonly ProfileData _default = SettingsManager.PendingDefaultSnapshot;

        public WebPadRowsTests()
        {
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.Profiles = new List<ProfileData>();
            SettingsManager.PendingDefaultSnapshot = null;
        }

        public void Dispose()
        {
            SettingsManager.UserDevices = _devices;
            SettingsManager.UserSettings = _settings;
            SettingsManager.Profiles = _profiles;
            SettingsManager.PendingDefaultSnapshot = _default;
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
            Assert.Equal(200 - SettingsManager.MostUnusedWebPads, SettingsManager.DropUnusedWebPads());
            Assert.Equal(kept.Concat(others.Take(SettingsManager.MostUnusedWebPads)), SettingsManager.UserDevices.Items);
            Assert.Equal(0, SettingsManager.DropUnusedWebPads());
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
