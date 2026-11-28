using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The Settings page's Reload with a device connected that the file does
    /// not hold yet: a web controller that connected less than the
    /// autosave's two quiet seconds before the click. Its record stays in
    /// the device list, so the engine still reads it and its disconnect
    /// still finds it. Loaded through the real settings service.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class SettingsReloadLiveDeviceTests : IDisposable
    {
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly List<ProfileData> _profiles = SettingsManager.Profiles;
        private readonly string _active = SettingsManager.ActiveProfileId;
        private readonly ProfileData _pendingDefault = SettingsManager.PendingDefaultSnapshot;
        private readonly bool[] _created = SettingsManager.SlotCreated;
        private readonly bool[] _enabled = SettingsManager.SlotEnabled;
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        private readonly string _path = Path.Combine(Path.GetTempPath(), "PadForgeReloadLive_" + Guid.NewGuid().ToString("N") + ".xml");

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
            InputManager.RegistrationFoundForTest = null;
            try { File.Delete(_path); } catch { }
        }

        [Fact]
        public void AReload_KeepsALiveDeviceTheFileDoesNotHold()
        {
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.Profiles = new List<ProfileData>();
            SettingsManager.ActiveProfileId = null;
            SettingsManager.PendingDefaultSnapshot = null;
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            var settings = new SettingsService(new MainViewModel());

            // The file holds one pad, saved before the web controller came.
            var savedPad = new UserDevice { InstanceGuid = Guid.NewGuid(), ProductGuid = Guid.NewGuid() };
            SettingsManager.UserDevices.Items.Add(savedPad);
            Assert.True(settings.SaveToFile(_path));

            // The saved pad is connected, a web controller connects, and an
            // offline record the file lacks is in the list as well.
            savedPad.Device = new WebControllerDevice("saved-pad", "Saved Pad");
            savedPad.IsOnline = true;
            var web = new WebControllerDevice("live-phone", "Live Phone");
            var webRecord = new UserDevice();
            webRecord.LoadFromWebDevice(web);
            webRecord.IsOnline = true;
            var offline = new UserDevice { InstanceGuid = Guid.NewGuid(), ProductGuid = Guid.NewGuid() };
            SettingsManager.UserDevices.Items.Add(webRecord);
            SettingsManager.UserDevices.Items.Add(offline);

            settings.LoadFromFile(_path);

            var items = SettingsManager.UserDevices.Items;
            var kept = Assert.Single(items, d => d.InstanceGuid == web.InstanceGuid);
            Assert.Same(webRecord, kept);
            Assert.Same(web, kept.Device);
            Assert.True(kept.IsOnline);
            // The file's own record still takes the pad's open device.
            var loaded = Assert.Single(items, d => d.InstanceGuid == savedPad.InstanceGuid);
            Assert.NotSame(savedPad, loaded);
            Assert.Same(savedPad.Device, loaded.Device);
            Assert.True(loaded.IsOnline);
            // A record with no open device that the file lacks goes.
            Assert.DoesNotContain(items, d => d.InstanceGuid == offline.InstanceGuid);
            Assert.Equal(2, items.Count);
        }

        /// <summary>A pad the file holds under its old identity that came back
        /// under a new one since the save: the engine renamed the file's row
        /// and moved its assignment in memory. The reload gives the row and the
        /// assignment back under the old identity and leaves the live row out,
        /// so the engine's next pass adopts the row again by its product, as
        /// it does for any pad whose row is gone.</summary>
        [Fact]
        public void AReload_LeavesOutALiveRowItsFileHoldsUnderItsOldIdentity()
        {
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.Profiles = new List<ProfileData>();
            SettingsManager.ActiveProfileId = null;
            SettingsManager.PendingDefaultSnapshot = null;
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            SettingsManager.SlotCreated[0] = true;
            var settings = new SettingsService(new MainViewModel());

            Guid product = Guid.NewGuid(), oldGuid = Guid.NewGuid(), newGuid = Guid.NewGuid();
            var row = new UserDevice { InstanceGuid = oldGuid, ProductGuid = product };
            SettingsManager.UserDevices.Items.Add(row);
            var setting = new UserSetting { InstanceGuid = oldGuid, MapTo = 0 };
            SettingsManager.UserSettings.Items.Add(setting);
            Assert.True(settings.SaveToFile(_path));

            // The pad came back under a new identity and took its row.
            row.InstanceGuid = newGuid;
            setting.InstanceGuid = newGuid;
            row.Device = new WebControllerDevice("returned-pad", "Returned Pad");
            row.IsOnline = true;

            settings.LoadFromFile(_path);

            var items = SettingsManager.UserDevices.Items;
            Assert.DoesNotContain(items, d => d.InstanceGuid == newGuid);
            var saved = Assert.Single(items);
            Assert.Equal(oldGuid, saved.InstanceGuid);
            Assert.Null(saved.Device);
            Assert.NotNull(SettingsManager.FindSettingByInstanceGuidAndSlot(oldGuid, 0));
        }

        /// <summary>A Reload clicked while a web controller registers on its
        /// socket's thread: the reload runs between the registration's taking
        /// of a new row and its loading of the device, from another thread,
        /// as the window's would. The device is still listed and online after
        /// both.</summary>
        [Fact]
        public void AReloadDuringARegistration_KeepsTheRegisteredDevice()
        {
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.Profiles = new List<ProfileData>();
            SettingsManager.ActiveProfileId = null;
            SettingsManager.PendingDefaultSnapshot = null;
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            var settings = new SettingsService(new MainViewModel());
            Assert.True(settings.SaveToFile(_path));

            var engine = new InputManager();
            var web = new WebControllerDevice("racing-phone", "Racing Phone");
            System.Threading.Thread reload = null;
            Exception reloadFailure = null;
            InputManager.RegistrationFoundForTest = () =>
            {
                reload = new System.Threading.Thread(() =>
                {
                    try { settings.LoadFromFile(_path); }
                    catch (Exception e) { reloadFailure = e; }
                });
                reload.Start();
                // Long enough for the reload to finish when nothing holds it.
                reload.Join(2000);
            };
            try { engine.RegisterExternalDevice(web); }
            finally { InputManager.RegistrationFoundForTest = null; }

            Assert.NotNull(reload);
            Assert.True(reload.Join(10000), "the reload did not finish");
            Assert.Null(reloadFailure);
            var row = Assert.Single(SettingsManager.UserDevices.Items, d => d.InstanceGuid == web.InstanceGuid);
            Assert.Same(web, row.Device);
            Assert.True(row.IsOnline);
        }
    }
}
