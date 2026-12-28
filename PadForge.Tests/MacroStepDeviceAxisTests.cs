using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Xml.Serialization;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using PadForge.Views;
using Xunit;
using InputManager = PadForge.Common.Input.InputManager;
using Strings = PadForge.Resources.Strings.Strings;

namespace PadForge.Tests
{
    /// <summary>
    /// The axis of an input device that a macro step reads: which one the
    /// list and Record give it, and where that axis rests. Mouse Move and
    /// Mouse Scroll push while an axis is off its rest, so a pedal that lies
    /// at one end of its axis and a corner of a Balance Board must push
    /// nothing while nobody touches them.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class MacroStepDeviceAxisTests : IDisposable
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic;
        private const int Low = 0, Middle = 32768, High = 65535;

        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly Func<string, float[]> _calibration = SourceCoercion.BalanceCalibrationProvider;
        private readonly UserDevice _device;

        public MacroStepDeviceAxisTests()
        {
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            _device = Device(Guid.NewGuid());
        }

        public void Dispose()
        {
            SettingsManager.UserDevices = _devices;
            SettingsManager.UserSettings = _settings;
            SourceCoercion.BalanceCalibrationProvider = _calibration;
        }

        /// <summary>A wheel with three axes and two sliders, on the first
        /// controller.</summary>
        private static UserDevice Device(Guid id)
        {
            var state = new CustomInputState();
            Array.Fill(state.Axis, Middle);
            DeviceObjectItem Item(string name, int index, Guid type)
                => new() { Name = name, InputIndex = index, ObjectType = DeviceObjectTypeFlags.AbsoluteAxis, ObjectTypeGuid = type };
            var device = new UserDevice
            {
                InstanceGuid = id, ProductName = "Wheel", IsOnline = true, CapType = InputDeviceType.Driving, InputState = state,
                DeviceObjects = new[]
                {
                    Item("X Axis", 0, ObjectGuid.XAxis), Item("Y Axis", 1, ObjectGuid.YAxis), Item("Z Axis", 2, ObjectGuid.ZAxis),
                    Item("Slider 0", 0, ObjectGuid.Slider), Item("Slider 1", 1, ObjectGuid.Slider),
                },
            };
            lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(device);
            lock (SettingsManager.UserSettings.SyncRoot)
                SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = id, MapTo = 0 });
            return device;
        }

        private MacroAction Step(int axis = -1) => new()
        {
            Type = MacroActionType.MouseMove, AxisSource = MacroAxisSource.InputDevice,
            SourceDeviceGuid = _device.InstanceGuid, SourceDeviceAxisIndex = axis,
        };

        /// <summary>The step's axis list as the page has it, opened
        /// once.</summary>
        private static ComboBox List(MacroAction step)
        {
            var list = new ComboBox { SelectedValuePath = "InputIndex", DataContext = step };
            list.SetBinding(Selector.SelectedValueProperty, new Binding("SourceDeviceAxisIndex") { Mode = BindingMode.TwoWay });
            typeof(PadPage).GetMethod("DeviceAxisIndexPicker_DropDownOpened", Any)
                .Invoke(RuntimeHelpers.GetUninitializedObject(typeof(PadPage)), new object[] { list, EventArgs.Empty });
            return list;
        }

        /// <summary>How hard the step pushes the pointer, from -1 to
        /// 1.</summary>
        private static float Push(MacroAction step)
            => (float)typeof(InputManager).GetMethod("ReadAxisFromDeviceAsMouse", Any).Invoke(new InputManager(), new object[] { step });

        /// <summary>The same axis as a volume, from 0 to 1.</summary>
        private static float Volume(MacroAction step)
            => (float)typeof(InputManager).GetMethod("ReadAxisFromDevice", Any, new[] { typeof(MacroAction) })
                .Invoke(new InputManager(), new object[] { step });

        // ── Which axis ──

        /// <summary>A slider has a place of its own behind the axes, since
        /// axis 0 is the wheel's steering. The step reads the slider there,
        /// and its caption names it.</summary>
        [Fact]
        public void ASliderPickedFromTheList_IsWhatTheStepReads() => DialogTestHost.Run(() =>
        {
            var step = Step();
            var list = List(step);
            Assert.Equal(5, list.Items.Count);
            foreach (int slider in new[] { 0, 1 })
            {
                list.SelectedIndex = 3 + slider;
                Array.Fill(_device.InputState.Axis, Low);
                Array.Clear(_device.InputState.Sliders);
                Assert.Equal(0f, Volume(step));
                Assert.Equal(0f, Push(step));
                _device.InputState.Sliders[slider] = High;
                Assert.Equal(1f, Volume(step));
                Assert.Equal(1f, Push(step));

                // The pressure that sets a repeat's pace reads the same one.
                step.PressureScaledRate = true;
                Assert.Equal(1f, (float)typeof(InputManager).GetMethod("ReadTurboPressure", Any)
                    .Invoke(new InputManager(), new object[] { new MacroItem(), step }));
                Assert.Contains(string.Format(Strings.Instance.DevObj_Slider, slider), step.DisplayText, StringComparison.Ordinal);
                // The list shows the slider when it is opened again.
                Assert.Equal(3 + slider, List(step).SelectedIndex);
            }

            list.SelectedIndex = 1;
            _device.InputState.Axis[1] = High;
            Assert.Equal(1f, Volume(step));
            Assert.Contains(string.Format(Strings.Instance.Macro_DeviceAxis_Format, 1), step.DisplayText, StringComparison.Ordinal);
        });

        /// <summary>A repeat paced by the stick that fires its macro speeds up
        /// with the push on every controller. A gamepad counts up as positive
        /// and an Extended controller as negative, and the device's own axis is
        /// at its low end for both.</summary>
        [Theory]
        [InlineData(false, MacroAxisDirection.Positive)]
        [InlineData(true, MacroAxisDirection.Negative)]
        public void ARepeatPacedByItsOwnStick_SpeedsUpWithThePush(bool extended, MacroAxisDirection up)
        {
            var step = Step(axis: 1);
            step.PressureScaledRate = true;
            var macro = new MacroItem
            {
                IsEnabled = false,
                TriggerAxisTargets = new[] { MacroAxisTarget.LeftStickY },
                TriggerAxisDirections = new[] { up },
            };
            var engine = new InputManager();
            if (extended)
            {
                var pad = RawHidState.Create(6, 16, 1);
                engine.EvaluateSlotMacrosExtended(ref pad, new[] { macro });
            }
            else
            {
                var pad = new Gamepad();
                engine.EvaluateSlotMacros(ref pad, new[] { macro });
            }
            float Pressure(int y)
            {
                _device.InputState.Axis[1] = y;
                return (float)typeof(InputManager).GetMethod("ReadTurboPressure", Any).Invoke(engine, new object[] { macro, step });
            }
            Assert.Equal(1f, Pressure(Low));
            Assert.Equal(0f, Pressure(Middle));
            Assert.Equal(0f, Pressure(High));
        }

        // ── Where it rests ──

        /// <summary>A step pushes nothing while its axis is where it lay when
        /// it was picked, and all the way at the other end. One in the middle
        /// pushes both ways, as a stick does.</summary>
        private void PushesFrom(int rest, MacroAction step)
        {
            float At(int value)
            {
                _device.InputState.Axis[1] = value;
                return Push(step);
            }
            Assert.Equal(0f, At(rest), 3);
            Assert.Equal(rest == High ? 0f : 1f, At(High), 3);
            Assert.Equal(rest == High ? 1f : rest == Low ? 0f : -1f, At(Low), 3);
        }

        [Theory]
        [InlineData(High)]
        [InlineData(Low)]
        [InlineData(Middle)]
        public void AnAxisPickedFromTheList_PushesFromWhereItRests(int rest) => DialogTestHost.Run(() =>
        {
            _device.InputState.Axis[1] = rest;
            var step = Step();
            List(step).SelectedIndex = 1;
            PushesFrom(rest, step);
        });

        /// <summary>Record hears the axis while it is moved, so its rest is
        /// where it was when Record was pressed.</summary>
        [Theory]
        [InlineData(High)]
        [InlineData(Low)]
        [InlineData(Middle)]
        public void ARecordedAxis_PushesFromWhereItRests(int rest)
        {
            _device.InputState.Axis[1] = rest;
            var vm = new MainViewModel();
            var service = new InputService(vm) { SettingsService = new SettingsService(vm) };
            var step = Step();
            service.StartMacroActionAxisRecording(step, 0);
            _device.InputState.Axis[1] = rest == Low ? High : Low;
            typeof(InputService).GetMethod("UpdateMacroActionAxisRecording", Any).Invoke(service, null);
            Assert.Equal((_device.InstanceGuid, 1), (step.SourceDeviceGuid, step.SourceDeviceAxisIndex));
            PushesFrom(rest, step);
        }

        /// <summary>The rest is asked when an axis is picked, and at no other
        /// time: not when the page shows a step, and not when its device comes
        /// back under another ID with the pedal down.</summary>
        [Fact]
        public void OnlyAPick_AsksWhereTheAxisRests() => DialogTestHost.Run(() =>
        {
            // With no rest stored, an axis at its end pushes all the way.
            _device.InputState.Axis[1] = High;
            var before = Step(1);
            List(before);
            Assert.Equal(1f, Push(before), 3);

            var step = Step();
            var list = List(step);
            list.SelectedIndex = 1;
            _device.InputState.Axis[1] = Middle;
            List(step);
            typeof(PadPage).GetMethod("DeviceAxisIndexPicker_DropDownOpened", Any)
                .Invoke(RuntimeHelpers.GetUninitializedObject(typeof(PadPage)), new object[] { list, EventArgs.Empty });
            PushesFrom(High, step);

            var again = Device(Guid.NewGuid());
            var vm = new MainViewModel();
            var macro = new MacroItem();
            macro.Actions.Add(step);
            vm.Pads[0].Macros.Add(macro);
            InputService.RemapDeviceGuidsInMacros(
                new System.Collections.Generic.Dictionary<Guid, Guid> { [_device.InstanceGuid] = again.InstanceGuid }, vm.Pads);
            Assert.Equal(again.InstanceGuid, step.SourceDeviceGuid);
            again.InputState.Axis[1] = High;
            Assert.Equal(0f, Push(step), 3);

            // Cleared and picked again, the axis is asked again.
            step.ClearSourceCommand.Execute(null);
            _device.InputState.Axis[1] = Low;
            step.SourceDeviceGuid = _device.InstanceGuid;
            list.SelectedIndex = 1;
            PushesFrom(Low, step);
        });

        /// <summary>The settings file and the clipboard carry the rest, and a
        /// file from before has none.</summary>
        [Fact]
        public void TheRest_IsSaved() => DialogTestHost.Run(() =>
        {
            _device.InputState.Axis[1] = High;
            var macro = new MacroItem { Name = "Pedal" };
            macro.Actions.Add(Step());
            List(macro.Actions[0]).SelectedIndex = 1;

            var xml = new XmlSerializer(typeof(MacroData));
            var written = new StringWriter();
            xml.Serialize(written, SettingsService.BuildMacroDataForMacro(macro, 0));
            MacroAction Read(string text) => Assert.Single(SettingsService.LoadMacroFromData(
                (MacroData)xml.Deserialize(new StringReader(text)), VirtualControllerType.Xbox, null).Actions);
            PushesFrom(High, Read(written.ToString()));

            var pasted = SettingsService.TryParseMacroClipboard(
                SettingsService.SerializeMacrosToClipboard(new[] { SettingsService.BuildMacroDataForMacro(macro, 0) }));
            PushesFrom(High, Assert.Single(SettingsService.LoadMacroFromData(Assert.Single(pasted.Macros), VirtualControllerType.Xbox, null).Actions));

            string old = Regex.Replace(written.ToString(), "<SourceDeviceAxisRest>.*?</SourceDeviceAxisRest>", "");
            Assert.NotEqual(written.ToString(), old);
            _device.InputState.Axis[1] = High;
            Assert.Equal(1f, Push(Read(old)), 3);
        });

        /// <summary>A corner of a Balance Board pushes with the weight on it.
        /// It counts from a zero of its own (wiibrew.org, Wii Balance Board),
        /// and an empty board pushes nothing.</summary>
        [Theory]
        [MemberData(nameof(BalanceBoardLeanTests.Boards), MemberType = typeof(BalanceBoardLeanTests))]
        public void ACornerOfABalanceBoard_PushesWithItsWeight(string board)
        {
            var parse = typeof(InputService).GetMethod("ParseBalanceCalibrationHex", BindingFlags.NonPublic | BindingFlags.Static);
            var calibration = (float[])parse.Invoke(null, new object[] { board.Replace(" ", "") });
            string asked = null;
            SourceCoercion.BalanceCalibrationProvider = id => { asked = id; return calibration; };
            _device.VendorId = 0x057E;
            _device.ProductName = "Wii Balance Board";

            // Top left, bottom left, top right, bottom right.
            foreach (int axis in new[] { 0, 1, 3, 4 })
            {
                var step = Step(axis);
                float With(float kg)
                {
                    _device.InputState = BalanceBoardLeanTests.Standing(board, axis == 0 ? kg : 0, axis == 3 ? kg : 0, axis == 1 ? kg : 0, axis == 4 ? kg : 0);
                    return Push(step);
                }
                Assert.Equal(0f, With(0));
                Assert.Equal(_device.InstanceGuidString, asked);
                float light = With(17), heavy = With(34);
                Assert.InRange(light, 0.01f, 0.2f);
                Assert.InRange(heavy, light * 1.8f, light * 2.2f);
                // Weight on the other corners is none on this one.
                foreach (int other in new[] { 0, 1, 3, 4 }.Where(o => o != axis))
                {
                    _device.InputState = BalanceBoardLeanTests.Standing(board, other == 0 ? 34 : 0, other == 3 ? 34 : 0, other == 1 ? 34 : 0, other == 4 ? 34 : 0);
                    Assert.Equal(0f, Push(step));
                }

                // With no calibration nothing says where a corner's zero is.
                SourceCoercion.BalanceCalibrationProvider = _ => null;
                Assert.Equal(0f, With(34));
                SourceCoercion.BalanceCalibrationProvider = id => { asked = id; return calibration; };
            }
        }
    }
}
