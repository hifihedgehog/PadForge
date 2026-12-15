using System.ComponentModel;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests;

/// <summary>
/// The lock order between a load of saved MIDI mappings and the device list.
/// The device thread holds the device lock while it renames a device that came
/// back under a new identity, and the rename takes the settings lock. The load
/// read each saved descriptor under the settings lock and put it in its row
/// there. A saved descriptor that differed from the row's raised the row's
/// notices, and they read the device list. A load and a rename that met waited
/// on each other, and the window and the input loop stopped behind them. The
/// load now reads the saved descriptors under the settings lock and puts them in
/// the rows after it lets go.
/// </summary>
[Collection("SettingsManagerStatics")]
public sealed class MidiLoadLockOrderTests : IDisposable
{
    const string Saved = "Axis 0", SavedNeg = "Axis 1";

    private readonly SettingsCollection _savedSettings = SettingsManager.UserSettings;
    private readonly DeviceCollection _savedDevices = SettingsManager.UserDevices;
    private readonly List<ProfileData> _savedProfiles = SettingsManager.Profiles;
    private readonly string _savedActive = SettingsManager.ActiveProfileId;
    private readonly bool[] _savedCreated = (bool[])SettingsManager.SlotCreated.Clone();
    private readonly bool[] _savedEnabled = (bool[])SettingsManager.SlotEnabled.Clone();
    private readonly MappingSet[] _savedSets = SettingsManager.SlotMappingSets;
    private readonly List<int> _savedXbox = SettingsManager.XboxSlotOrder;
    private readonly List<int> _savedPs = SettingsManager.PlayStationSlotOrder;
    private readonly List<int> _savedExt = SettingsManager.ExtendedSlotOrder;
    private readonly List<int> _savedKbm = SettingsManager.KeyboardMouseSlotOrder;
    private readonly List<int> _savedMidi = SettingsManager.MidiSlotOrder;
    private readonly ProfileData _savedPendingDefault = SettingsManager.PendingDefaultSnapshot;
    private readonly Action _savedAfterRefresh = SettingsService.AfterMappingSetsRefreshed;

    public void Dispose()
    {
        SettingsManager.UserSettings = _savedSettings;
        SettingsManager.UserDevices = _savedDevices;
        SettingsManager.Profiles = _savedProfiles;
        SettingsManager.ActiveProfileId = _savedActive;
        Array.Copy(_savedCreated, SettingsManager.SlotCreated, _savedCreated.Length);
        Array.Copy(_savedEnabled, SettingsManager.SlotEnabled, _savedEnabled.Length);
        SettingsManager.SlotMappingSets = _savedSets;
        SettingsManager.XboxSlotOrder = _savedXbox;
        SettingsManager.PlayStationSlotOrder = _savedPs;
        SettingsManager.ExtendedSlotOrder = _savedExt;
        SettingsManager.KeyboardMouseSlotOrder = _savedKbm;
        SettingsManager.MidiSlotOrder = _savedMidi;
        SettingsManager.PendingDefaultSnapshot = _savedPendingDefault;
        SettingsService.AfterMappingSetsRefreshed = _savedAfterRefresh;
    }

    /// <summary>A MIDI slot whose CC 0 row's mapping set reads
    /// <paramref name="rowDescriptor"/> on a device, while the device's saved
    /// setting holds <see cref="Saved"/> and <see cref="SavedNeg"/>, loaded on
    /// a thread of its own as a settings load runs it. The load stops at the
    /// moment the saved descriptor reaches the row, until <see cref="Go"/>.</summary>
    sealed class MidiLoad : IDisposable
    {
        public readonly ManualResetEventSlim Loading = new(), Go = new();
        public readonly Thread Thread;
        public Exception Error;
        public string Descriptor, NegDescriptor;
        public object DeviceLock, SettingsLock;

        public MidiLoad(string rowDescriptor)
        {
            Thread = new Thread(() =>
            {
                try { Run(rowDescriptor); }
                catch (Exception ex) { Error = ex; Loading.Set(); }
            }) { IsBackground = true };
            Thread.SetApartmentState(ApartmentState.STA);
            Thread.Start();
        }

        void Run(string rowDescriptor)
        {
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.Profiles = new List<ProfileData>();
            SettingsManager.ActiveProfileId = null;
            Array.Clear(SettingsManager.SlotCreated, 0, SettingsManager.SlotCreated.Length);
            Array.Clear(SettingsManager.SlotEnabled, 0, SettingsManager.SlotEnabled.Length);
            SettingsManager.SlotCreated[0] = true;
            SettingsManager.SlotEnabled[0] = true;
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            SettingsManager.PendingDefaultSnapshot = null;
            SettingsManager.XboxSlotOrder = new List<int>();
            SettingsManager.PlayStationSlotOrder = new List<int>();
            SettingsManager.ExtendedSlotOrder = new List<int>();
            SettingsManager.KeyboardMouseSlotOrder = new List<int>();
            SettingsManager.MidiSlotOrder = new List<int> { 0 };
            DeviceLock = SettingsManager.UserDevices.SyncRoot;
            SettingsLock = SettingsManager.UserSettings.SyncRoot;

            var vm = new MainViewModel();
            vm.Pads[0].OutputType = VirtualControllerType.Midi;
            var loader = new SettingsService(vm);
            _ = new InputService(vm) { SettingsService = loader };

            var device = Guid.NewGuid();
            SettingsManager.UserDevices.Items.Add(new UserDevice { InstanceGuid = device });
            var setting = new UserSetting { InstanceGuid = device, MapTo = 0 };
            var pad = new PadSetting();
            pad.SetMidiMapping("MidiCC0", Saved);
            pad.SetMidiMapping("MidiCC0Neg", SavedNeg);
            setting.SetPadSetting(pad);
            SettingsManager.UserSettings.Items.Add(setting);
            SettingsManager.SlotMappingSets[0] = new MappingSet
            {
                Rows = new()
                {
                    new MappingRow
                    {
                        Target = "MidiCC0",
                        Sources = new() { new MappingSource { DeviceGuid = device.ToString(), Descriptor = rowDescriptor } },
                    },
                },
            };

            bool waiting = true;
            vm.Pads[0].Mappings.CollectionChanged += (_, e) =>
            {
                if (e.NewItems == null) return;
                foreach (MappingItem row in e.NewItems)
                    row.PropertyChanged += (_, n) =>
                    {
                        if (!waiting || n.PropertyName != nameof(MappingItem.SourceDescriptor)
                            || row.TargetSettingName != "MidiCC0" || row.SourceDescriptor != Saved) return;
                        waiting = false;
                        Loading.Set();
                        Go.Wait();
                    };
            };

            typeof(SettingsService).GetMethod("ApplyMidiConfigs", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(loader, new object[] { new[] { new MidiSlotConfigData { SlotIndex = 0, CcCount = 1, NoteCount = 0 } } });
            var cc0 = vm.Pads[0].Mappings.Single(m => m.TargetSettingName == "MidiCC0");
            Descriptor = cc0.SourceDescriptor;
            NegDescriptor = cc0.NegSourceDescriptor;
        }

        public void Dispose()
        {
            Go.Set();
            Thread.Join(5000);
            Loading.Dispose();
            Go.Dispose();
        }
    }

    /// <summary>The device thread's order: the device lock, then the
    /// settings lock inside it, as FindOrCreateUserDevice holds the one while
    /// MigrateUserSettingGuid takes the other.</summary>
    static readonly MethodInfo Rename = typeof(InputManager).GetMethod("MigrateUserSettingGuid",
        BindingFlags.Static | BindingFlags.NonPublic)!;

    [Theory]
    [InlineData("Axis 1")]
    [InlineData("Button 3")]
    public void TheLoad_LetsGoOfTheSettingsLock_BeforeItReadsTheDeviceList(string rowDescriptor)
    {
        using var load = new MidiLoad(rowDescriptor);
        Assert.True(load.Loading.Wait(10000), "the saved descriptor never reached its row");
        Assert.Null(load.Error);

        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var device = new Thread(() => { lock (load.DeviceLock) { held.Set(); release.Wait(); } }) { IsBackground = true };
        device.Start();
        Assert.True(held.Wait(5000));
        load.Go.Set();

        bool finishedWhileHeld = load.Thread.Join(1000);
        bool settingsFree = Monitor.TryEnter(load.SettingsLock, 0);
        if (settingsFree) Monitor.Exit(load.SettingsLock);
        release.Set();
        device.Join();

        Assert.True(load.Thread.Join(5000), "the load never finished");
        Assert.Null(load.Error);
        Assert.False(finishedWhileHeld, "the load no longer reads the device list, so this test proves nothing");
        Assert.True(settingsFree, "the load held the settings lock while it waited on the device list");
        Assert.Equal(Saved, load.Descriptor);
        Assert.Equal(SavedNeg, load.NegDescriptor);
    }

    [Theory]
    [InlineData("Axis 1")]
    [InlineData("Button 3")]
    public void TheLoad_AndADeviceRename_BothFinish(string rowDescriptor)
    {
        using var load = new MidiLoad(rowDescriptor);
        Assert.True(load.Loading.Wait(10000), "the saved descriptor never reached its row");
        Assert.Null(load.Error);

        using var held = new ManualResetEventSlim();
        Exception renameError = null;
        var device = new Thread(() =>
        {
            try
            {
                lock (load.DeviceLock)
                {
                    held.Set();
                    Rename.Invoke(null, new object[] { Guid.NewGuid(), Guid.NewGuid() });
                }
            }
            catch (Exception ex) { renameError = ex; }
        }) { IsBackground = true };
        device.Start();
        Assert.True(held.Wait(5000));
        load.Go.Set();

        Assert.True(device.Join(5000), "the rename waited on the settings lock the load held");
        Assert.True(load.Thread.Join(5000), "the load waited on the device lock the rename held");
        Assert.Null(renameError);
        Assert.Null(load.Error);
        Assert.Equal(Saved, load.Descriptor);
    }
}
