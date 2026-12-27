using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.Engine.Mouse;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;
using InputManager = PadForge.Common.Input.InputManager;

namespace PadForge.Tests
{
    /// <summary>
    /// The inputs that turn something on: the gyro's Activation Button, both
    /// Activators of Trigger Routing, the audio's Engage Input, the mouse
    /// gestures' Custom Input, and a source's Only While with its second
    /// input. Each is picked or recorded as a press, so a stick at rest holds
    /// none of them, and a pick of "(Any Device)" reads every controller that
    /// has the input.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class ActivationInputTests : IDisposable
    {
        private const int Slot = 5;
        private const int Rest = 32768;
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        private readonly bool[] _created = (bool[])SettingsManager.SlotCreated.Clone();
        private readonly bool[] _enabled = (bool[])SettingsManager.SlotEnabled.Clone();
        private readonly Func<string, string, int, bool> _held = SourceCoercion.ButtonHeldProvider;
        private readonly Func<string, GamepadPlacement> _placementProvider = SourceCoercion.GamepadPlacementProvider;
        private readonly Dictionary<string, GamepadPlacement> _placements = new(StringComparer.OrdinalIgnoreCase);
        private readonly InputManager _im = new();

        public ActivationInputTests()
        {
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            Array.Clear(SettingsManager.SlotCreated);
            Array.Clear(SettingsManager.SlotEnabled);
            SettingsManager.SlotCreated[Slot] = SettingsManager.SlotEnabled[Slot] = true;
            SourceCoercion.ButtonHeldProvider = InputManager.ActivationHeld;
            SourceCoercion.GamepadPlacementProvider = g => g != null && _placements.TryGetValue(g, out var p) ? p : null;
            InputManager.EndDeviceStateMemo();
            InputManager.ClearAllShiftRuntime();
        }

        public void Dispose()
        {
            SourceCoercion.ButtonHeldProvider = _held;
            SourceCoercion.GamepadPlacementProvider = _placementProvider;
            InputManager.EndDeviceStateMemo();
            InputManager.ClearAllShiftRuntime();
            SettingsManager.UserSettings = _settings;
            SettingsManager.UserDevices = _devices;
            SettingsManager.SlotMappingSets = _sets;
            Array.Copy(_created, SettingsManager.SlotCreated, _created.Length);
            Array.Copy(_enabled, SettingsManager.SlotEnabled, _enabled.Length);
        }

        // ── Devices ─────────────────────────────────────────────────────

        private static UserDevice Device(int type, PadSetting ps = null)
        {
            var state = new CustomInputState();
            Array.Fill(state.Axis, type == InputDeviceType.Keyboard ? 0 : type == InputDeviceType.Mouse ? SdlMouseWrapper.AxisCenter : Rest);
            if (type == InputDeviceType.Gamepad) state.Axis[2] = state.Axis[5] = 0;
            Array.Fill(state.Povs, -1);
            var ud = new UserDevice
            {
                InstanceGuid = Guid.NewGuid(), ProductName = "Device", IsOnline = true, CapType = type, InputState = state,
            };
            SettingsManager.UserDevices.Items.Add(ud);
            var setting = new UserSetting { InstanceGuid = ud.InstanceGuid, ProductGuid = ud.InstanceGuid, MapTo = Slot, IsEnabled = true };
            setting.SetPadSetting(ps ?? new PadSetting());
            SettingsManager.UserSettings.Items.Add(setting);
            return ud;
        }

        private static UserDevice Pad(PadSetting ps = null) => Device(InputDeviceType.Gamepad, ps);

        private static InputChoice Choice(string descriptor, UserDevice device = null)
            => new() { Descriptor = descriptor, DisplayName = descriptor, DeviceGuid = device?.InstanceGuidString ?? "" };

        // ── The places ──────────────────────────────────────────────────

        public const string Gyro = "gyro", GyroList = "gyro, imported list", Left = "left trigger", Right = "right trigger", Audio = "audio", Mouse = "mouse gesture",
            Gate = "only while", Gate2 = "only while, second", AddedGate = "added line", AddedGate2 = "added line, second";

        /// <summary>One place that stores such an input: it takes a pick or
        /// what Record hands over, reads it as the engine does, and says which
        /// entry of its list it shows.</summary>
        private sealed class Place
        {
            public Action<InputChoice> Pick;
            public Action<string, string> Record;
            public Func<bool> Held;
            public Func<InputChoice> Shown;
            public Func<string> Stored;
        }

        private static readonly string[] Switches = { Gyro, Left, Right, Audio, Mouse };
        private static readonly string[] Gates = { Gate, Gate2, AddedGate, AddedGate2 };

        private static Place At(string name, UserDevice device, params InputChoice[] list)
        {
            var pad = new MainViewModel().Pads[Slot];
            foreach (var choice in list) pad.SlotAvailableInputs.Add(choice);
            bool Holds(string descriptor, string guid) => descriptor.Length > 0 && SourceCoercion.ButtonHeldProvider(guid, descriptor, Slot);
            switch (name)
            {
                case Gyro:
                    return new Place
                    {
                        Pick = c => pad.GyroAimEngageSelectedInput = c,
                        Record = (guid, d) => { pad.GyroAimEngageButton = d; pad.GyroAimEngageDeviceGuid = guid; },
                        Held = () => Holds(pad.GyroAimEngageButton, pad.GyroAimEngageDeviceGuid),
                        Shown = () => pad.GyroAimEngageSelectedInput, Stored = () => pad.GyroAimEngageButton,
                    };
                case Left:
                    return new Place
                    {
                        Pick = c => pad.LeftTriggerRouteActivatorSelectedInput = c,
                        Record = (guid, d) => { pad.LeftTriggerRouteActivator = d; pad.LeftTriggerRouteActivatorDeviceGuid = guid; },
                        Held = () => InputManager.SettleRouteActivator(Slot, pad.LeftTriggerRouteActivator,
                            pad.LeftTriggerRouteActivatorDeviceGuid, "Hold", false, false, out _),
                        Shown = () => pad.LeftTriggerRouteActivatorSelectedInput, Stored = () => pad.LeftTriggerRouteActivator,
                    };
                case Right:
                    return new Place
                    {
                        Pick = c => pad.RightTriggerRouteActivatorSelectedInput = c,
                        Record = (guid, d) => { pad.RightTriggerRouteActivator = d; pad.RightTriggerRouteActivatorDeviceGuid = guid; },
                        Held = () => InputManager.SettleRouteActivator(Slot, pad.RightTriggerRouteActivator,
                            pad.RightTriggerRouteActivatorDeviceGuid, "Hold", false, false, out _),
                        Shown = () => pad.RightTriggerRouteActivatorSelectedInput, Stored = () => pad.RightTriggerRouteActivator,
                    };
                case Audio:
                    var config = new DeviceSlotConfig();
                    pad.DeviceConfig = config;
                    return new Place
                    {
                        Pick = c => pad.MirrorEngageSelectedInput = c,
                        Record = (guid, d) => { config.AudioMirrorEngageButton = d; config.AudioMirrorEngageDeviceGuid = guid; },
                        Held = () => Holds(config.AudioMirrorEngageButton, config.AudioMirrorEngageDeviceGuid),
                        Shown = () => pad.MirrorEngageSelectedInput, Stored = () => config.AudioMirrorEngageButton,
                    };
                case Mouse:
                    return new Place
                    {
                        Pick = c => pad.MouseGestureCustomEngageSelectedInput = c,
                        Record = (guid, d) => { pad.MouseGestureCustomEngageButton = d; pad.MouseGestureCustomEngageDeviceGuid = guid; },
                        Held = () => MouseGestureRecognizer.ComposePressedMask(0, new MouseGestureSettings
                        {
                            Enabled = true, GestureButtons = 1 << MouseGestureContext.CustomButtonIndex,
                            CustomEngageButton = pad.MouseGestureCustomEngageButton,
                            CustomEngageDeviceGuid = pad.MouseGestureCustomEngageDeviceGuid,
                        }, Slot) != 0,
                        Shown = () => pad.MouseGestureCustomEngageSelectedInput, Stored = () => pad.MouseGestureCustomEngageButton,
                    };
            }

            // A gate: the source reads a button that is held, so it presses
            // exactly while the gate lets it.
            var source = new MappingSource { Kind = "Direct", DeviceGuid = device.InstanceGuidString, Descriptor = "Button 3" };
            var row = pad.Mappings.First(m => m.TargetSettingName == "ButtonA");
            var added = new MappingSourceItem { Kind = "Direct", Descriptor = "Button 3" };
            Func<string> gate = name switch
            {
                Gate => () => row.GateDescriptor,
                Gate2 => () => row.Gate2Descriptor,
                AddedGate => () => added.GateDescriptor,
                _ => () => added.Gate2Descriptor,
            };
            return new Place
            {
                Pick = c =>
                {
                    if (name == Gate) row.GatePick = c;
                    else if (name == Gate2) row.Gate2Pick = c;
                    else if (name == AddedGate) added.GatePick = c;
                    else added.Gate2Pick = c;
                    (source.GateDescriptor, source.Gate2Descriptor) = name is Gate or AddedGate ? (gate(), "") : ("", gate());
                },
                Held = () =>
                {
                    device.InputState.Buttons[3] = true;
                    return SourceEvaluator.EvaluateForButtonTarget(device.InputState, source, 50, Slot, "ButtonA", 0,
                        InputManager.GetSlotSourceKindRuntime(Slot), 0.001, device.InstanceGuidString);
                },
                Stored = gate,
            };
        }

        private static bool HeldAt(Place place, UserDevice device, int axis, int value)
        {
            device.InputState.Axis[axis] = value;
            return place.Held();
        }

        public static TheoryData<string> EverySwitch() => new(Switches);
        public static TheoryData<string> EveryPlace() => new(Switches.Concat(Gates));

        // ── A stick, a trigger and a pedal ──────────────────────────────

        /// <summary>A stick picked from the list holds nothing at rest, 5
        /// percent off its middle included, and acts once it is pushed past
        /// half its way to the right. The other way it does nothing.</summary>
        [Theory, MemberData(nameof(EveryPlace))]
        public void APickedStickActsWhenItIsPushed_NotAtRest(string name)
        {
            foreach (bool anyDevice in Switches.Contains(name) ? new[] { false, true } : new[] { false })
            {
                var pad = Pad();
                var choice = anyDevice ? Choice("Gamepad LeftStickX") : Choice("Axis 0", pad);
                var place = At(name, pad, choice);
                place.Pick(choice);
                Assert.False(HeldAt(place, pad, 0, Rest), $"{name}, {choice.Descriptor}: held at rest");
                Assert.False(HeldAt(place, pad, 0, 34406), $"{name}, {choice.Descriptor}: held 5 percent off its middle");
                Assert.True(HeldAt(place, pad, 0, 60000), $"{name}, {choice.Descriptor}: not held when pushed");
                Assert.False(HeldAt(place, pad, 0, 5000), $"{name}, {choice.Descriptor}: held when pushed the other way");
                if (place.Shown != null) Assert.Same(choice, place.Shown());
                pad.InputState.Axis[0] = Rest;
            }
        }

        /// <summary>A gamepad's trigger, a wheel's pedal that rests at the low
        /// end, one that rests at the high end, and a button act when they are
        /// pressed, wherever they rest.</summary>
        [Theory, MemberData(nameof(EveryPlace))]
        public void APedalActsWhenItIsPressed_WhereverItRests(string name)
        {
            var pad = Pad();
            var trigger = Choice("Axis 2", pad);
            var place = At(name, pad, trigger);
            place.Pick(trigger);
            Assert.Equal("Axis 2", place.Stored());
            Assert.Equal((false, true), (HeldAt(place, pad, 2, 0), HeldAt(place, pad, 2, 60000)));

            foreach (int rest in new[] { 0, 65535 })
            {
                var wheel = Device(InputDeviceType.Joystick);
                wheel.InputState.Axis[3] = rest;
                var pedal = Choice("Axis 3", wheel);
                place = At(name, wheel, pedal);
                place.Pick(pedal);
                Assert.False(HeldAt(place, wheel, 3, rest), $"{name}: a pedal that rests at {rest} is held at rest");
                Assert.True(HeldAt(place, wheel, 3, 65535 - rest), $"{name}: a pedal that rests at {rest} does nothing");
                if (place.Shown != null) Assert.Same(pedal, place.Shown());
            }

            var button = Choice("Button 1", pad);
            place = At(name, pad, button);
            place.Pick(button);
            Assert.Equal("Button 1", place.Stored());
            Assert.False(place.Held());
            pad.InputState.Buttons[1] = true;
            Assert.True(place.Held());
        }

        /// <summary>The words of an Only While name the input as its list
        /// does.</summary>
        [Fact]
        public void AGateNamesItsInputWithoutThePrefix()
        {
            var pad = Pad();
            var row = new MainViewModel().Pads[Slot].Mappings.First(m => m.TargetSettingName == "ButtonA");
            var added = new MappingSourceItem { Kind = "Direct", Descriptor = "Button 3" };
            row.GateDescriptor = row.Gate2Descriptor = added.GateDescriptor = added.Gate2Descriptor = "Gamepad LeftStickX";
            string words = row.GateText;
            Assert.DoesNotContain("Axis", words);
            row.GatePick = row.Gate2Pick = added.GatePick = added.Gate2Pick = Choice("Gamepad LeftStickX");
            Assert.Equal("HGamepad LeftStickX", row.GateDescriptor);
            Assert.Equal(new[] { words, words, words, words }, new[] { row.GateText, row.Gate2Text, added.GateText, added.Gate2Text });
            // The number of an input is all the name it has here.
            row.GatePick = row.Gate2Pick = added.GatePick = added.Gate2Pick = Choice("Axis 0", pad);
            Assert.Equal("HAxis 0", row.GateDescriptor);
            Assert.All(new[] { row.GateText, row.Gate2Text, added.GateText, added.Gate2Text }, text => Assert.Equal("Axis 0", text));
        }

        /// <summary>While its device is away, a picker's list does not hold
        /// the input, and the box names it from what is stored. A stick and a
        /// pedal read there as they do in the list, without the letter that
        /// says which way they are pressed.</summary>
        [Theory, MemberData(nameof(EverySwitch))]
        public void APickersBoxNamesItsInputWithoutThePrefix(string name)
        {
            var words = new PadForge.Converters.InputWordsConverter();
            string Box(string stored) => (string)words.Convert(new object[] { stored, "None" }, typeof(string), null, System.Globalization.CultureInfo.InvariantCulture);
            var pad = Pad();
            var wheel = Device(InputDeviceType.Joystick);
            wheel.InputState.Axis[3] = 65535;
            foreach (var (choice, stored) in new[]
            {
                (Choice("Axis 0", pad), "HAxis 0"), (Choice("Gamepad LeftStickX"), "HGamepad LeftStickX"),
                (Choice("Axis 3", wheel), "IAxis 3"), (Choice("Button 1", pad), "Button 1"), (Choice("IR Offscreen", pad), "IR Offscreen"),
            })
            {
                var place = At(name, choice.Descriptor == "Axis 3" ? wheel : pad, choice);
                place.Pick(choice);
                Assert.Equal(stored, place.Stored());
                Assert.Equal(Box(choice.Descriptor), Box(place.Stored()));
            }
            Assert.Equal(("Axis 0", "Axis 3"), (Box("HAxis 0"), Box("IAxis 3")));
            Assert.Equal(("None", "None"), (Box(""), Box(null)));
        }

        /// <summary>A setting saved before stores the whole axis and reads as
        /// it did.</summary>
        [Theory]
        [InlineData("Axis 0", 40000, true)]
        [InlineData("Axis 0", 32767, false)]
        [InlineData("Axis 2", 40000, true)]
        [InlineData("IR Offscreen", 0, true)]
        [InlineData("IR Offscreen", 1, false)]
        public void ATextWithoutAPrefixReadsAsItDid(string descriptor, int value, bool held)
        {
            var pad = Pad();
            if (descriptor.StartsWith("Axis ", StringComparison.Ordinal)) pad.InputState.Axis[descriptor[5] - '0'] = value;
            else pad.InputState.Ir.Detected = value == 1;
            Assert.Equal(held, SourceCoercion.ButtonHeldProvider(pad.InstanceGuidString, descriptor, Slot));
        }

        /// <summary>The read runs on every pass, so it makes no garbage.</summary>
        [Theory]
        [InlineData("HAxis 0", true)]
        [InlineData("IHAxis 0", true)]
        [InlineData("HGamepad LeftStickX", false)]
        [InlineData("Gamepad LeftStickX", false)]
        [InlineData("Gamepad ButtonA", false)]
        public void AReadAllocatesNothing(string descriptor, bool named)
        {
            var pad = Pad();
            Pad();
            string guid = named ? pad.InstanceGuidString : "";
            Assert.Equal(new long[] { 0, 0, 0 },
                AllocationWindow.Clean(() => SourceCoercion.ButtonHeldProvider(guid, descriptor, Slot), 1000));
        }

        // ── Record ──────────────────────────────────────────────────────

        /// <summary>What Record hands over for a press: a tick at rest, then
        /// the axis held where it is pushed.</summary>
        private static (string Guid, string Descriptor) Recorded(UserDevice device, int axis, int value)
        {
            var vm = new MainViewModel();
            vm.Pads[Slot].MappedDevices.Add(new PadViewModel.MappedDeviceInfo
            {
                InstanceGuid = device.InstanceGuid, Name = "Device", IsOnline = true,
            });
            var recorder = new RecorderService(vm);
            var tick = typeof(RecorderService).GetMethod("PollTick", Instance);
            (string, string) result = default;
            recorder.StartRecordingFreeform(Slot, (guid, descriptor) => result = (guid, descriptor), asPress: true);
            int rest = device.InputState.Axis[axis];
            tick.Invoke(recorder, new object[] { null, EventArgs.Empty });
            device.InputState.Axis[axis] = value;
            for (int i = 0; i < 8 && recorder.IsRecording; i++) tick.Invoke(recorder, new object[] { null, EventArgs.Empty });
            if (recorder.IsRecording) recorder.CancelRecording();
            device.InputState.Axis[axis] = rest;
            return result;
        }

        /// <summary>A stick, a trigger, a pedal that rests at the high end
        /// and one notch of a mouse's wheel, each way: what was recorded acts
        /// on that press, not at rest and not the other way, and the list
        /// shows the input.</summary>
        [Theory, MemberData(nameof(EverySwitch))]
        public void WhatIsRecordedActsOnThatPressAlone(string name)
        {
            const int Notch = 120 * 128, Center = SdlMouseWrapper.AxisCenter;
            foreach (var (type, axis, rest, press, other) in new[]
            {
                (InputDeviceType.Gamepad, 0, Rest, 65535, 0),
                (InputDeviceType.Gamepad, 0, Rest, 0, 65535),
                (InputDeviceType.Gamepad, 2, 0, 65535, 0),
                (InputDeviceType.Joystick, 3, 65535, 0, 65535),
                (InputDeviceType.Mouse, 2, Center, Center + Notch, Center - Notch),
                (InputDeviceType.Mouse, 2, Center, Center - Notch, Center + Notch),
            })
            {
                var device = Device(type);
                device.InputState.Axis[axis] = rest;
                var (guid, descriptor) = Recorded(device, axis, press);
                string what = $"{name}: axis {axis} of a device of type {type}, pushed to {press}, recorded as \"{descriptor}\"";
                Assert.False(string.IsNullOrEmpty(descriptor), what);
                var entry = Choice("Axis " + axis, device);
                var place = At(name, device, entry);
                place.Record(guid, descriptor);
                Assert.False(HeldAt(place, device, axis, rest), what + ": held at rest");
                Assert.True(HeldAt(place, device, axis, press), what + ": not held at the press");
                Assert.False(HeldAt(place, device, axis, other), what + ": held the other way");
                Assert.Same(entry, place.Shown());
                device.InputState.Axis[axis] = rest;
            }
        }

        /// <summary>The five Record buttons ask for a press.</summary>
        [Fact]
        public void EveryRecordButtonAsksForAPress()
        {
            string window = ExtrasPageTests.RepoText("PadForge.App", "MainWindow.xaml.cs");
            foreach (string name in new[]
            {
                "GyroAimEngage", "MouseGestureCustomEngage", "MirrorEngage", "LeftTriggerRouteActivator", "RightTriggerRouteActivator",
            })
            {
                int at = window.IndexOf($"pad.{name}RecordRequested += (s, e) =>", StringComparison.Ordinal);
                Assert.True(at > 0, name);
                string handler = window.Substring(at, window.IndexOf("                };", at, StringComparison.Ordinal) - at);
                Assert.Contains("}, asPress: true);", handler);
            }
        }

        /// <summary>A failed read marks a device offline and leaves its state
        /// as it was, so what was held at that moment is held no more.</summary>
        [Fact]
        public void AnOfflineDeviceHoldsNothing()
        {
            var pad = Pad();
            pad.InputState.Buttons[0] = true;
            Assert.True(SourceCoercion.ButtonHeldProvider(pad.InstanceGuidString, "Button 0", Slot));
            pad.IsOnline = false;
            Assert.False(SourceCoercion.ButtonHeldProvider(pad.InstanceGuidString, "Button 0", Slot));
        }

        // ── "(Any Device)" ──────────────────────────────────────────────

        /// <summary>A pick of the "(Any Device)" group acts on every gamepad
        /// of the controller. A mouse and a keyboard have no A, so their
        /// first button is none.</summary>
        [Theory]
        [InlineData(Gyro)]
        [InlineData(Left)]
        [InlineData(Right)]
        [InlineData(Audio)]
        [InlineData(Mouse)]
        public void AnAnyDevicePickReadsEveryGamepadAndNoMouse(string name)
        {
            var first = Pad();
            var second = Pad();
            var others = new[] { Device(InputDeviceType.Mouse), Device(InputDeviceType.Keyboard), Device(InputDeviceType.Joystick) };
            var choice = Choice("Gamepad ButtonA");
            var place = At(name, first, choice);
            place.Pick(choice);
            Assert.False(place.Held());
            foreach (var other in others) other.InputState.Buttons[0] = true;
            Assert.False(place.Held(), "a device outside the gamepad layout answers for A");
            foreach (var pad in new[] { first, second })
            {
                pad.InputState.Buttons[0] = true;
                Assert.True(place.Held(), "a gamepad's A is not heard");
                pad.IsOnline = false;
                Assert.False(place.Held(), "a gamepad that is away is heard");
                pad.IsOnline = true;
                pad.InputState.Buttons[0] = false;
            }
        }

        /// <summary>Whether a text that a file holds for one of the places,
        /// with no device, turns it on. The engine's own pass settles
        /// it.</summary>
        private static bool Settled(string name, string stored, UserDevice pad, UserDevice mouse)
        {
            var im = new InputManager();
            void Pass(string method, params object[] args) => typeof(InputManager).GetMethod(method, Instance).Invoke(im, args);
            void Store(UserDevice device, PadSetting ps)
                => SettingsManager.UserSettings.Items.First(s => s.InstanceGuid == device.InstanceGuid).SetPadSetting(ps);
            switch (name)
            {
                case Gyro:
                    Store(pad, new PadSetting { GyroAimEngageButton = stored });
                    Pass("UpdateGyroEngageStates");
                    return im.GyroEngagedFromButton[Slot];
                case GyroList:
                    Store(pad, new PadSetting { GyroActivation = "Base=Hold,Any," + stored });
                    Pass("UpdateGyroEngageStates");
                    return im.GyroActivationOn[Slot];
                case Left:
                    Store(pad, new PadSetting { LeftTriggerRouteSource = "MaxOfBoth", LeftTriggerRouteActivator = stored });
                    Pass("UpdateTriggerRouteEngageStates");
                    return im.TriggerRouteEngagedLeft[Slot];
                case Right:
                    Store(pad, new PadSetting { RightTriggerRouteSource = "MaxOfBoth", RightTriggerRouteActivator = stored });
                    Pass("UpdateTriggerRouteEngageStates");
                    return im.TriggerRouteEngagedRight[Slot];
                case Audio:
                    im.HapticMirrorEngageConfigProvider = slot => slot == Slot
                        ? new List<(Guid, int, string, string, int)> { (pad.InstanceGuid, 1, "", stored, 0) } : null;
                    Pass("UpdateHapticMirrorEngageStates");
                    return HapticToneService.GetOrCreateEngageCell(Slot, pad.InstanceGuid).Engaged;
                default:
                    var gestures = new MouseGestureSettings
                    {
                        Enabled = true, GestureButtons = 1 << MouseGestureContext.CustomButtonIndex, CustomEngageButton = stored,
                    };
                    Store(mouse, new PadSetting
                    {
                        MouseGestureSettings = new[] { new MouseGestureSettingsEntry { DeviceGuid = mouse.InstanceGuid.ToString(), Settings = gestures } },
                    });
                    im.MouseGestureSettingsProvider = (slot, guid) => (MouseGestureSettings)typeof(InputService)
                        .GetMethod("ResolveMouseGestureSettingsForSlot", BindingFlags.Static | BindingFlags.NonPublic)
                        .Invoke(null, new object[] { slot, guid });
                    Pass("UpdateMouseGestureContexts", mouse, mouse.InputState);
                    Assert.Equal(stored, gestures.CustomEngageButton);
                    return im.MouseGestureContexts[(Slot, mouse.InstanceGuid)].ButtonWasDown[MouseGestureContext.CustomButtonIndex];
            }
        }

        /// <summary>A stick that 7.0.0 stored from "(Any Device)" has no
        /// letter in its text. The gyro read such a stick whole there, so one
        /// at rest holds it, and it stays so until the stick is picked again.
        /// Trigger Routing, the audio and the mouse gestures never heard it
        /// there, and take it once it is pushed past half its way. A trigger
        /// has no letter, and every place takes it once it is
        /// pulled.</summary>
        [Theory]
        [InlineData(Gyro, true)]
        [InlineData(GyroList, true)]
        [InlineData(Left, false)]
        [InlineData(Right, false)]
        [InlineData(Audio, false)]
        [InlineData(Mouse, false)]
        public void AnAnyDeviceStickWithoutTheLetter_KeepsTheGyroAsItWas_AndTheOthersWaitForAPush(string name, bool heldAtRest)
        {
            const string Stick = "Gamepad LeftStickX", Trigger = "Gamepad LeftTrigger";
            var pad = Pad();
            var mouse = Device(InputDeviceType.Mouse);
            bool On(string stored, int axis, int value)
            {
                (pad.InputState.Axis[0], pad.InputState.Axis[2]) = (Rest, 0);
                pad.InputState.Axis[axis] = value;
                return Settled(name, stored, pad, mouse);
            }
            // The audio stays on for the rest of a tick that turned it on, so
            // what holds nothing comes first.
            Assert.Equal((false, false), (On(Stick, 0, 5000), On(Trigger, 2, 0)));
            Assert.Equal((heldAtRest, heldAtRest), (On(Stick, 0, Rest), On(Stick, 0, 34406)));
            Assert.Equal((true, true), (On(Stick, 0, 60000), On(Trigger, 2, 60000)));
        }

        /// <summary>The engine's own passes: the gyro's Activation Button and
        /// an imported activation, and the audio's gate.</summary>
        [Fact]
        public void TheGyroAndTheAudioReadAnAnyDeviceInputOnEveryGamepad()
        {
            Pad(new PadSetting { GyroAimEngageButton = "Gamepad ButtonA", GyroActivation = "Base=Hold,Any,Gamepad ButtonB" });
            var second = Pad();
            var mouse = Device(InputDeviceType.Mouse);
            _im.HapticMirrorEngageConfigProvider = slot => slot == Slot
                ? new List<(Guid, int, string, string, int)> { (second.InstanceGuid, 1, "", "Gamepad ButtonA", 0) } : null;
            var cell = HapticToneService.GetOrCreateEngageCell(Slot, second.InstanceGuid);

            Assert.Equal((false, false, false), Settle());
            mouse.InputState.Buttons[0] = mouse.InputState.Buttons[1] = true;
            Assert.Equal((false, false, false), Settle());
            second.InputState.Buttons[0] = true;
            Assert.Equal((true, false, true), Settle());
            second.InputState.Buttons[1] = true;
            Assert.Equal((true, true, true), Settle());

            (bool Button, bool Activation, bool Audio) Settle()
            {
                foreach (string pass in new[] { "UpdateGyroEngageStates", "UpdateHapticMirrorEngageStates" })
                    typeof(InputManager).GetMethod(pass, Instance).Invoke(_im, null);
                return (_im.GyroEngagedFromButton[Slot], _im.GyroActivationOn[Slot], cell.Engaged);
            }
        }

        /// <summary>A device-free macro entry holds the number its "(Any
        /// Device)" name folds to, and it is answered by the devices the name
        /// is answered on: a gamepad, and a controller that is laid out as
        /// one, by its own numbers. A mouse, a keyboard and a wheel hold the
        /// same numbers and are none.</summary>
        [Theory]
        [InlineData("Gamepad ButtonA")]
        [InlineData("Gamepad RightStick")]
        [InlineData("Gamepad Paddle4")]
        [InlineData("Gamepad DPadLeft")]
        [InlineData("Gamepad LeftStickX")]
        [InlineData("Gamepad RightTrigger")]
        public void AnAnyDeviceMacroTriggerIsAnsweredByGamepadsAlone(string name)
        {
            Assert.True(MacroItem.TryBuildTriggerEntry(Choice(name), out var entry));
            foreach (int type in new[] { InputDeviceType.Mouse, InputDeviceType.Keyboard, InputDeviceType.Joystick })
                HoldAll(Device(type).InputState);
            Assert.False(Fires(), "a device outside the gamepad layout fires it");

            HoldAll(Pad().InputState);
            Assert.True(Fires(), "a gamepad does not fire it");

            void HoldAll(CustomInputState state)
            {
                Array.Fill(state.Buttons, true);
                Array.Fill(state.Axis, 65535);
                state.Povs[0] = 27000;
            }

            bool Fires() => FiresOn(_im, entry);
        }

        private static bool FiresOn(InputManager im, MacroItem.TriggerInputEntry entry)
        {
            object Call(string method, params object[] args) => typeof(InputManager).GetMethod(method, Instance).Invoke(im, args);
            // Each pass of the macros looks its devices up anew.
            typeof(InputManager).GetField("_slotTriggerDeviceSlot", Instance).SetValue(im, -1);
            if (entry.AxisTarget != MacroAxisTarget.None) return (bool)Call("AnySlotDeviceAxisEntryActive", Slot, entry);
            if (!string.IsNullOrEmpty(entry.Pov))
            {
                Assert.True(MacroItem.ParsePovTrigger(entry.Pov, out int hat, out int angle));
                return (bool)Call("AnySlotDevicePovActive", Slot, hat, angle);
            }
            return (bool)Call("AnySlotDeviceButtonDown", Slot, entry.RawButton);
        }

        /// <summary>A controller read by numbers of its own that PadForge
        /// lays out as a gamepad answers by its own numbers.</summary>
        [Theory]
        [InlineData("Gamepad ButtonA", 7, 0)]
        [InlineData("Gamepad DPadUp", 12, 3)]
        [InlineData("Gamepad LeftTrigger", 6, 2)]
        public void APlacedControllerAnswersAnAnyDeviceTriggerByItsOwnNumbers(string name, int own, int number)
        {
            var port = Device(InputDeviceType.Joystick);
            var buttons = new string[GamepadPlacement.ButtonPositions];
            buttons[0] = "Button 7";
            var axes = new string[GamepadPlacement.AxisPositions];
            axes[2] = "Button 6";
            _placements[port.InstanceGuidString] = new GamepadPlacement(buttons, axes, dpad: false, pressureAxes: null,
                dpadButtons: new[] { "Button 12", "Button 13", "Button 14", "Button 15" });
            Assert.True(MacroItem.TryBuildTriggerEntry(Choice(name), out var entry));
            port.InputState.Buttons[number] = true;
            port.InputState.Axis[2] = 65535;
            port.InputState.Povs[0] = 0;
            Assert.False(FiresOn(_im, entry), "another input of the controller fires it");
            port.InputState.Buttons[own] = true;
            Assert.True(FiresOn(_im, entry), "the controller's own input does not fire it");
        }

        /// <summary>The click of a touchpad has no gamepad name, and a
        /// touchpad answers a device-free entry of it.</summary>
        [Fact]
        public void ATouchpadsClickIsAnsweredByATouchpad()
        {
            var pad = Device(InputDeviceType.Touchpad);
            pad.InputState.Buttons[16] = true;
            Assert.True(FiresOn(_im, new MacroItem.TriggerInputEntry { RawButton = 16 }));
        }

        /// <summary>A macro of "(Any Device)" A that consumes its trigger
        /// holds the gamepad's A back and leaves the mouse's left button
        /// alone.</summary>
        [Fact]
        public void AnAnyDeviceTriggerConsumesNoMouseButton()
        {
            var pad = Pad();
            var mouse = Device(InputDeviceType.Mouse);
            Assert.True(MacroItem.TryBuildTriggerEntry(Choice("Gamepad ButtonA"), out var entry));
            var macro = new MacroItem
            {
                PadIndex = Slot, IsEnabled = true, ConsumeTriggerButtons = true, TriggerSource = MacroTriggerSource.InputDevice,
            };
            macro.SetTriggerInputEntries(new List<MacroItem.TriggerInputEntry> { entry });
            _im.MacroSnapshots[Slot] = new[] { macro };
            pad.InputState.Buttons[0] = mouse.InputState.Buttons[0] = true;
            try
            {
                _im.RebuildConsumedTriggerSources();
                Assert.True(InputManager.IsSourceSuppressedPostpone(Slot, pad.InstanceGuidString, "Button 0"));
                Assert.True(InputManager.IsSourceSuppressedPostpone(Slot, "", "Gamepad ButtonA"));
                Assert.False(InputManager.IsSourceSuppressedPostpone(Slot, mouse.InstanceGuidString, "Button 0"));
            }
            finally
            {
                pad.InputState.Buttons[0] = mouse.InputState.Buttons[0] = false;
                _im.MacroSnapshots[Slot] = null;
                _im.RebuildConsumedTriggerSources();
            }
        }

        /// <summary>A controller PadForge lays out as a gamepad and reads by
        /// numbers of its own: its A is its Button 7 and its left trigger its
        /// Axis 4, which are a gamepad's Start and right stick.</summary>
        private UserDevice Port()
        {
            var port = Device(InputDeviceType.Joystick);
            var buttons = new string[GamepadPlacement.ButtonPositions];
            buttons[0] = "Button 7";
            var axes = new string[GamepadPlacement.AxisPositions];
            axes[2] = "Axis 4";
            _placements[port.InstanceGuidString] = new GamepadPlacement(buttons, axes, dpad: true, pressureAxes: null);
            return port;
        }

        private static bool Held(UserDevice device, string descriptor)
            => InputManager.IsSourceSuppressedPostpone(Slot, device?.InstanceGuidString ?? "", descriptor);

        /// <summary>A macro that consumes its trigger holds back the input the
        /// trigger read, on a controller with numbers of its own too, whether
        /// the trigger names it by the gamepad's name or by the controller's
        /// number. The controller's rows name that input by its own number and
        /// the "(Any Device)" rows by either. The input that has the gamepad's
        /// number there is another one and goes on, and so does the control
        /// that has the controller's number on a gamepad.</summary>
        [Theory]
        [InlineData("button", false)]
        [InlineData("button", true)]
        [InlineData("zone", false)]
        [InlineData("zone", true)]
        public void AConsumedTriggerHoldsBackTheInputItReadOnAPlacedController(string kind, bool named)
        {
            var port = Port();
            bool zone = kind == "zone";
            var (name, own, another, stranger) = zone
                ? ("Gamepad LeftTrigger", "Axis 4", "Axis 2", "Gamepad RightStickY")
                : ("Gamepad ButtonA", "Button 7", "Button 0", "Gamepad ButtonStart");
            MacroItem.TriggerInputEntry entry;
            if (zone)
                entry = new MacroItem.TriggerInputEntry
                {
                    DeviceGuid = named ? port.InstanceGuid : Guid.Empty,
                    SourceDescriptor = BoundedReads.Between(20, 80, false, false, name),
                };
            else if (named) entry = new MacroItem.TriggerInputEntry { DeviceGuid = port.InstanceGuid, RawButton = 7 };
            else Assert.True(MacroItem.TryBuildTriggerEntry(Choice(name), out entry));
            var macro = new MacroItem
            {
                PadIndex = Slot, IsEnabled = true, ConsumeTriggerButtons = true, TriggerSource = MacroTriggerSource.InputDevice,
            };
            macro.SetTriggerInputEntries(new List<MacroItem.TriggerInputEntry> { entry });
            _im.MacroSnapshots[Slot] = new[] { macro };
            try
            {
                port.InputState.Axis[4] = 0;
                _im.RebuildConsumedTriggerSources();
                Assert.False(Held(port, own), "the input at rest is held back");

                port.InputState.Buttons[7] = true;
                port.InputState.Axis[4] = 32768;
                _im.RebuildConsumedTriggerSources();
                Assert.True(Held(port, own), "the controller's own row keeps the input");
                Assert.True(Held(port, name), "a read of the name on the controller keeps the input");
                Assert.True(Held(null, name), "the row of any device's name keeps the input");
                Assert.True(Held(null, own), "the row of any device's number keeps the input");
                Assert.False(Held(port, another), "another input of the controller is lost");
                Assert.False(Held(null, another), "another input of any device is lost");
                Assert.False(Held(null, stranger), "another control of any device is lost");
            }
            finally
            {
                port.InputState.Buttons[7] = false;
                _im.MacroSnapshots[Slot] = null;
                _im.RebuildConsumedTriggerSources();
            }
        }

        // ── A layer's second input and Previous ─────────────────────────

        private static MappingSet Layers(params ShiftActivator[] activators)
        {
            var set = new MappingSet();
            foreach (string layer in new[] { "One", "Two" })
                set.ShiftActivators.Add(new ShiftActivator { LayerMask = layer, LayerName = layer, Mode = "Passive" });
            set.ShiftActivators.AddRange(activators);
            SettingsManager.SlotMappingSets[Slot] = set;
            return set;
        }

        /// <summary>One frame: a pass for each device of the slot.</summary>
        private static string Layer(MappingSet set, params UserDevice[] devices)
        {
            string layer = null;
            foreach (var ud in devices) layer = InputManager.ResolveActiveLayerMask(Slot, set, ud.InputState, ud.InstanceGuidString);
            return layer;
        }

        /// <summary>A layer button holds back the input it reads on a
        /// controller with numbers of its own, by whichever name it was picked
        /// and with or without the controller. The rows that read the input go
        /// quiet by its number and by its name, and the rows of the two inputs
        /// that share a number with it go on.</summary>
        [Theory]
        [InlineData("Gamepad ButtonA", false)]
        [InlineData("Gamepad ButtonA", true)]
        [InlineData("Button 7", false)]
        [InlineData("Button 7", true)]
        public void ALayerButtonHoldsBackTheInputItReadsOnAPlacedController(string button, bool named)
        {
            var port = Port();
            var set = Layers(new ShiftActivator
            {
                DeviceGuid = named ? port.InstanceGuidString : "", Descriptor = button, Kind = "Button", Mode = "Hold",
                LayerMask = "Held", LayerName = "Held",
            });
            Assert.Equal("Base", Layer(set, port));
            Assert.False(Held(port, "Button 7"), "the input at rest is held back");

            port.InputState.Buttons[7] = true;
            Assert.Equal("Held", Layer(set, port));
            foreach (var row in new[] { port, null })
            {
                string whose = row == null ? "any device's " : "the controller's ";
                Assert.True(Held(row, "Button 7"), whose + "row keeps the input by its number");
                Assert.True(Held(row, "Gamepad ButtonA"), whose + "row keeps the input by its name");
                Assert.False(Held(row, "Button 0"), whose + "row of another input is lost");
                Assert.False(Held(row, "Gamepad ButtonStart"), whose + "row of another control is lost");
            }
        }

        /// <summary>With a gamepad beside such a controller, an "(Any Device)"
        /// layer button holds back its control on both. A row of any device's
        /// number is held back for the controller that is pressed, since the
        /// number is another control on the other one.</summary>
        [Theory]
        [InlineData("Gamepad ButtonA", true)]
        [InlineData("Gamepad ButtonA", false)]
        [InlineData("Gamepad LeftTrigger", true)]
        [InlineData("Gamepad LeftTrigger", false)]
        public void AnAnyDeviceLayerButtonGoesByTheNumberOnThePressedController(string name, bool onThePort)
        {
            var port = Port();
            var pad = Pad();
            bool trigger = name == "Gamepad LeftTrigger";
            var (own, usual) = trigger ? ("Axis 4", "Axis 2") : ("Button 7", "Button 0");
            var set = Layers(new ShiftActivator
            {
                DeviceGuid = "", Descriptor = name, Kind = trigger ? "Axis" : "Button", Mode = "Hold",
                LayerMask = "Held", LayerName = "Held",
            });
            Assert.Equal("Base", Layer(set, port, pad));

            var pressed = onThePort ? port : pad;
            if (trigger) pressed.InputState.Axis[onThePort ? 4 : 2] = 65535;
            else pressed.InputState.Buttons[onThePort ? 7 : 0] = true;
            Assert.Equal("Held", Layer(set, port, pad));
            Assert.True(Held(null, name));
            Assert.Equal((onThePort, !onThePort), (Held(null, own), Held(null, usual)));
            Assert.Equal((true, false), (Held(port, own), Held(port, usual)));
            Assert.Equal((false, true), (Held(pad, own), Held(pad, usual)));
        }

        /// <summary>A chord of a keyboard's key and "(Any Device)" A opens by
        /// the A of any gamepad. The keyboard's own first button is no A. The
        /// layer holds back the A that opened it.</summary>
        [Fact]
        public void AnAnyDeviceSecondInputOpensTheChordOnAnyGamepad()
        {
            var keyboard = Device(InputDeviceType.Keyboard);
            var first = Pad();
            var second = Pad();
            var set = Layers(new ShiftActivator
            {
                DeviceGuid = keyboard.InstanceGuidString, Descriptor = "Button 65", Kind = "Chord", Mode = "Hold",
                ChordSecondDescriptor = "Gamepad ButtonA", LayerMask = "Chord", LayerName = "Chord",
            });
            string Now() => Layer(set, keyboard, first, second);

            keyboard.InputState.Buttons[65] = keyboard.InputState.Buttons[0] = true;
            Assert.Equal("Base", Now());
            keyboard.InputState.Buttons[0] = false;
            foreach (var pad in new[] { first, second })
            {
                pad.InputState.Buttons[0] = true;
                Assert.Equal("Chord", Now());
                Assert.True(InputManager.IsSourceSuppressedPostpone(Slot, pad.InstanceGuidString, "Button 0"));
                Assert.False(InputManager.IsSourceSuppressedPostpone(Slot, keyboard.InstanceGuidString, "Button 0"));
                pad.InputState.Buttons[0] = false;
                Assert.Equal("Base", Now());
            }
        }

        /// <summary>A chord saved with a numbered second input and no device
        /// reads the first input's device.</summary>
        [Fact]
        public void ANumberedSecondInputWithoutADeviceIsTheFirstInputsDevice()
        {
            var own = Pad();
            var other = Pad();
            var set = Layers(new ShiftActivator
            {
                DeviceGuid = own.InstanceGuidString, Descriptor = "Button 4", Kind = "Chord", Mode = "Hold",
                ChordSecondDescriptor = "Button 5", LayerMask = "Chord", LayerName = "Chord",
            });
            own.InputState.Buttons[4] = other.InputState.Buttons[5] = true;
            Assert.Equal("Base", Layer(set, own, other));
            own.InputState.Buttons[5] = true;
            Assert.Equal("Chord", Layer(set, own, other));
        }

        /// <summary>"(Any Device)" B as Previous steps a Cycle back from any
        /// gamepad when Next is a keyboard's key, and the keyboard's own
        /// second button does not.</summary>
        [Fact]
        public void AnAnyDevicePreviousStepsBackOnAnyGamepad()
        {
            var keyboard = Device(InputDeviceType.Keyboard);
            var first = Pad();
            var second = Pad();
            var set = Layers(new ShiftActivator
            {
                DeviceGuid = keyboard.InstanceGuidString, Descriptor = "Button 65", Kind = "Button", Mode = "Cycle",
                CycleLayers = "One|Two", CyclePrevDescriptor = "Gamepad ButtonB", LayerMask = "Cycle", LayerName = "Cycle",
            });
            string Tap(UserDevice device, int button)
            {
                device.InputState.Buttons[button] = true;
                Layer(set, keyboard, first, second);
                device.InputState.Buttons[button] = false;
                return Layer(set, keyboard, first, second);
            }

            Assert.Equal("One", Tap(keyboard, 65));
            Assert.Equal("Two", Tap(keyboard, 65));
            Assert.Equal("Two", Tap(keyboard, 1));
            Assert.Equal("One", Tap(second, 1));
            Assert.Equal("Two", Tap(keyboard, 65));
            Assert.Equal("One", Tap(first, 1));
        }

        // ── A gate on an "(Any Device)" row ─────────────────────────────

        /// <summary>An "(Any Device)" row whose Only While names a gamepad's
        /// stick is read on a gamepad alone, with the prefix as without
        /// it.</summary>
        [Fact]
        public void AnAnyDeviceRowGatedByAStickIsReadOnAGamepadAlone()
        {
            var set = new MappingSet();
            set.Rows.Add(new MappingRow
            {
                Target = "ButtonB", LayerMask = "Base",
                Sources = new List<MappingSource> { new() { Kind = "Direct", Descriptor = "Button 3", GateDescriptor = "HGamepad LeftStickX" } },
            });
            SettingsManager.SlotMappingSets[Slot] = set;
            foreach (var (type, expected) in new[] { (InputDeviceType.Joystick, false), (InputDeviceType.Gamepad, true) })
            {
                var device = Device(type);
                device.InputState.Buttons[3] = true;
                device.InputState.Axis[0] = 65535;
                Assert.Equal(expected, Pressed(device));
                device.InputState.Axis[0] = Rest;
                Assert.False(Pressed(device));
            }

            bool Pressed(UserDevice device)
            {
                const BindingFlags Statics = BindingFlags.Static | BindingFlags.NonPublic;
                typeof(InputManager).GetMethod("BeginFrameMultiSourceTracking", Statics).Invoke(null, null);
                object[] args = { device.InputState, set, device.InstanceGuidString, 50, Slot, new Gamepad() };
                typeof(InputManager).GetMethod("ApplyMappingSetToGamepad", Statics).Invoke(null, args);
                return ((Gamepad)args[5]).IsButtonPressed(Gamepad.B);
            }
        }
    }
}
