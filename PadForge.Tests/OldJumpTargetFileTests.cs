using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Serialization;
using PadForge.Common.Input;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>A layer's activator once saved a jump target (JumpToLayer).
    /// #119 retired it: Latch engages the activator's own layer, and nothing
    /// read the field after that, so it is gone. A PadForge.xml that still
    /// carries it loads with its Latch layer as it was. Loaded through the
    /// real settings load, from a file in the temp folder.</summary>
    [Collection("SettingsManagerStatics")]
    public sealed class OldJumpTargetFileTests : IDisposable
    {
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly List<ProfileData> _profiles = SettingsManager.Profiles;
        private readonly string _active = SettingsManager.ActiveProfileId;
        private readonly ProfileData _pendingDefault = SettingsManager.PendingDefaultSnapshot;
        private readonly bool[] _created = SettingsManager.SlotCreated;
        private readonly bool[] _enabled = SettingsManager.SlotEnabled;
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        private string _file;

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
            if (_file != null)
                try { File.Delete(_file); } catch { }
        }

        [Fact]
        public void AFileWithAJumpTarget_LoadsItsLatchLayer()
        {
            var sets = new MappingSet[InputManager.MaxPads];
            for (int i = 0; i < sets.Length; i++) sets[i] = new MappingSet();
            sets[0].ShiftActivators.Add(new ShiftActivator
            {
                Descriptor = "Button 3",
                Mode = "Custom",
                LayerMask = "Shift1",
                LayerName = "Pit Stop",
            });
            sets[0].Rows.Add(new MappingRow
            {
                Target = "ButtonA",
                LayerMask = "Shift1",
                Sources = new List<MappingSource> { new() { Descriptor = "Button 1" } },
            });
            var app = new AppSettingsData { SlotCreated = new bool[InputManager.MaxPads] };
            app.SlotCreated[0] = true;

            var written = new StringWriter();
            new XmlSerializer(typeof(SettingsFileData)).Serialize(written,
                new SettingsFileData { AppSettings = app, SlotMappingSets = sets });
            // The attribute as a build before its removal wrote it.
            string xml = written.ToString().Replace("<ShiftActivator ", "<ShiftActivator JumpToLayer=\"Layer_42_1\" ");
            Assert.Contains("JumpToLayer=\"Layer_42_1\"", xml, StringComparison.Ordinal);
            // A StringWriter names UTF-16, and the file is written as UTF-8.
            xml = xml.Replace("encoding=\"utf-16\"", "encoding=\"utf-8\"");
            _file = Path.Combine(Path.GetTempPath(), "PadForgeOldJumpTarget_" + Guid.NewGuid().ToString("N") + ".xml");
            File.WriteAllText(_file, xml);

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

            settings.LoadFromFile(_file);

            var act = Assert.Single(SettingsManager.SlotMappingSets[0].ShiftActivators);
            Assert.Equal("Custom", act.Mode);
            Assert.Equal("Shift1", act.LayerMask);
            Assert.Equal("Pit Stop", act.LayerName);
            Assert.Equal("Button 3", act.Descriptor);
            Assert.Contains(SettingsManager.SlotMappingSets[0].Rows, r => r.LayerMask == "Shift1" && r.Target == "ButtonA");
            GC.KeepAlive(vm);
        }
    }
}
