using System;
using System.Globalization;
using System.Windows.Threading;
using PadForge.Common.Input;
using PadForge.Engine.Data;
using PadForge.Resources.Strings;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The merged rows and the touchpad overlay are named by PadForge, not by
    /// a device, so their names come from the string table and follow the UI
    /// language. Whatever name a row was created with, which for some of
    /// them is an English one from the engine,
    /// <see cref="InputService.LocalizedDeviceName"/> is where the mapping
    /// list and the recording status get the name for the language in use.
    ///
    /// <para>"All Consumer Controls (Merged)" was added to the engine and
    /// never to that switch, so it stayed English in all ten languages beside
    /// three siblings that were translated.</para>
    /// </summary>
    public class MergedRowNameTests
    {
        [Fact]
        public void EveryMergedRowAndTheOverlay_TakesItsNameFromTheStringTable()
        {
            var s = Strings.Instance;
            Assert.Equal(s.Devices_AllKeyboardsMerged, NameFor("aggregate://keyboards"));
            Assert.Equal(s.Devices_AllMiceMerged, NameFor("aggregate://mice"));
            Assert.Equal(s.Devices_AllTouchpadsMerged, NameFor("aggregate://touchpads"));
            Assert.Equal(s.Devices_AllConsumerControlsMerged, NameFor("aggregate://consumercontrols"));
            Assert.Equal(s.Dashboard_TouchpadOverlay, NameFor("overlay://touchpad"));
        }

        /// <summary>The Twitch Chat and Game Telemetry rows are PadForge's
        /// own too. Each has the name of its tile on Extras.</summary>
        [Theory]
        [InlineData("twitch://chat", nameof(Strings.Dashboard_TwitchChat))]
        [InlineData("telemetry://game", nameof(Strings.Dashboard_GameTelemetry))]
        public void ARowWithATileOnExtras_HasTheTilesName(string devicePath, string tile)
        {
            Assert.Equal(Strings.Get(tile), NameFor(devicePath));
        }

        /// <summary>A name the user gave one of the two stands.</summary>
        [Theory]
        [InlineData("twitch://chat")]
        [InlineData("telemetry://game")]
        public void ANameTheUserGave_Stands(string devicePath)
        {
            var ud = new UserDevice { DevicePath = devicePath, InstanceName = EngineName, DisplayName = "My stream" };
            Assert.Equal("My stream", InputService.LocalizedDeviceName(ud));
        }

        /// <summary>A real device keeps the name it reported. Without this the
        /// test above would pass against a method that ignored the path.</summary>
        [Fact]
        public void ARealDevice_KeepsItsOwnName()
        {
            Assert.Equal(EngineName, NameFor(@"\\?\hid#vid_046d&pid_c33f"));
        }

        // What the engine calls the row, and deliberately not any string the
        // table holds, so an arm that fell through to it is caught.
        private const string EngineName = "engine-side name";

        private static string NameFor(string devicePath)
        {
            var ud = new UserDevice { DevicePath = devicePath, InstanceName = EngineName };
            return InputService.LocalizedDeviceName(ud);
        }
    }

    /// <summary>A change of language names PadForge's own rows on the Devices
    /// page again at once, a row that is offline included.</summary>
    [Collection("CultureSwitching")]
    public sealed class MergedRowNameLanguageTests : IDisposable
    {
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;

        public void Dispose()
        {
            SettingsManager.UserDevices = _devices;
            SettingsManager.UserSettings = _settings;
        }

        [Theory]
        [InlineData("aggregate://keyboards", "All Keyboards (Merged)", nameof(Strings.Devices_AllKeyboardsMerged))]
        [InlineData("twitch://chat", "Twitch Chat", nameof(Strings.Dashboard_TwitchChat))]
        [InlineData("telemetry://game", "Game Telemetry", nameof(Strings.Dashboard_GameTelemetry))]
        public void ALanguageChange_NamesTheRowAgain(string devicePath, string english, string key)
        {
            var ud = Row(devicePath, english);
            InEnglishThenGerman(ud,
                name => Assert.Equal(english, name),
                name =>
                {
                    Assert.NotEqual(english, name);
                    Assert.Equal(Strings.Get(key), name);
                });
        }

        /// <summary>A row the user named keeps that name.</summary>
        [Theory]
        [InlineData("twitch://chat", "Twitch Chat")]
        [InlineData("telemetry://game", "Game Telemetry")]
        public void ALanguageChange_LeavesANameTheUserGave(string devicePath, string english)
        {
            var ud = Row(devicePath, english);
            ud.DisplayName = "My stream";
            InEnglishThenGerman(ud, name => Assert.Equal("My stream", name), name => Assert.Equal("My stream", name));
        }

        /// <summary>Every other list that names a device says what the Devices
        /// page says, in the language in use and with the name the user gave:
        /// Pick Devices, a Copy From row, a macro's device picker and the
        /// device of a macro's trigger input.</summary>
        [Theory]
        [InlineData("aggregate://mice", "All Mice (Merged)", "")]
        [InlineData("twitch://chat", "Twitch Chat", "")]
        [InlineData(@"\\?\hid#vid_054c&pid_0ce6", "DualSense Wireless Controller", "Blue pad")]
        public void TheOtherListsNameADeviceAsTheDevicesPageDoes(string devicePath, string english, string given)
        {
            var ud = Row(devicePath, english);
            ud.DisplayName = given;
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices.Items.Add(ud);
            SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = ud.InstanceGuid, MapTo = 0 });
            var before = CultureInfo.CurrentUICulture;
            try
            {
                Change("de");
                string name = InputService.LocalizedDeviceName(ud);
                Assert.NotEqual(english, name);
                Assert.Equal((ud.InstanceGuid, name), Assert.Single(PadForge.Views.PickDevicesDialog.DevicesNow()));
                Assert.Equal(name, PadForge.MainWindow.CopyFromDeviceName(ud.InstanceGuid));
                Assert.Equal(new PadForge.Views.PadPage.AxisPickerDevice(ud.InstanceGuid, name),
                    Assert.Single(PadForge.Views.PadPage.DevicesOfSlot(0)));
                Assert.Equal(name, new MacroItem.TriggerInputEntry { DeviceGuid = ud.InstanceGuid }.DeviceLabel);
            }
            finally { Strings.ChangeCulture(before); }
        }

        /// <summary>The name the Devices page shows for the one row there is,
        /// in English and after the change to German.</summary>
        private static void InEnglishThenGerman(UserDevice ud, Action<string> english, Action<string> german)
        {
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices.Items.Add(ud);
            var vm = new MainViewModel();
            var input = new InputService(vm);
            var before = CultureInfo.CurrentUICulture;
            try
            {
                Change("en");
                english(Assert.Single(vm.Devices.Devices).DeviceName);
                Change("de");
                german(Assert.Single(vm.Devices.Devices).DeviceName);
            }
            finally
            {
                Strings.ChangeCulture(before);
                GC.KeepAlive(input);
            }
        }

        // The device carries its English name, and so does PadForge.xml.
        private static UserDevice Row(string devicePath, string english)
            => new() { InstanceGuid = Guid.NewGuid(), DevicePath = devicePath, InstanceName = english, ProductName = english };

        // The service names the rows on the dispatcher's next turn.
        private static void Change(string language)
        {
            Strings.ChangeCulture(CultureInfo.GetCultureInfo(language));
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
    }
}
