using System;
using System.Linq;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine.Data;
using PadForge.Resources.Strings;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>Keep the Game's Color (#629) on Home: the Lighting icon of a
    /// controller's card.</summary>
    [Collection("SettingsManagerStatics")]
    public sealed class GameColorHoldHomeTests : IDisposable
    {
        private const int Slot = 3;
        private const ushort DualSense = 0x0CE6, DualShock4 = 0x09CC;
        private static readonly Guid Pad = new("00000000-0000-0000-0000-0000006290a1");
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly string _wire = SettingsManager.GetWireStamp(Slot);

        public void Dispose()
        {
            SettingsManager.StampNintendoWire(Slot, _wire);
            SettingsManager.UserDevices = _devices;
            SettingsManager.UserSettings = _settings;
        }

        /// <summary>The Lighting icon of the card of a controller with this
        /// preset and one pad on it.</summary>
        private static SlotStageInfo Lighting(string profile, ushort product, Action<DeviceSlotConfig> set)
        {
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            var pad = new UserDevice { InstanceGuid = Pad, VendorId = 0x054C, ProdId = product, IsOnline = true, IsEnabled = true };
            SettingsManager.UserDevices.Items.Add(pad);
            SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = Pad, MapTo = Slot });

            var controller = new PadViewModel(Slot) { ProfileId = profile };
            set(controller.GetOrCreateDeviceConfig(Pad));
            var card = new SlotSummary(Slot);
            using var service = new InputService(new MainViewModel());
            typeof(InputService).GetMethod("RefreshSlotStageLedger", BindingFlags.NonPublic | BindingFlags.Instance)
                .Invoke(service, new object[] { card, controller, new[] { pad } });
            return card.StageLedger.Single(s => s.Kind == "Lighting");
        }

        /// <summary>The icon turns ember for a length somebody chose, and its
        /// tooltip names it.</summary>
        [Theory]
        [InlineData(DualSense)]
        [InlineData(DualShock4)]
        public void AChosenLength_LightsTheIcon_AndIsNamedInItsTooltip(ushort product)
        {
            var icon = Lighting("dualsense", product, c => c.GameColorHoldSeconds = GameColorHold.UntilGameCloses);
            Assert.True(icon.IsHot, "the icon is ember");
            string label = GameColorHoldChoice.All.Single(c => c.Seconds == GameColorHold.UntilGameCloses).Label;
            Assert.Equal(string.Format(Strings.Instance.Home_Stage_On_Format, Strings.Instance.Pad_Lighting_GameColorHold, label),
                Assert.Single(icon.SummaryLines).Tokens);
        }

        /// <summary>The icon stays as it is where nobody chose a length, and
        /// where the length does not count: on a virtual controller whose
        /// color reaches no pad, and under lighting of the pad's own, which
        /// the tooltip then names alone.</summary>
        [Fact]
        public void ALengthThatDoesNotCount_IsNotOnTheIcon()
        {
            Assert.False(Lighting("dualsense", DualSense, _ => { }).IsHot, "the default length");
            Assert.False(Lighting("dualshock-4-v2", DualSense, c => c.GameColorHoldSeconds = 3600).IsHot, "a virtual DualShock 4");
            var rainbow = Lighting("dualsense", DualSense, c =>
            {
                c.LightbarMode = LightbarMode.Rainbow;
                c.GameColorHoldSeconds = 3600;
            });
            Assert.Equal(MacroAction.LightbarModeDisplayName(LightbarMode.Rainbow), Assert.Single(rainbow.SummaryLines).Tokens);
        }
    }
}
