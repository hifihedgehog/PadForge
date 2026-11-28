using System;
using System.Collections.Generic;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// A paused device that the configuration comes to name through a re-key
    /// is read again with the window in the tray: a source re-keyed onto it
    /// (the remap after Step 1 took a device under a new guid, or a profile's
    /// load) from the next pass, or in the same pass at the late check, and
    /// a device Step 1 adopts under a guid the sources already name, from the
    /// next pass.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class ReadGateInPlaceRemapTests : IDisposable
    {
        private static readonly Guid Keyboard = new("3a000000-0000-4000-8000-0000000000a3");
        private static readonly Guid Gone = new("3b000000-0000-4000-8000-0000000000b3");
        private static readonly Guid Product = new("3c000000-0000-4000-8000-0000000000c3");

        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly bool[] _created = SettingsManager.SlotCreated;
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        private readonly PadForge.Services.GlobalMacroData[] _globals = SettingsManager.GlobalMacros;
        private readonly Action<UserDevice[], int, InputManager.AutomationPassRun> _automation = InputManager.AutomationPass;

        private InputManager _im;
        private UserDevice _row;
        private WebControllerDevice _pad;
        private Action _read;

        public void Dispose()
        {
            InputManager.ForgetPlanNames();
            lock (InputManager.PendingDeviceGuidMigrationsLock)
                InputManager.PendingDeviceGuidMigrations.Clear();
            SettingsManager.UserDevices = _devices;
            SettingsManager.UserSettings = _settings;
            SettingsManager.SlotCreated = _created;
            SettingsManager.SlotMappingSets = _sets;
            SettingsManager.GlobalMacros = _globals;
            InputManager.AutomationPass = _automation;
            InputManager.ReadPauseFamilyForTest = null;
        }

        /// <summary>An engine with the window in the tray, one keyboard row
        /// under <paramref name="rowGuid"/>, and a slot row whose source names
        /// <see cref="Gone"/>, read until the keyboard is paused.</summary>
        private void Arrange(Guid rowGuid)
        {
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            SettingsManager.GlobalMacros = null;
            InputManager.AutomationPass = null;
            // A web pad standing in for a keyboard, a kind whose reads pause.
            InputManager.ReadPauseFamilyForTest = _ => 1;
            _im = new InputManager { ReadGateScanInline = true, QuietCountForTest = null };
            _im.ReportWindowShown(false);
            _im.ReportRemoteLinkShared(Array.Empty<Guid>());
            _im.ReportProgramReaders(0);
            _pad = new WebControllerDevice(rowGuid.ToString(), "Gate probe") { HasRumble = false };
            _pad.SetConnected(true);
            _row = new UserDevice
            {
                InstanceGuid = rowGuid, ProductGuid = Product, Device = _pad, IsOnline = true,
                CapType = InputDeviceType.Keyboard, VendorId = 0x1234, ProdId = 0x5678,
            };
            SettingsManager.UserDevices.Items.Add(_row);
            SettingsManager.SlotMappingSets[1] = new MappingSet();
            SettingsManager.SlotMappingSets[1].Rows.Add(new MappingRow
            {
                Target = "ButtonA", Sources = { new MappingSource { DeviceGuid = Gone.ToString(), Descriptor = "Button 0" } },
            });
            _read = (Action)Delegate.CreateDelegate(typeof(Action), _im,
                typeof(InputManager).GetMethod("UpdateInputStates", BindingFlags.NonPublic | BindingFlags.Instance));
            for (int pass = 0; pass < 3; pass++) { _pad.UpdateButton(0, pass % 2 == 0); _read(); }
            Assert.Null(_row.InputState);
            Assert.Equal(1, _im.ReadsPausedCount);
        }

        private static void RemapGoneTo(Guid to)
            => InputService.RemapDeviceGuidsInSlotMappingSets(new Dictionary<string, string>
            {
                [Gone.ToString()] = to.ToString(),
            });

        [Fact]
        public void ADeviceASourceComesToNameInPlace_IsReadOnTheNextPass()
        {
            Arrange(Keyboard);
            RemapGoneTo(Keyboard);
            _pad.UpdateButton(0, true);
            _read();
            Assert.NotNull(_row.InputState);
            Assert.True(_row.InputState.Buttons[0]);
        }

        [Fact]
        public void ADeviceASourceComesToNameAfterStep2_IsReadAtTheLateCheck()
        {
            Arrange(Keyboard);
            _pad.UpdateButton(0, true);
            _read();
            Assert.Null(_row.InputState);
            RemapGoneTo(Keyboard);
            typeof(InputManager).GetMethod("CheckReadGateLate", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(_im, null);
            Assert.NotNull(_row.InputState);
            Assert.True(_row.InputState.Buttons[0]);
        }

        /// <summary>A paused keyboard leaves and comes back between two passes
        /// under the guid the slot's source names, and Step 1 hands it its old
        /// row: by its product, or by the path guid it was saved under. The
        /// online count and the device list are as they were, so only the
        /// re-key tells the gate.</summary>
        [Theory]
        [InlineData("product")]
        [InlineData("path")]
        public void ADeviceAdoptedUnderAGuidTheSourcesName_IsReadOnTheNextPass(string how)
        {
            var old = new Guid("3d000000-0000-4000-8000-0000000000d3");
            Arrange(old);
            _row.IsOnline = false;
            var adopted = how == "product"
                ? _im.FindOrCreateUserDevice(Gone, Product)
                : _im.FindOrCreateUserDevice(Gone, Guid.Empty, pathGuid: old);
            Assert.Same(_row, adopted);
            Assert.Equal(Gone, _row.InstanceGuid);
            _row.IsOnline = true;
            _pad.UpdateButton(0, true);
            _read();
            Assert.NotNull(_row.InputState);
            Assert.True(_row.InputState.Buttons[0]);
        }

        /// <summary>The drain of Step 1's re-keys moves the names counter
        /// twice for one queued pair: through the remap of the slots' sources,
        /// and again after its last write, the macros and pad settings, so a
        /// pass that read the key between the two still sees the move.</summary>
        [Fact]
        public void TheRekeyDrain_MovesTheNamesAfterItsLastWrite()
        {
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            SettingsManager.GlobalMacros = null;
            InputManager.ForgetPlanNames();
            var input = new InputService(new PadForge.ViewModels.MainViewModel());
            lock (InputManager.PendingDeviceGuidMigrationsLock)
                InputManager.PendingDeviceGuidMigrations.Add((Gone, Keyboard));
            int before = InputManager.NamesWrittenForTest;
            input.UpdatePadDeviceInfo();
            Assert.Equal(before + 2, InputManager.NamesWrittenForTest);
        }
    }
}
