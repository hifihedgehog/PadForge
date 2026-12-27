using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The Steering rows of a Keyboard + Mouse controller's two sticks. The
    /// first card is the mouse and the second is the scroll wheel, each with
    /// a sideways and an up and down row, and a steering mode set on a card
    /// steers that card's rows as it steers a gamepad's stick.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class KbmSteeringTests : IDisposable
    {
        private const int Slot = 1;
        private static readonly Guid Pad = new("c3010002-1111-2222-3333-444444444444");
        private static readonly string[] Targets = { "KbmMouseX", "KbmMouseY", "KbmScrollH", "KbmScroll" };

        /// <summary>A gamepad's two sticks. Its axes 2 and 5 are the triggers,
        /// which rest at 0.</summary>
        private static readonly int[] StickAxes = { 0, 1, 3, 4 };

        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        private readonly bool[] _created = (bool[])SettingsManager.SlotCreated.Clone();
        private readonly bool[] _enabled = (bool[])SettingsManager.SlotEnabled.Clone();
        private readonly bool _stale = InputService.VmMappingsStale;
        private readonly bool _suppressPush = InputService.SuppressMappingEditPush;
        private readonly Action _afterRefresh = SettingsService.AfterMappingSetsRefreshed;

        private readonly MainViewModel _vm;
        private readonly SettingsService _service;

        public KbmSteeringTests()
        {
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            Array.Clear(SettingsManager.SlotCreated);
            Array.Clear(SettingsManager.SlotEnabled);
            SettingsManager.SlotCreated[Slot] = true;
            SettingsManager.SlotEnabled[Slot] = true;
            InputService.VmMappingsStale = false;
            InputService.SuppressMappingEditPush = false;
            SettingsService.AfterMappingSetsRefreshed = null;
            InputManager.EndDeviceStateMemo();
            InputManager.ClearAllShiftRuntime();
            InputManager.GetSlotSourceKindRuntime(Slot).Clear();
            _vm = new MainViewModel();
            _service = new SettingsService(_vm);

            var state = new CustomInputState();
            Array.Fill(state.Axis, 32768);
            Array.Fill(state.Povs, -1);
            SettingsManager.UserDevices.Items.Add(new UserDevice
            {
                InstanceGuid = Pad, ProductGuid = Pad, IsOnline = true,
                ProductName = Pad.ToString(), InstanceName = Pad.ToString(),
                CapType = InputDeviceType.Gamepad, InputState = state,
            });
            var setting = new UserSetting { InstanceGuid = Pad, ProductGuid = Pad, MapTo = Slot };
            setting.SetPadSetting(new PadSetting());
            SettingsManager.UserSettings.Items.Add(setting);
        }

        public void Dispose()
        {
            InputManager.GetSlotSourceKindRuntime(Slot).Clear();
            InputManager.EndDeviceStateMemo();
            InputManager.ClearAllShiftRuntime();
            SettingsManager.UserSettings = _settings;
            SettingsManager.UserDevices = _devices;
            SettingsManager.SlotMappingSets = _sets;
            Array.Copy(_created, SettingsManager.SlotCreated, _created.Length);
            Array.Copy(_enabled, SettingsManager.SlotEnabled, _enabled.Length);
            InputService.VmMappingsStale = _stale;
            InputService.SuppressMappingEditPush = _suppressPush;
            SettingsService.AfterMappingSetsRefreshed = _afterRefresh;
        }

        private static MappingSource Input(string descriptor) => new() { Kind = "Direct", Descriptor = descriptor };

        /// <summary>A Keyboard + Mouse controller whose four rows read the two
        /// sticks, the first with the given sources, open in the editor.</summary>
        private PadViewModel Controller(params MappingSource[] mouseX)
        {
            var set = new MappingSet { Rows = new List<MappingRow>() };
            for (int i = 0; i < Targets.Length; i++)
                set.Rows.Add(new MappingRow
                {
                    Target = Targets[i], LayerMask = "Base",
                    Sources = i == 0 && mouseX.Length > 0 ? mouseX.ToList() : new List<MappingSource> { Input("Axis " + StickAxes[i]) },
                });
            SettingsManager.SlotMappingSets[Slot] = set;
            var pad = _vm.Pads[Slot];
            pad.OutputType = VirtualControllerType.KeyboardMouse;
            InputService.RefreshMappingsToViewModel(pad);
            Assert.True(pad.MappingsViewLoaded);
            foreach (var target in Targets) Assert.Contains(pad.Mappings, m => m.TargetSettingName == target);
            return pad;
        }

        private static MappingSource[] Sources(string target)
            => SettingsManager.SlotMappingSets[Slot].Rows.Single(r => r.LayerMask == "Base" && r.Target == target).Sources.ToArray();

        private static (string Kind, string X, string Y)[] Held(string target)
            => Sources(target).Select(s => (string.IsNullOrEmpty(s.Kind) ? "Direct" : s.Kind, s.Descriptor, s.ParamYDescriptor ?? "")).ToArray();

        /// <summary>What the slot's rows send for the two sticks' axes, X to
        /// the right and Y up, with both triggers released.</summary>
        private static KbmRawState Sent(params double[] axes)
        {
            var state = new CustomInputState();
            Array.Fill(state.Axis, 32768);
            state.Axis[2] = state.Axis[5] = 0;
            Array.Fill(state.Povs, -1);
            for (int i = 0; i < axes.Length; i++)
                state.Axis[StickAxes[i]] = (int)Math.Clamp(Math.Round(32767.5 + axes[i] * 32767.5), 0, 65535);
            return (KbmRawState)typeof(InputManager).GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
                .Single(m => m.Name == "MapInputToKbmRaw" && m.GetParameters().Length == 5)
                .Invoke(null, new object[] { state, new PadSetting(), SettingsManager.SlotMappingSets[Slot], Pad.ToString(), Slot });
        }

        [Fact]
        public void TheMouseStick_IsWound()
        {
            var pad = Controller();
            pad.StickConfigs[0].SteeringModeIndex = 1;
            _service.PushUiExtraSourcesIntoSlotMappingSets();
            Assert.Equal(new[] { ("WindingStick", "Axis 0", "Axis 1") }, Held("KbmMouseX"));
            Assert.Equal(new[] { ("Direct", "Axis 1", "") }, Held("KbmMouseY"));
            Assert.Equal(new[] { ("Direct", "Axis 3", "") }, Held("KbmScrollH"));
            Assert.Equal(new[] { ("Direct", "Axis 4", "") }, Held("KbmScroll"));

            // Three quarters of a turn to the right leave the stick pointing
            // to the left, where its own axis would move the mouse left. The
            // wheel is past its lock on the right and moves the mouse right.
            // The mouse's other row reads the stick too and rests there.
            pad.StickConfigs[0].WindRangeDeg = 360;
            _service.PushUiExtraSourcesIntoSlotMappingSets();
            for (int i = 0; i <= 18; i++) Sent(Math.Sin(i * Math.PI / 12), -Math.Cos(i * Math.PI / 12));
            int wound = Sent(-1, 0).MouseDeltaX;
            Assert.True(wound > 30000, $"three quarters of a turn to the right sent {wound}");
        }

        /// <summary>The scroll wheel's sideways row is its X and its up and
        /// down row is its Y, so each mode steers the one it names, and the
        /// way it scrolls stays.</summary>
        [Theory]
        [InlineData(2, "KbmScrollH", "AngleToAxisX")]
        [InlineData(3, "KbmScroll", "AngleToAxisY")]
        public void TheScrollStick_SteersTheRowItsModeNames(int mode, string steered, string kind)
        {
            var pad = Controller();
            var before = Sent(0, 0, 0.5, -0.5);
            Assert.True(before.ScrollDeltaH > 10000 && before.ScrollDelta > 10000);

            pad.StickConfigs[1].SteeringModeIndex = mode;
            _service.PushUiExtraSourcesIntoSlotMappingSets();
            foreach (var target in Targets)
                Assert.Equal(target == steered ? new[] { (kind, "Axis 3", "Axis 4") } : new[] { ("Direct", "Axis " + StickAxes[Array.IndexOf(Targets, target)], "") }, Held(target));

            // Sideways, or straight up: the steered row reads the angle, and
            // the other reads its own axis as before.
            bool sideways = mode == 2;
            var sent = sideways ? Sent(0, 0, 0.9, 0) : Sent(0, 0, 0, -0.9);
            int along = sideways ? sent.ScrollDeltaH : sent.ScrollDelta;
            Assert.True(along > 25000, $"{steered} sent {along}");
            var across = sideways ? Sent(0, 0, 0, -0.9) : Sent(0, 0, 0.9, 0);
            Assert.InRange((int)(sideways ? across.ScrollDeltaH : across.ScrollDelta), -300, 300);
            Assert.True((sideways ? across.ScrollDelta : across.ScrollDeltaH) > 25000);
        }

        /// <summary>A flick stick or a pointer on the mouse's row moves the
        /// mouse in its own way. Steering takes the stick's axis beside it
        /// and leaves it alone, whichever of the two comes first.</summary>
        [Theory]
        [InlineData("Flick Stick Right", true)]
        [InlineData("Flick Stick Right", false)]
        [InlineData("IR Pointer X", true)]
        [InlineData("IR Pointer X", false)]
        [InlineData("Gyro 0", true)]
        [InlineData("Button 3", false)]
        public void AnInputThatIsNoStickAxis_StaysAsItIs(string descriptor, bool first)
        {
            var other = Input(descriptor);
            var pad = Controller(first ? new[] { other, Input("Axis 0") } : new[] { Input("Axis 0"), other });
            pad.StickConfigs[0].SteeringModeIndex = 1;
            _service.PushUiExtraSourcesIntoSlotMappingSets();
            var steered = ("WindingStick", "Axis 0", "Axis 1");
            var kept = ("Direct", descriptor, "");
            Assert.Equal(first ? new[] { kept, steered } : new[] { steered, kept }, Held("KbmMouseX"));

            // Off again, each source is what it was.
            pad.StickConfigs[0].SteeringModeIndex = 0;
            _service.PushUiExtraSourcesIntoSlotMappingSets();
            var plain = ("Direct", "Axis 0", "");
            Assert.Equal(first ? new[] { kept, plain } : new[] { plain, kept }, Held("KbmMouseX"));
        }

        /// <summary>The wheel turns with both directions of the stick,
        /// whatever the game gets from the other one. A player clears that
        /// row, since winding the stick moves it as well, or puts a trigger
        /// or a button on it. The wheel read the other direction out of the
        /// row and stopped. A trigger stands there by its number too, and
        /// without a device it is one on the slot's gamepad.</summary>
        [Theory]
        [InlineData("")]
        [InlineData("Gamepad RightTrigger")]
        [InlineData("Axis 2")]
        [InlineData("Axis 5")]
        [InlineData("Button 3")]
        public void TheWheelTurns_WhateverTheOtherRowHolds(string onTheOtherRow)
        {
            var pad = Controller();
            pad.StickConfigs[0].SteeringModeIndex = 1;
            pad.StickConfigs[0].WindRangeDeg = 360;
            _service.PushUiExtraSourcesIntoSlotMappingSets();
            pad.Mappings.Single(m => m.TargetSettingName == "KbmMouseY").SourceDescriptor = onTheOtherRow;
            _service.PushUiExtraSourcesIntoSlotMappingSets();
            Assert.Equal(new[] { ("WindingStick", "Axis 0", "Axis 1") }, Held("KbmMouseX"));

            // Three quarters of a turn to the right leave the stick pointing
            // to the left and the wheel at its lock on the right.
            KbmRawState sent = default;
            for (int i = 0; i <= 18; i++)
            {
                sent = Sent(Math.Sin(i * Math.PI / 12), -Math.Cos(i * Math.PI / 12));
                if (onTheOtherRow == "") Assert.Equal(0, sent.MouseDeltaY);
            }
            // A released trigger holds its row all the way over, and the two
            // rows share the circle of the mouse's stick.
            int atTheLock = onTheOtherRow is "" or "Button 3" ? 30000 : 23000;
            Assert.True(sent.MouseDeltaX > atTheLock, $"three quarters of a turn to the right sent {sent.MouseDeltaX}");
        }

        /// <summary>Axis 2 of a joystick is no trigger. A stick mapped as its
        /// axes 0 and 2 winds the wheel with both.</summary>
        [Fact]
        public void AJoysticksAxis2_StaysTheWheelsOtherDirection()
        {
            SettingsManager.UserDevices.Items[0].CapType = InputDeviceType.Joystick;
            var pad = Controller();
            pad.StickConfigs[0].SteeringModeIndex = 1;
            pad.Mappings.Single(m => m.TargetSettingName == "KbmMouseY").SourceDescriptor = "Axis 2";
            _service.PushUiExtraSourcesIntoSlotMappingSets();
            Assert.Equal(new[] { ("WindingStick", "Axis 0", "Axis 2") }, Held("KbmMouseX"));
        }

        /// <summary>An edit while a layer is open stamps the steering onto
        /// Base again. It read the stick's axes from the rows of that layer,
        /// which has none of its own there, and Base lost the stick: the
        /// wheel stopped, and the row came back empty.</summary>
        [Fact]
        public void AnEditOnALayer_LeavesTheWheelOnBaseItsStick()
        {
            var pad = Controller();
            pad.StickConfigs[0].SteeringModeIndex = 1;
            _service.PushUiExtraSourcesIntoSlotMappingSets();
            SettingsManager.SlotMappingSets[Slot].ShiftActivators.Add(new ShiftActivator
            {
                LayerMask = "Layer_1", LayerName = "Layer 1", Kind = "Button", Descriptor = "Button 9",
            });
            void Open(string layer)
            {
                pad.ActiveLayerMask = layer;
                InputService.RefreshMappingsToViewModel(pad);
                _service.PushUiExtraSourcesIntoSlotMappingSets();
            }
            var steered = new[] { ("WindingStick", "Axis 0", "Axis 1") };
            Open("Layer_1");
            Assert.Equal(steered, Held("KbmMouseX"));
            Open("Base");
            Assert.Equal(steered, Held("KbmMouseX"));
            Assert.Equal(new[] { ("Direct", "Axis 1", "") }, Held("KbmMouseY"));

            // Off on the layer, the row is the stick's own again.
            Open("Layer_1");
            pad.StickConfigs[0].SteeringModeIndex = 0;
            _service.PushUiExtraSourcesIntoSlotMappingSets();
            Assert.Equal(new[] { ("Direct", "Axis 0", "") }, Held("KbmMouseX"));
        }

        /// <summary>The cards are made anew when the controller's type
        /// changes, and the device's saved steering goes back into them.</summary>
        [Fact]
        public void NewCards_AskForTheDevicesSteering()
        {
            var pad = _vm.Pads[Slot];
            var cards = new List<int>();
            pad.SteeringReloadCallback = () => cards.Add(pad.StickConfigs.Count);
            pad.OutputType = VirtualControllerType.PlayStation;
            Assert.Contains(2, cards);
            cards.Clear();
            pad.OutputType = VirtualControllerType.KeyboardMouse;
            Assert.Contains(2, cards);
        }
    }
}
