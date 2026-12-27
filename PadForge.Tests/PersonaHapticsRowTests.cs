using System.IO;
using System.Linq;
using System.Xml.Linq;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The Play DualSense Haptics on This Controller switch and its
    /// gain show on every pad that plays haptic tones, a Flydigi Apex 6 Pro
    /// included, the gain while the switch is on. #586 hid the high-tone
    /// filter on a pad that plays samples, since it has no pitch to filter,
    /// and the switch sat in the same panel, so an Apex 6 Pro could never turn
    /// on the persona haptic track its grips play. The switch goes through the
    /// page's own property, since a 2026 Steam Controller plays the track
    /// unless told not to and every other pad only when told to.</summary>
    public class PersonaHapticsRowTests
    {
        private static XDocument Page() => XDocument.Load(AuditDelta20260823Tests.FindRepoFile(
            Path.Combine("PadForge.App", "Views", "PadPage.xaml")));

        private static string[] Gates(XElement element) => element.Ancestors()
            .Select(a => (string)a.Attribute("Visibility") ?? string.Empty)
            .Where(v => v.Length > 0)
            .ToArray();

        /// <summary>The slider or the switch of one setting.</summary>
        private static XElement Control(XDocument page, string setting) => page.Descendants()
            .Single(e => e.Name.LocalName is "Slider" or "CheckBox"
                && ((string)(e.Attribute("Value") ?? e.Attribute("IsChecked")) ?? string.Empty).Contains("DeviceConfig." + setting + ","));

        [Fact]
        public void ThePersonaSwitchAndItsGain_ShowWhereverTheDevicePlaysHapticTones()
        {
            var page = Page();
            var toggle = page.Descendants().Single(e => e.Name.LocalName == "CheckBox"
                && ((string)e.Attribute("IsChecked") ?? string.Empty).Contains("{Binding SelectedDevicePlaysHaptics,"));
            var gain = Control(page, "AudioPersonaHapticsGain");
            foreach (var element in new[] { toggle, gain })
            {
                var gates = Gates(element);
                Assert.DoesNotContain(gates, g => g.Contains("SelectedDeviceHasToneFilter"));
                Assert.Contains(gates, g => g.Contains("SelectedDeviceHasHapticTones"));
            }
            Assert.Contains(Gates(gain), g => g.Contains("SelectedDevicePlaysHaptics"));
        }

        /// <summary>What is set for grips that play samples shows on a 2026
        /// Steam Controller alone, and the haptics' cutoff only while they
        /// play.</summary>
        [Theory]
        [InlineData("AudioHapticsTopHz", true)]
        [InlineData("AudioTritonLowPassHz", false)]
        [InlineData("SteadyGripRumble", false)]
        [InlineData("GripTriggerStrength", false)]
        public void WhatIsSetForTheGrips_ShowsOnThatPadAlone(string setting, bool whileTheyPlay)
        {
            var gates = Gates(Control(Page(), setting));
            Assert.Contains(gates, g => g.Contains("SelectedDeviceHasSampledGrips"));
            Assert.Equal(whileTheyPlay, gates.Any(g => g.Contains("SelectedDevicePlaysHaptics")));
        }

        /// <summary>A slider that ends short of its setting hides a part of
        /// it, and one that goes past it jumps back.</summary>
        [Theory]
        [InlineData("AudioHapticsTopHz")]
        [InlineData("AudioTritonLowPassHz")]
        [InlineData("GripTriggerStrength")]
        public void ASlidersEnds_AreItsSettings(string setting)
        {
            var slider = Control(Page(), setting);
            var property = typeof(DeviceSlotConfig).GetProperty(setting)!;
            var config = new DeviceSlotConfig();
            property.SetValue(config, int.MinValue);
            Assert.Equal((int)slider.Attribute("Minimum"), property.GetValue(config));
            property.SetValue(config, int.MaxValue);
            Assert.Equal((int)slider.Attribute("Maximum"), property.GetValue(config));
        }

        [Fact]
        public void TheToneFilter_StillHidesOnAPadThatPlaysSamples()
        {
            var filter = Page().Descendants().Single(e => e.Name.LocalName == "ComboBox"
                && ((string)e.Attribute("SelectedValue") ?? string.Empty).Contains("DeviceConfig.AudioToneFilterMode"));
            Assert.Contains(Gates(filter), g => g.Contains("SelectedDeviceHasToneFilter"));
        }
    }
}
