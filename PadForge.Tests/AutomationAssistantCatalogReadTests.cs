using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Search;
using PadForge.Services.Automation;
using PadForge.ViewModels;
using Xunit;
using Strings = PadForge.Resources.Strings.Strings;

namespace PadForge.Tests
{
    /// <summary>
    /// The catalog's read and find on the real pages (#600): another
    /// device's panel read whole while it shows, a picker's value and
    /// choices in the words the page shows, a device named by its product as
    /// list_devices names it, and a name the user gave a device that no
    /// find's match spells out.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class AutomationAssistantCatalogReadTests
    {
        /// <summary>A device the user named, with its row on the Devices
        /// page as the window makes it (the row's name is the user's).</summary>
        private static (UserDevice Device, DeviceRowViewModel Row) Named(AutomationAssistantCatalogTests.Pages p)
        {
            var ud = new UserDevice { InstanceGuid = Guid.NewGuid(), ProductName = "Wireless Gamepad", DisplayName = "Zelda Wand", IsOnline = true };
            ud.LoadCapabilities(2, 4, 0, InputDeviceType.Gamepad);
            lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(ud);
            var row = new DeviceRowViewModel { DeviceName = "Zelda Wand", ProductName = "Wireless Gamepad", InstanceGuid = ud.InstanceGuid, IsHidHideAvailable = true };
            p.Vm.Devices.Devices.Add(row);
            AutomationReadScrub.ForgetForTest();
            return (ud, row);
        }

        /// <summary>Read of another device's panel reads every child while
        /// that device shows: a switch's value is that device's, as its
        /// words say, never the device the page shows after.</summary>
        [Fact]
        public void AnotherDevicesRead_ReadsEachChildWhileThatDeviceShows()
        {
            AutomationAssistantCatalogTests.WithPages(p =>
            {
                var shown = p.Vm.Devices.SelectedDevice;
                shown.HidHideEnabled = false;
                var other = new DeviceRowViewModel { DeviceName = "Other Pad", InstanceGuid = Guid.NewGuid(), IsHidHideAvailable = true, HidHideEnabled = true };
                p.Vm.Devices.Devices.Add(other);
                var hide = p.Service.Index.First(e => e.Page == SearchPage.Devices && e.Kind == SearchKind.Setting
                                                      && e.Value?.Path != null && e.Value.Path.EndsWith(nameof(DeviceRowViewModel.HidHideEnabled), StringComparison.Ordinal));
                var read = p.Catalog.Read("device/" + AutomationDevices.IdOf(other.InstanceGuid));
                Assert.Same(shown, p.Vm.Devices.SelectedDevice);
                var child = read.Children.FirstOrDefault(c => c.Id.StartsWith(p.Service.IdOf(hide), StringComparison.Ordinal));
                Assert.True(child != null, "no HidHide child among " + string.Join(", ", read.Children.Select(c => c.Id)));
                Assert.True(child.Value.Value.GetBoolean(), "the child's value is the shown device's");
                foreach (var c in read.Children.Where(c => c.Takes == "switch" && c.Value != null))
                    Assert.Equal(c.Value.Value.GetBoolean() ? Strings.Instance.Common_On : Strings.Instance.Common_Off, c.ValueText);
            });
        }

        /// <summary>A DualSense on the first controller, picked under Driven
        /// by, so the page shows the groups that device has.</summary>
        private static void DriveByADualSense(AutomationAssistantCatalogTests.Pages p)
        {
            var ud = new UserDevice
            {
                InstanceGuid = Guid.NewGuid(), ProductName = "DualSense Wireless Controller", VendorId = 0x054C, ProdId = 0x0CE6,
                DevicePath = @"\\?\HID#VID_054C&PID_0CE6", IsOnline = true, HasGyro = true, HasAccel = true,
            };
            ud.LoadCapabilities(6, 15, 1, InputDeviceType.Gamepad);
            lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(ud);
            var mapped = new PadViewModel.MappedDeviceInfo { Name = ud.ProductName, InstanceGuid = ud.InstanceGuid, IsOnline = true };
            p.Vm.Pads[0].MappedDevices.Add(mapped);
            p.Vm.Pads[0].SelectedMappedDevice = mapped;
        }

        /// <summary>The settings of the pickers whose items hold a panel:
        /// both Adaptive Triggers effects and Crossfeed.</summary>
        private static List<string> PanelPickers(AutomationAssistantCatalogTests.Pages p)
            => new[] { "DeviceConfig.LeftTriggerMode", "DeviceConfig.RightTriggerMode", "DeviceConfig.AudioCrossfeedLevel" }
                .Select(path => p.Service.IdOf(p.Service.Index.Single(e => e.Page == SearchPage.Pad && e.Kind == SearchKind.Setting && e.Value?.Path == path)))
                .ToList();

        /// <summary>Each picker the pages show reads as a choice of its own
        /// list, in the language of the moment, and no choice of any is a
        /// type's name. The pickers whose items hold a panel are among
        /// them.</summary>
        [Fact]
        public void APickersValue_IsOneOfItsChoices_AfterTheLanguageChanged()
        {
            AutomationAssistantCatalogTests.WithPages(p =>
            {
                DriveByADualSense(p);
                var config = p.Vm.Pads[0].DeviceConfig;
                config.LeftTriggerMode = AdaptiveTriggerMode.Feedback;
                config.RightTriggerMode = AdaptiveTriggerMode.Weapon;
                config.AudioCrossfeedLevel = 1;
                Dictionary<string, AssistantPlace> Pickers() => p.Catalog.All()
                    .Where(s => s.Takes == "choice" && s.Choices != null && !string.IsNullOrEmpty(s.ValueText))
                    .GroupBy(s => s.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
                static List<string> Wrong(Dictionary<string, AssistantPlace> pickers)
                    => pickers.Values.Where(s => !s.Choices.Contains(s.ValueText)
                            || s.Choices.Any(c => c.StartsWith("System.", StringComparison.Ordinal) || c.StartsWith("PadForge.", StringComparison.Ordinal)))
                        .Select(s => s.Id + ": " + s.ValueText + " of " + string.Join(" | ", s.Choices)).ToList();
                var before = CultureInfo.CurrentUICulture;
                try
                {
                    Strings.ChangeCulture(CultureInfo.GetCultureInfo("en"));
                    PageRenderDump.Settle(p.Pad.Dispatcher);
                    var english = Pickers();
                    Assert.True(english.Count > 10, "only " + english.Count + " pickers");
                    void HoldsThePanelPickers(Dictionary<string, AssistantPlace> pickers) => Assert.All(PanelPickers(p),
                        id => Assert.Contains(pickers.Keys, k => k.StartsWith(id + "@", StringComparison.Ordinal)));
                    HoldsThePanelPickers(english);
                    var wrong = Wrong(english);
                    Assert.True(wrong.Count == 0, string.Join("; ", wrong));

                    Strings.ChangeCulture(CultureInfo.GetCultureInfo("de"));
                    PageRenderDump.Settle(p.Pad.Dispatcher);
                    var german = Pickers();
                    // The control: WPF's own Text of a box is still the English
                    // one, and values did change their words.
                    var boxes = new FrameworkElement[] { p.Pad, p.Settings, p.Extras }
                        .SelectMany(SearchLocator.LogicalDescendants).OfType<ComboBox>().ToList();
                    Assert.Contains(boxes, b => b.Text != SearchLocator.PickedText(b));
                    Assert.Contains(english, s => german.TryGetValue(s.Key, out var now) && now.ValueText != s.Value.ValueText);

                    HoldsThePanelPickers(german);
                    wrong = Wrong(german);
                    Assert.True(wrong.Count == 0, string.Join("; ", wrong));
                }
                finally
                {
                    Strings.ChangeCulture(before);
                }
            });
        }

        /// <summary>A picker whose items hold a panel is set by a choice's
        /// name, as read gives it, and reads it back.</summary>
        [Fact]
        public void APickerOfPanels_IsSetByAChoicesName()
        {
            AutomationAssistantCatalogTests.WithPages(p =>
            {
                DriveByADualSense(p);
                foreach (string id in PanelPickers(p))
                {
                    var place = p.Catalog.Read(id).Place;
                    // A name says which choice only when no other has it.
                    Assert.Equal(place.Choices.Distinct().Count(), place.Choices.Count);
                    string name = place.Choices[3];
                    Assert.NotEqual(name, place.ValueText);
                    Assert.Equal(name, p.Catalog.Set(place.Id, JsonSerializer.SerializeToElement(name)).ValueText);
                    Assert.Equal(name, p.Catalog.Read(id).Place.ValueText);
                }
                var config = p.Vm.Pads[0].DeviceConfig;
                Assert.Equal((AdaptiveTriggerMode.Vibration, AdaptiveTriggerMode.Vibration, 3),
                    (config.LeftTriggerMode, config.RightTriggerMode, config.AudioCrossfeedLevel));
            });
        }

        /// <summary>A row whose picker sits deeper in it than its label has no
        /// value in the index. While the page shows it, it reads as its own
        /// picker does: the picked item's words of the moment, one of the
        /// choices.</summary>
        [Fact]
        public void ARowReadByItsOwnPicker_GivesThePickedItemsWordsOfTheMoment()
        {
            AutomationAssistantCatalogTests.WithPages(p =>
            {
                DriveByADualSense(p);
                var pad = p.Vm.Pads[0];
                string device = pad.SelectedMappedDevice.InstanceGuid.ToString("D");
                var picked = new InputChoice { Descriptor = "Button 1", DisplayName = "one", DeviceGuid = device, DeviceLabel = "Pad" };
                pad.SlotAvailableInputs.Add(new InputChoice { Descriptor = "Button 0", DisplayName = "other", DeviceGuid = device, DeviceLabel = "Pad" });
                pad.SlotAvailableInputs.Add(picked);
                pad.GyroAimEngageSelectedInput = picked;
                var entry = p.Service.Index.Single(e => e.Page == SearchPage.Pad && e.Kind == SearchKind.Setting && e.Label?.Key == "Settings_GyroAimEngageButton");
                Assert.Null(entry.Value);

                var window = new Window
                {
                    Content = p.Pad, Width = 1456, Height = 985, Left = -10000, Top = -10000,
                    ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None,
                };
                var card = (PadForge.Controls.FoldCard)p.Pad.FindName("GyroEngageCard");
                bool wasOpen = card.IsExpanded;
                try
                {
                    window.Show();
                    p.Pad.OpenSection(PadViewModel.MotionSection);
                    card.IsExpanded = true;
                    window.UpdateLayout();
                    PageRenderDump.Settle(window.Dispatcher);
                    var box = SearchLocator.LogicalDescendants(p.Pad).OfType<ComboBox>().Single(b =>
                        BindingOperations.GetBinding(b, Selector.SelectedItemProperty)?.Path?.Path == nameof(PadViewModel.GyroAimEngageSelectedInput));
                    Assert.True(box.IsVisible);
                    Assert.Same(picked, box.SelectedItem);

                    picked.DisplayName = "eins";
                    // The control: WPF's own Text has the words of the pick.
                    Assert.Equal("one", box.Text);
                    var place = p.Catalog.Read(p.Service.IdOf(entry)).Place;
                    Assert.Equal("choice", place.Takes);
                    Assert.Equal(new[] { "other", "eins" }, place.Choices);
                    Assert.Equal("eins", place.ValueText);
                }
                finally
                {
                    card.IsExpanded = wasOpen;
                    window.Close();
                }
            });
        }

        /// <summary>find and read name a device as list_devices does, by
        /// its product, so one device comes back under one name.</summary>
        [Fact]
        public void ADevice_IsNamedByItsProduct_AsListDevicesNamesIt()
        {
            AutomationAssistantCatalogTests.WithPages(p =>
            {
                var (ud, _) = Named(p);
                string id = "device/" + AutomationDevices.IdOf(ud.InstanceGuid);
                var found = p.Catalog.Find(null, "device", 100).Places.Single(d => d.Id == id);
                Assert.Equal(AssistantTools.DeviceName(ud), found.Name);
                Assert.Equal(AssistantTools.DeviceName(ud), p.Catalog.Read(id).Place.Name);
            });
        }

        /// <summary>A find matches no words of a name the user gave a
        /// device, whose read comes back scrubbed: a fragment of it finds
        /// neither the device nor the Devices page's entries while the
        /// device shows there. Its product's words still find it.</summary>
        [Fact]
        public void AFind_NeverMatchesANameTheUserGaveADevice()
        {
            AutomationAssistantCatalogTests.WithPages(p =>
            {
                var (ud, row) = Named(p);
                p.Vm.Devices.SelectedDevice = row;
                Assert.Empty(p.Catalog.Find("Zeld", "device", 100).Places);
                var any = p.Catalog.Find("Zeld", null, 100).Places;
                Assert.True(any.Count == 0, "found " + string.Join(", ", any.Select(a => a.Id)));
                Assert.Contains(p.Catalog.Find("Wireless", "device", 100).Places, d => d.Id == "device/" + AutomationDevices.IdOf(ud.InstanceGuid));
            });
        }
    }
}
