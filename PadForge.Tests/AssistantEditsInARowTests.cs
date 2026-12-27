using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Models2D;
using PadForge.Services;
using PadForge.Services.Automation;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// A row changed on the page or by an assistant reaches the stored rows
    /// with the page's next tick, up to a quarter of a second later. A call
    /// that comes sooner finds the change there all the same.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class AssistantEditsInARowTests : IDisposable
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        private readonly bool _created = SettingsManager.SlotCreated[0];
        private readonly Action _afterRefresh = SettingsService.AfterMappingSetsRefreshed;
        private readonly MainViewModel _vm = new();
        private VirtualControllerType _type;

        public void Dispose()
        {
            SettingsManager.SlotOrders.Remove(0, _type);
            (SettingsManager.UserDevices, SettingsManager.UserSettings, SettingsManager.SlotMappingSets) = (_devices, _settings, _sets);
            SettingsManager.SlotCreated[0] = _created;
            SettingsService.AfterMappingSetsRefreshed = _afterRefresh;
            SettingsManager.StampNintendoWire(0, null);
        }

        /// <summary>The assistant's calls on a controller of a type and
        /// preset, a gamepad mapped to it as an assignment maps it. Its page
        /// is wired as the window wires it, and no tick runs.</summary>
        private (IAssistantApp App, int Number) On(VirtualControllerType type, string preset)
        {
            _type = type;
            SettingsManager.StampNintendoWire(0, null);
            var pad = _vm.Pads[0];
            pad.OutputType = type;
            pad.ProfileId = preset;
            SettingsManager.StampNintendoWire(0, preset);
            var service = new SettingsService(_vm);
            pad.CommitEditsCallback = service.FlushPendingDeviceEdits;

            var device = new UserDevice
            {
                InstanceGuid = Guid.NewGuid(), ProductName = "Device", IsOnline = true, CapType = InputDeviceType.Gamepad,
                DeviceObjects = Enumerable.Range(0, 6).Select(i => (i, DeviceObjectTypeFlags.AbsoluteAxis))
                    .Concat(Enumerable.Range(0, 22).Select(i => (i, DeviceObjectTypeFlags.PushButton)))
                    .Append((0, DeviceObjectTypeFlags.PointOfViewController))
                    .Select(o => new DeviceObjectItem { InputIndex = o.Item1, ObjectType = o.Item2 }).ToArray(),
            };
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices.Items.Add(device);
            var assigned = new UserSetting { InstanceGuid = device.InstanceGuid, MapTo = 0 };
            assigned.SetPadSetting(SettingsManager.CreateDefaultPadSetting(device, type, preset, pad.ExtendedConfig));
            SettingsManager.UserSettings.Items.Add(assigned);
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            SettingsManager.SlotCreated[0] = true;
            SettingsManager.SlotOrders.Add(0, type);
            SettingsService.RefreshMappingSetsFromLegacy();
            InputService.RefreshMappingsToViewModel(pad);
            service.FlushPendingDeviceEdits();

            var window = (MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
            typeof(MainWindow).GetField("_viewModel", Any).SetValue(window, _vm);
            typeof(MainWindow).GetField("_settingsService", Any).SetValue(window, service);
            var app = (IAssistantApp)Activator.CreateInstance(typeof(MainWindow).GetNestedType("WindowAssistantApp", BindingFlags.NonPublic), window);
            return (app, SettingsManager.SlotOrders.GetGlobalSlotNumber(0));
        }

        /// <summary>What the stored row of a control reads, "" for a row with
        /// no input.</summary>
        private static string Stored(string target)
            => string.Join(", ", SettingsManager.SlotMappingSets[0].Rows.Where(r => r.Target == target && r.LayerMask == "Base")
                .SelectMany(r => r.Sources.Select(s => s.Descriptor)));

        /// <summary>One row is cleared, another gets a new input, and the
        /// preset changes at once. The cleared row stays empty and the other
        /// one keeps its input.</summary>
        [Theory]
        [InlineData(VirtualControllerType.PlayStation, "dualsense", "dualshock-4-v2")]
        [InlineData(VirtualControllerType.Xbox, "xbox-360-wired", "xbox-series-xs")]
        [InlineData(VirtualControllerType.Nintendo, "switch-pro", "switch2-pro-controller")]
        [InlineData(VirtualControllerType.Extended, "steam-deck", "steam-controller")]
        public void APresetPickedRightAfterAnEditKeepsIt(VirtualControllerType type, string preset, string next)
        {
            static string Row(string control, string preset)
                => (NintendoPreviewMap.IsLettered(preset) ? NintendoPreviewMap.ToRaw(control, preset) : null) ?? control;
            var (app, number) = On(type, preset);
            Assert.NotEqual("", Stored(Row("ButtonA", preset)));
            Assert.NotEqual("", Stored(Row("ButtonB", preset)));

            app.SetMappings(number, new[]
            {
                new AssistantMappingEdit { Target = Row("ButtonA", preset), Source = "" },
                new AssistantMappingEdit { Target = Row("ButtonB", preset), Source = "Gamepad DPadUp" },
            });
            app.SetControllerType(number, type.ToString().ToLowerInvariant(), next);

            Assert.Equal(next, _vm.Pads[0].ProfileId);
            Assert.Equal(("", "Gamepad DPadUp"), (Stored(Row("ButtonA", next)), Stored(Row("ButtonB", next))));
        }

        /// <summary>Each call has the edits of the one before it.</summary>
        [Fact]
        public void EveryCallHasTheEditsOfTheOneBefore()
        {
            var (app, number) = On(VirtualControllerType.PlayStation, "dualsense");
            string Read(string target) => app.ReadMappings(number).Single(r => r.Target == target).Source;

            app.SetMappings(number, new[] { new AssistantMappingEdit { Target = "ButtonA", Source = "Gamepad ButtonB" } });
            Assert.Equal("Gamepad ButtonB", Read("ButtonA"));
            app.SetMappings(number, new[] { new AssistantMappingEdit { Target = "ButtonB", Source = "Gamepad ButtonA" } });
            Assert.Equal(("Gamepad ButtonB", "Gamepad ButtonA"), (Read("ButtonA"), Read("ButtonB")));

            app.ClearMappings(number);
            Assert.All(app.ReadMappings(number), row => Assert.Equal("", row.Source));
        }

        /// <summary>The window gives every page the same way to the stored
        /// rows as the test above.</summary>
        [Fact]
        public void TheWindowWiresEveryPage()
            => Assert.Contains("pad.CommitEditsCallback = _settingsService.FlushPendingDeviceEdits;",
                ExtrasPageTests.RepoText(new[] { "PadForge.App", "MainWindow.xaml.cs" }));
    }
}
