using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.Engine.RemoteLink;
using PadForge.Resources.Strings;
using PadForge.Services;
using PadForge.Services.Automation;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Force Raw Joystick Mode reads a gamepad by the joystick's own numbers.
    /// The input list of a mapping row holds those numbers then, the ones the
    /// Devices page shows, on this PC and on a linked one. SDL's gamepad
    /// positions, which the device's object list names, press nothing in that
    /// mode. A macro, a script and the assistant name a device's inputs as
    /// that list does.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class ForceRawInputListTests : IDisposable
    {
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;

        public ForceRawInputListTests() => SettingsManager.UserDevices = new DeviceCollection();

        public void Dispose() => SettingsManager.UserDevices = _devices;

        private static int[] To(int last) => Enumerable.Range(0, last + 1).ToArray();

        /// <summary>A pad SDL opened as a gamepad. A DualSense has thirteen raw
        /// buttons, the mute button at 12, and its touchpad's click is the
        /// gamepad's position 16.</summary>
        private static UserDevice Pad(bool forceRaw, int rawButtons = 13, int rawAxes = 6, bool extras = false, bool online = true)
        {
            var positions = To(10).Append(16).ToArray();
            var pad = new SdlDeviceWrapper();
            GC.SuppressFinalize(pad);
            foreach (var (name, value) in new (string, object)[]
            {
                ("GameController", new IntPtr(1)), ("VendorId", (ushort)0x054C), ("ProductId", (ushort)0x0CE6), ("Name", "DualSense"),
                ("NumAxes", 6), ("NumButtons", 22), ("NumHats", 1), ("RawButtonCount", rawButtons), ("RawAxisCount", rawAxes),
                ("HasExtraGenericAxes", extras), ("SupportedButtonIndices", positions), ("SupportedAxisIndices", To(5)),
                ("JoystickType", SDL3.SDL.SDL_JoystickType.SDL_JOYSTICK_TYPE_GAMEPAD),
            })
                typeof(SdlDeviceWrapper).GetProperty(name).SetValue(pad, value);
            DeviceObjectItem Object(int index, Guid type, DeviceObjectTypeFlags kind, string name)
                => new() { InputIndex = index, ObjectTypeGuid = type, ObjectType = kind, Name = name };
            return new UserDevice
            {
                InstanceGuid = Guid.NewGuid(), VendorId = 0x054C, ProdId = 0x0CE6, ProductName = "DualSense", CapType = InputDeviceType.Gamepad,
                SdlGuid = "030057564c050000e60c000000006800", IsOnline = online, Device = online ? pad : null, ForceRawJoystickMode = forceRaw,
                RawButtonCount = Math.Max(22, rawButtons), RawAxisCount = Math.Max(6, rawAxes), HasExtraGenericAxes = extras,
                CapAxeCount = 6, CapButtonCount = positions.Length, CapPovCount = 1, CapButtonIndices = positions, CapAxisIndices = To(5),
                DeviceObjects = To(5).Select(i => Object(i, ObjectGuid.ZAxis, DeviceObjectTypeFlags.AbsoluteAxis, "Axis " + i))
                    .Append(Object(0, ObjectGuid.PovController, DeviceObjectTypeFlags.PointOfViewController, "D-Pad"))
                    .Concat(positions.Select(i => Object(i, ObjectGuid.Button, DeviceObjectTypeFlags.PushButton, "Button " + i))).ToArray(),
            };
        }

        /// <summary>The pad with the names SDL's gamepad positions have.</summary>
        private static UserDevice WithNames(UserDevice pad)
        {
            foreach (var o in pad.DeviceObjects)
                if (!o.IsPov) o.Name = o.IsButton ? GamepadObjectNames.Button(o.InputIndex) : GamepadObjectNames.Axis(o.InputIndex);
            return pad;
        }

        /// <summary>A linked PC's device as this PC has it, added to the
        /// devices.</summary>
        private static UserDevice Linked(RemotePeerDeviceInfo info)
        {
            info.PeerFingerprintHex = "AB12";
            var ud = new UserDevice();
            ud.LoadFromExternalDevice(new RemotePeerDevice(info));
            ud.InstanceGuid = Guid.NewGuid();
            ud.IsOnline = true;
            SettingsManager.UserDevices.Items.Add(ud);
            return ud;
        }

        /// <summary>The name the input list gives an input.</summary>
        private static string ListName(UserDevice ud, string descriptor)
            => MappingDisplayResolver.BuildInputChoices(ud).SingleOrDefault(c => c.Descriptor == descriptor)?.DisplayName;

        /// <summary>The name the assistant gives an input that was pressed.</summary>
        private static string Pressed(UserDevice ud, string kind, int index)
            => ((InputResult)typeof(AssistantTools).GetMethod("Found", BindingFlags.NonPublic | BindingFlags.Static)
                .Invoke(null, new object[] { ud, kind, index, 1 })).Name?.Text;

        /// <summary>The numbers a list offers of one kind.</summary>
        private static int[] Listed(UserDevice ud, string kind)
            => MappingDisplayResolver.BuildInputChoices(ud).Where(c => c.Descriptor.StartsWith(kind + " ", StringComparison.Ordinal))
                .Select(c => int.Parse(c.Descriptor[(kind.Length + 1)..])).ToArray();

        [Fact]
        public void TheList_HoldsTheNumbersTheModeReads()
        {
            var pad = Pad(forceRaw: true);
            Assert.Equal(To(12), Listed(pad, "Button"));
            Assert.Equal(To(5), Listed(pad, "Axis"));
            var choices = MappingDisplayResolver.BuildInputChoices(pad);
            Assert.Equal(string.Format(Strings.Instance.DevObj_Button, 12), choices.Single(c => c.Descriptor == "Button 12").DisplayName);
            Assert.Equal(4, choices.Count(c => c.Descriptor.StartsWith("POV 0 ", StringComparison.Ordinal)));

            // The mode off, the gamepad's positions.
            var off = Pad(forceRaw: false);
            Assert.Equal(To(10).Append(16), Listed(off, "Button"));
            Assert.Equal(To(5), Listed(off, "Axis"));
        }

        /// <summary>A DualShock 3 has ten axes past the sticks and triggers that
        /// the mode reads. A Wii Remote's camera axes have a reader of their
        /// own, and the mode reads its first six.</summary>
        [Fact]
        public void ItsAxes_AreTheOnesTheModeReads()
        {
            Assert.Equal(To(15), Listed(Pad(forceRaw: true, rawAxes: 16, extras: true), "Axis"));
            Assert.Equal(To(5), Listed(Pad(forceRaw: true, rawAxes: 10), "Axis"));
            // A pad with one stick has two.
            Assert.Equal(To(1), Listed(Pad(forceRaw: true, rawAxes: 2), "Axis"));
        }

        /// <summary>A pad that is away lists what the Devices page shows for
        /// it, from its record, with its object list or without one.</summary>
        [Fact]
        public void APadThatIsAway_ListsWhatTheDevicesPageShows()
        {
            var pad = Pad(forceRaw: true, online: false);
            Assert.Equal(InputService.ResolveButtonIndices(pad), Listed(pad, "Button"));
            pad.DeviceObjects = null;
            Assert.Equal(InputService.ResolveButtonIndices(pad), Listed(pad, "Button"));
            Assert.Equal(To(5), Listed(pad, "Axis"));
            Assert.Equal(4, MappingDisplayResolver.BuildInputChoices(pad).Count(c => c.Descriptor.StartsWith("POV 0 ", StringComparison.Ordinal)));
        }

        /// <summary>A phone's pad has one set of numbers, with the mode on or
        /// off. The names that read a whole stick are for a gamepad's own
        /// layout, and the mode leaves them out.</summary>
        [Fact]
        public void APadWithNumbersOfItsOwn_KeepsItsList()
        {
            string[] List(bool forceRaw)
            {
                var phone = new WebControllerDevice("c1", "Pixel 9");
                phone.SetCustomSurface(new[] { 0, 1 }, new[] { 0, 3, 15 }, false);
                var ud = new UserDevice();
                ud.LoadFromExternalDevice(phone);
                ud.IsOnline = true;
                ud.ForceRawJoystickMode = forceRaw;
                return MappingDisplayResolver.BuildInputChoices(ud).Select(c => c.Descriptor)
                    .Where(d => d.StartsWith("Axis ", StringComparison.Ordinal) || d.StartsWith("Button ", StringComparison.Ordinal)
                        || d.StartsWith("POV ", StringComparison.Ordinal)).ToArray();
            }
            Assert.Contains("Button 15", List(false));
            Assert.Equal(List(false), List(true));
        }

        /// <summary>A macro names the pad's inputs by the numbers the mode
        /// reads: its trigger, while it is recorded and after, a variable of
        /// its expressions, and the axis an action follows.</summary>
        [Fact]
        public void AMacro_NamesTheNumbersTheModeReads()
        {
            var s = Strings.Instance;
            var pad = Pad(forceRaw: true);
            pad.DeviceObjects.Single(o => o.IsButton && o.InputIndex == 4).Name = "Left Shoulder";
            pad.DeviceObjects.Single(o => o.IsAxis && o.InputIndex == 2).Name = "Left Trigger";
            SettingsManager.UserDevices.Items.Add(pad);
            var recorded = typeof(InputService).GetMethod("ResolveDeviceObjects", BindingFlags.NonPublic | BindingFlags.Static);
            void Named(string button, string axis)
            {
                var macro = new MacroItem { TriggerInputs = "in:" + pad.InstanceGuid + ":btn:4" };
                Assert.EndsWith(": " + button, macro.TriggerInputItems.Single().Label);
                Assert.Contains(button, macro.TriggerDisplayText);
                var variable = new MacroExpressionVariable { Source = MacroTriggerSource.InputDevice, DeviceGuid = pad.InstanceGuid, RawButton = 4 };
                Assert.EndsWith(button, variable.DisplaySummary);
                var objects = (DeviceObjectItem[])recorded.Invoke(null, new object[] { pad.InstanceGuid });
                Assert.Equal(button, MacroItem.ButtonLabel(objects.Single(o => o.IsButton && o.InputIndex == 4), 4));
                Assert.Equal(axis, PadForge.Views.PadPage.AxesOf(pad).Single(a => a.InputIndex == 2).DisplayName);
            }

            Named(string.Format(s.DevObj_Button, 4), string.Format(s.DevObj_AxisN, 2));
            Assert.Equal(16, PadForge.Views.PadPage.AxesOf(Pad(forceRaw: true, rawAxes: 16, extras: true)).Count);
            pad.ForceRawJoystickMode = false;
            Named(s.DevObj_LeftShoulder, s.DevObj_LeftTrigger);
            Assert.Null(PadForge.Views.PadPage.AxesOf(null));
        }

        /// <summary>A profile's shortcut names an input as the input list of
        /// its pad does, connected or away: by the joystick's number under the
        /// mode, and by the gamepad's control with the mode off.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AProfilesShortcut_NamesTheNumbersTheModeReads(bool online)
        {
            var s = Strings.Instance;
            var pad = WithNames(Pad(forceRaw: true, online: online));
            SettingsManager.UserDevices.Items.Add(pad);
            TriggerButtonEntry Button(int index) => new() { ButtonIndex = index, DeviceInstanceGuid = pad.InstanceGuid };
            var row = new ProfileShortcutViewModel(new GlobalMacroData
            {
                TriggerDeviceGuid = pad.InstanceGuid,
                TriggerEntries = new[]
                {
                    Button(4), Button(12),
                    new TriggerButtonEntry { IsAxis = true, AxisIndex = 2, AxisDirection = AxisTriggerDirection.Positive, DeviceInstanceGuid = pad.InstanceGuid },
                },
            }, null, null);
            string[] Keys() => row.ComboParts.Select(p => p.Name).ToArray();
            Assert.Equal(string.Format(s.DevObj_Button, 4), ListName(pad, "Button 4"));
            Assert.Equal(new[] { ListName(pad, "Button 4"), ListName(pad, "Button 12"), ListName(pad, "Axis 2") + " +" }, Keys());

            pad.ForceRawJoystickMode = false;
            // The pad has no control at the gamepad's position 12.
            Assert.Equal(new[] { s.DevObj_LeftShoulder, string.Format(s.DevObj_Button, 12), s.DevObj_LeftTrigger + " +" }, Keys());
        }

        /// <summary>A profile's shortcut names every input as the input list of
        /// its device does: a joystick's and a wheel's by the list's numbers,
        /// a gamepad's, a mouse's and a keyboard's by their names, and a phrase
        /// said into a pad as a phrase. So it does while the device is away,
        /// and when its record has no object list, as an early PadForge saved
        /// it.</summary>
        [Theory]
        [InlineData("connected")]
        [InlineData("away")]
        [InlineData("away without an object list")]
        public void AProfilesShortcut_NamesEveryInputAsTheListDoes(string how)
        {
            UserDevice Device(int type, int axes, int buttons, int hats = 0, int[] keys = null) => Linked(new RemotePeerDeviceInfo
            {
                Name = "Device " + type, InputDeviceType = type, NumAxes = axes, NumButtons = buttons, NumHats = hats, SupportedButtonIndices = keys,
            });
            var pads = new[] { WithNames(Pad(forceRaw: false)), WithNames(Pad(forceRaw: true)) };
            foreach (var pad in pads) SettingsManager.UserDevices.Items.Add(pad);
            var numbered = new[]
            {
                Device(InputDeviceType.Joystick, 8, 12, 1), Device(InputDeviceType.Driving, 4, 20, 1), Device(InputDeviceType.Flight, 6, 12, 1),
            };
            var mouse = Device(InputDeviceType.Mouse, 3, 5);
            var keyboard = Device(InputDeviceType.Keyboard, 0, 256, keys: To(254).Skip(1).ToArray());

            string[] ways = { "Up", "Right", "Down", "Left" };
            (string Input, string Name)[] Inputs(UserDevice ud) => MappingDisplayResolver.BuildInputChoices(ud)
                .Where(c => c.Descriptor.Split(' ')[0] is "Button" or "Axis" or "POV" || c.Descriptor == SourceCoercion.AnyVoicePhraseDescriptor)
                .Select(c => (c.Descriptor, c.DisplayName)).ToArray();
            string[] Keys(UserDevice ud, (string Input, string Name)[] inputs) => new ProfileShortcutViewModel(new GlobalMacroData
            {
                TriggerDeviceGuid = ud.InstanceGuid,
                TriggerEntries = inputs.Select(i => i.Input.Split(' ')).Select(i => new TriggerButtonEntry
                {
                    DeviceInstanceGuid = ud.InstanceGuid,
                    ButtonIndex = i[0] == "Button" ? int.Parse(i[1]) : i[0] == "Any" ? SourceCoercion.VoicePhraseButtonBase : -1,
                    IsAxis = i[0] == "Axis",
                    AxisIndex = i[0] == "Axis" ? int.Parse(i[1]) : 0,
                    PovIndex = i[0] == "POV" ? int.Parse(i[1]) : -1,
                    PovAngle = i[0] == "POV" ? Array.IndexOf(ways, i[2]) * 9000 : -1,
                }).ToArray(),
            }, null, null).ComboParts.Select(p => p.Name).ToArray();

            Assert.All(pads, pad => Assert.Contains(Inputs(pad), i => i.Input == SourceCoercion.AnyVoicePhraseDescriptor));
            foreach (var ud in numbered.Concat(pads).Append(mouse).Append(keyboard))
            {
                var inputs = Inputs(ud);
                if (how != "connected") { ud.IsOnline = false; ud.Device = null; }
                if (how == "away without an object list") ud.DeviceObjects = null;
                // A mouse's and a keyboard's names are the same for every one
                // of them. What else has no object list has the names its list
                // gives it then.
                if (ud == mouse || ud == keyboard) Assert.Equal(inputs, Inputs(ud));
                else inputs = Inputs(ud);
                Assert.True(inputs.Length >= 8, ud.ProductName + " lists " + inputs.Length);
                Assert.Equal(inputs.Select(i => i.Input.StartsWith("Axis", StringComparison.Ordinal) ? i.Name + " +" : i.Name), Keys(ud, inputs));
            }
        }

        /// <summary>A device of a kind that names its inputs, without an object
        /// list, is listed by plain numbers. A gamepad has a gamepad's names
        /// then, past its eleven buttons and its D-pad the numbers.</summary>
        [Theory]
        [InlineData(InputDeviceType.Nfc)]
        [InlineData(InputDeviceType.ConsumerControl)]
        [InlineData(InputDeviceType.Microphone)]
        [InlineData(InputDeviceType.HandheldButtons)]
        [InlineData(InputDeviceType.HeadTracker)]
        [InlineData(InputDeviceType.Tablet)]
        [InlineData(InputDeviceType.VrController)]
        [InlineData(InputDeviceType.LogitechGKeys)]
        [InlineData(InputDeviceType.KeyboardScreenKeys)]
        [InlineData(InputDeviceType.NovintFalcon)]
        [InlineData(InputDeviceType.GameTelemetry)]
        [InlineData(InputDeviceType.TwitchChat)]
        [InlineData(InputDeviceType.Program)]
        [InlineData(InputDeviceType.Gamepad)]
        public void WithoutAnObjectList_OnlyAGamepadHasAGamepadsNames(int type)
        {
            var s = Strings.Instance;
            var ud = new UserDevice { InstanceGuid = Guid.NewGuid(), CapType = type, CapAxeCount = 7, CapButtonCount = 12, CapPovCount = 2 };
            Assert.False(MappingDisplayResolver.UseRawNumberedNaming(ud));
            string[] ways = { "Up", "Right", "Down", "Left" };
            var numbered = To(6).Select(i => "Axis " + i).Concat(To(11).Select(i => "Button " + i))
                .Concat(To(1).SelectMany(hat => ways.Select(way => $"POV {hat} {way}"))).ToArray();
            string[] names =
            [
                s.DevObj_LeftStickX, s.DevObj_LeftStickY, s.DevObj_LeftTrigger, s.DevObj_RightStickX, s.DevObj_RightStickY, s.DevObj_RightTrigger, "Axis 6",
                "A", "B", "X", "Y", s.DevObj_LeftShoulder, s.DevObj_RightShoulder, s.DevObj_Back, s.DevObj_Start,
                s.DevObj_LeftStickButton, s.DevObj_RightStickButton, s.DevObj_Guide, "Button 11",
                .. ways.Select(way => s.DevObj_DPad + " " + way), .. ways.Select(way => "POV 1 " + way),
            ];
            Assert.Equal(numbered.Zip(type == InputDeviceType.Gamepad ? names : numbered),
                MappingDisplayResolver.BuildInputChoices(ud).Where(c => numbered.Contains(c.Descriptor)).Select(c => (c.Descriptor, c.DisplayName)));
        }

        /// <summary>The switch of Force Raw Joystick Mode gives a pad's inputs
        /// other names. A macro's trigger, the list of its inputs, a variable
        /// of its expression and a profile's shortcut show them at once, both
        /// ways.</summary>
        [Fact]
        public void TheModesSwitch_NamesMacrosAndShortcutsAgain()
        {
            var s = Strings.Instance;
            var pad = WithNames(Pad(forceRaw: false));
            SettingsManager.UserDevices.Items.Add(pad);
            var vm = new MainViewModel();
            var service = new InputService(vm);
            var macro = new MacroItem { TriggerInputs = $"in:{pad.InstanceGuid}:btn:4|in:{pad.InstanceGuid}:ax:LeftTrigger:0:0:50:0" };
            var variable = new MacroExpressionVariable { Source = MacroTriggerSource.InputDevice, DeviceGuid = pad.InstanceGuid, RawButton = 4 };
            macro.TriggerExpressionVariables.Add(variable);
            vm.Pads[2].Macros.Add(macro);
            var shortcut = new ProfileShortcutViewModel(new GlobalMacroData
            {
                TriggerDeviceGuid = pad.InstanceGuid,
                TriggerEntries = new[] { new TriggerButtonEntry { ButtonIndex = 4, DeviceInstanceGuid = pad.InstanceGuid } },
            }, null, null);
            vm.Settings.ProfileShortcuts.Add(shortcut);

            // A page reads a text again when its row says that it changed.
            var shown = new SortedDictionary<string, string>();
            void Shows(System.ComponentModel.INotifyPropertyChanged row, string property, Func<string> text)
            {
                shown[property] = text();
                row.PropertyChanged += (_, e) => { if (e.PropertyName == property) shown[property] = text(); };
            }
            Shows(macro, nameof(MacroItem.TriggerDisplayText), () => macro.TriggerDisplayText);
            Shows(macro, nameof(MacroItem.TriggerInputItems), () => string.Join(", ", macro.TriggerInputItems.Select(i => i.Label)));
            Shows(variable, nameof(MacroExpressionVariable.DisplaySummary), () => variable.DisplaySummary);
            Shows(shortcut, nameof(ProfileShortcutViewModel.ComboParts), () => shortcut.ComboParts.Single().Name);
            Shows(shortcut, nameof(ProfileShortcutViewModel.ButtonComboDisplay), () => shortcut.ButtonComboDisplay);
            void Named(string button, string axis)
            {
                Assert.All(shown, text => Assert.Contains(button, text.Value));
                Assert.Contains(axis, shown[nameof(MacroItem.TriggerDisplayText)]);
                Assert.Contains(axis, shown[nameof(MacroItem.TriggerInputItems)]);
            }

            Named(s.DevObj_LeftShoulder, s.DevObj_LeftTrigger);
            pad.ForceRawJoystickMode = true;
            service.RefreshInputNames();
            Named(string.Format(s.DevObj_Button, 4), string.Format(s.DevObj_AxisN, 2));
            pad.ForceRawJoystickMode = false;
            service.RefreshInputNames();
            Named(s.DevObj_LeftShoulder, s.DevObj_LeftTrigger);
        }

        /// <summary>A program, a script and the assistant get the device by the
        /// numbers the mode reads, connected or away: its controls, how many
        /// there are, and the input that was pressed. A joystick's numbers do
        /// not say which axis is a trigger, so none comes with a rest.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TheAutomation_NamesTheNumbersTheModeReads(bool online)
        {
            var pad = WithNames(Pad(forceRaw: true, online: online));
            string[] Controls() => AutomationDevices.Caps(pad, ScriptNames.Of(pad)).TakeWhile(r => r.Contains(" script=")).ToArray();
            var buttons = InputService.ResolveButtonIndices(pad);
            Assert.Multiple(
                () => Assert.Equal(To(5).Select(i => $"axis index={i} name=\"Axis {i}\" script=Axis{i}")
                        .Concat(buttons.Select(i => $"button index={i} name=\"Button {i}\" script=Button{i}"))
                        .Append("hat index=0 name=\"POV 0\" script=Hat0"),
                    Controls()),
                () => Assert.Equal(string.Join(", ", buttons.Select(i => "Button" + i).Concat(To(5).Select(i => "Axis" + i)).Append("Hat0")),
                    ScriptNames.List(pad)),
                () => Assert.Contains($" buttons={buttons.Length} axes=6 sliders=0 hats=1 ", AutomationDevices.Row(pad)),
                () =>
                {
                    var summary = (DeviceSummary)typeof(AssistantTools).GetMethod("Summarize", BindingFlags.NonPublic | BindingFlags.Static)
                        .Invoke(null, new object[] { pad });
                    Assert.Equal((buttons.Length, 6, 0, 1), (summary.Buttons, summary.Axes, summary.Sliders, summary.Hats));
                },
                () => Assert.Equal(("Button 4", "Axis 2"), (Pressed(pad, "button", 4), Pressed(pad, "axis", 2))));

            // The mode off, the gamepad's positions with its triggers' rest.
            pad.ForceRawJoystickMode = false;
            Assert.Equal(6 + 12 + 1, Controls().Length);
            Assert.Contains("axis index=2 name=\"Left Trigger\" rest=0 script=LeftTrigger", Controls());
            Assert.Contains("button index=16 name=\"Touchpad Click\" script=" + ScriptNames.Of(pad).Single(c => c.Kind == 'b' && c.Index == 16).Name, Controls());
            Assert.Contains(" buttons=12 axes=6 sliders=0 hats=1 ", AutomationDevices.Row(pad));
            Assert.Equal(("Left Shoulder", "Left Trigger"), (Pressed(pad, "button", 4), Pressed(pad, "axis", 2)));
        }

        /// <summary>A macro names an axis as the input list of its device
        /// does, a mouse's wheel by its own name and a joystick's axis by its
        /// number: in its trigger, alone and beside another device's input,
        /// and in a variable of its expressions.</summary>
        [Fact]
        public void AMacrosAxis_HasTheNameTheInputListGivesIt()
        {
            var pads = new[] { WithNames(Pad(forceRaw: false)), WithNames(Pad(forceRaw: true)) };
            foreach (var pad in pads) SettingsManager.UserDevices.Items.Add(pad);
            var mouse = Linked(new RemotePeerDeviceInfo { Name = "Mouse", InputDeviceType = InputDeviceType.Mouse, NumAxes = 3, NumButtons = 5 });
            var stick = Linked(new RemotePeerDeviceInfo { Name = "Stick", InputDeviceType = InputDeviceType.Flight, NumAxes = 6, NumButtons = 12 });
            Assert.Equal(Strings.Instance.Mapping_MouseScroll, ListName(mouse, "Axis 2"));
            Assert.Equal(string.Format(Strings.Instance.DevObj_AxisN, 2), ListName(stick, "Axis 2"));

            foreach (var ud in pads.Append(mouse).Append(stick))
                foreach (var target in new[] { MacroAxisTarget.LeftStickX, MacroAxisTarget.LeftStickY, MacroAxisTarget.LeftTrigger,
                    MacroAxisTarget.RightStickX, MacroAxisTarget.RightStickY, MacroAxisTarget.RightTrigger })
                {
                    string listed = ListName(ud, "Axis " + InputManager.AxisTargetToDeviceIndex(target));
                    if (listed == null) { Assert.Same(mouse, ud); continue; }
                    string entry = "in:" + ud.InstanceGuid + ":ax:" + target + ":0:0:50:0";
                    var alone = new MacroItem { TriggerInputs = entry };
                    var beside = new MacroItem { TriggerInputs = entry + "|in:" + Guid.NewGuid() + ":btn:0" };
                    var variable = new MacroExpressionVariable { Source = MacroTriggerSource.InputDevice, DeviceGuid = ud.InstanceGuid, AxisTarget = target };
                    Assert.Multiple(
                        () => Assert.EndsWith(": " + listed, alone.TriggerInputItems.Single().Label),
                        () => Assert.StartsWith(listed + " > 50%", alone.TriggerDisplayText),
                        () => Assert.Contains(" [" + listed + " > 50%]", beside.TriggerDisplayText),
                        () => Assert.EndsWith(" · " + listed, variable.DisplaySummary));
                }

            // An axis of no known device has the name of the controller's.
            foreach (var device in new[] { Guid.Empty, MacroItem.TriggerInputEntry.VirtualController, Guid.NewGuid() })
                Assert.EndsWith(MacroAxisTarget.LeftTrigger.DisplayName(),
                    new MacroItem { TriggerInputs = "in:" + device + ":ax:LeftTrigger:0:0:50:0" }.TriggerInputItems.Single().Label);
        }

        /// <summary>A macro names a direction of a D-pad as the input list of
        /// its device does: by the pad's D-pad, and by the hat's number on a
        /// joystick and under the mode. A diagonal, which no list has, is named
        /// in the same way.</summary>
        [Fact]
        public void AMacrosDPad_HasTheNameTheInputListGivesIt()
        {
            var s = Strings.Instance;
            var pads = new[] { WithNames(Pad(forceRaw: false)), WithNames(Pad(forceRaw: true)) };
            foreach (var pad in pads) SettingsManager.UserDevices.Items.Add(pad);
            var stick = Linked(new RemotePeerDeviceInfo { Name = "Stick", InputDeviceType = InputDeviceType.Flight, NumAxes = 6, NumButtons = 12, NumHats = 2 });
            Assert.Equal(s.DevObj_DPad + " " + s.POV_Up, ListName(pads[0], "POV 0 Up"));
            Assert.Equal(string.Format(s.Mapping_POV_Format, 1, s.POV_Left), ListName(stick, "POV 1 Left"));

            void Named(UserDevice ud, string pov, string name)
            {
                string entry = "in:" + ud.InstanceGuid + ":pov:" + pov;
                var alone = new MacroItem { TriggerInputs = entry };
                var beside = new MacroItem { TriggerInputs = entry + "|in:" + Guid.NewGuid() + ":btn:0" };
                var old = new MacroItem { TriggerDeviceGuid = ud.InstanceGuid, TriggerPovs = new[] { pov } };
                var variable = new MacroExpressionVariable { Source = MacroTriggerSource.InputDevice, DeviceGuid = ud.InstanceGuid, Pov = pov };
                Assert.Multiple(
                    () => Assert.EndsWith(": " + name, alone.TriggerInputItems.Single().Label),
                    () => Assert.StartsWith(name + " (", alone.TriggerDisplayText),
                    () => Assert.Contains(" [" + name + "]", beside.TriggerDisplayText),
                    () => Assert.StartsWith(name + " (", old.TriggerDisplayText),
                    () => Assert.EndsWith(" · " + name, variable.DisplaySummary));
            }
            foreach (var (ud, hats) in new[] { (pads[0], 1), (pads[1], 1), (stick, 2) })
                for (int hat = 0; hat < hats; hat++)
                {
                    var ways = new[] { "Up", "Right", "Down", "Left" };
                    for (int i = 0; i < ways.Length; i++)
                        Named(ud, hat + ":" + i * 9000, ListName(ud, $"POV {hat} {ways[i]}"));
                }
            Named(pads[0], "0:4500", s.DevObj_DPad + " " + s.POV_UpRight);
            Named(stick, "1:31500", string.Format(s.Mapping_POV_Format, 1, s.POV_UpLeft));

            // A direction of a device PadForge does not know has the hat's number.
            Assert.EndsWith(string.Format(s.Mapping_POV_Format, 0, s.POV_Down),
                new MacroItem { TriggerInputs = "in:" + Guid.NewGuid() + ":pov:0:18000" }.TriggerInputItems.Single().Label);
        }

        /// <summary>A gamepad without an object list is listed by the names
        /// every gamepad has. A macro's trigger and a variable of its
        /// expression name its buttons that way too, beside the
        /// D-pad.</summary>
        [Fact]
        public void AMacro_NamesAGamepadWithoutAnObjectListAsTheListDoes()
        {
            var pad = Pad(forceRaw: false, online: false);
            pad.DeviceObjects = null;
            SettingsManager.UserDevices.Items.Add(pad);
            string button = ListName(pad, "Button 4"), way = ListName(pad, "POV 0 Down");
            Assert.Equal((Strings.Instance.DevObj_LeftShoulder, Strings.Instance.DevObj_DPad + " " + Strings.Instance.POV_Down), (button, way));

            var macro = new MacroItem { TriggerInputs = $"in:{pad.InstanceGuid}:btn:4|in:{pad.InstanceGuid}:pov:0:18000" };
            var beside = new MacroItem { TriggerInputs = macro.TriggerInputs + "|in:" + Guid.NewGuid() + ":btn:0" };
            var variable = new MacroExpressionVariable { Source = MacroTriggerSource.InputDevice, DeviceGuid = pad.InstanceGuid, RawButton = 4 };
            Assert.Multiple(
                () => Assert.Equal(new[] { button, way }, macro.TriggerInputItems.Select(i => i.Label.Split(": ")[1])),
                () => Assert.StartsWith(button + " + " + way + " (", macro.TriggerDisplayText),
                () => Assert.Contains(" [" + button + " + " + way + "]", beside.TriggerDisplayText),
                () => Assert.EndsWith(" · " + button, variable.DisplaySummary));
        }

        /// <summary>A macro takes every axis and slider the input list of its
        /// device has, past a gamepad's six too. It names each as the list
        /// does, gives it an axis's options and keeps it in the settings file.
        /// Past those six a number says nothing without a device.</summary>
        [Fact]
        public void AMacro_TakesEveryAxisOfTheList()
        {
            var pad = Pad(forceRaw: true, rawAxes: 16, extras: true);
            SettingsManager.UserDevices.Items.Add(pad);
            var stick = Linked(new RemotePeerDeviceInfo { Name = "Stick", InputDeviceType = InputDeviceType.Flight, NumAxes = 26, NumButtons = 12 });
            Assert.Equal((16, 24, 2), (Listed(pad, "Axis").Length, Listed(stick, "Axis").Length, Listed(stick, "Slider").Length));

            foreach (var ud in new[] { pad, stick })
                foreach (var choice in MappingDisplayResolver.BuildInputChoices(ud).Where(c =>
                    c.Descriptor.StartsWith("Axis ", StringComparison.Ordinal) || c.Descriptor.StartsWith("Slider ", StringComparison.Ordinal)))
                {
                    choice.DeviceGuid = ud.InstanceGuid.ToString();
                    Assert.True(MacroItem.TryBuildTriggerEntry(choice, out var entry), choice.Descriptor);
                    var alone = new MacroItem();
                    alone.SetTriggerInputEntries(new List<MacroItem.TriggerInputEntry> { entry });
                    var beside = new MacroItem { TriggerInputs = entry.Spec + "|in:" + Guid.NewGuid() + ":btn:0" };
                    var kept = SettingsService.LoadMacroFromData(SettingsService.BuildMacroDataForMacro(alone, 0), VirtualControllerType.Xbox, null);
                    Assert.Multiple(
                        () => Assert.EndsWith(": " + choice.DisplayName, alone.TriggerInputItems.Single().Label),
                        () => Assert.True(alone.TriggerInputItems.Single().IsAxis),
                        () => Assert.StartsWith(choice.DisplayName + " > 50%", alone.TriggerDisplayText),
                        () => Assert.Contains(" [" + choice.DisplayName + " > 50%", beside.TriggerDisplayText),
                        () => Assert.Equal(alone.TriggerDisplayText, kept.TriggerDisplayText),
                        () => Assert.Equal(alone.TriggerInputs, kept.TriggerInputs));
                }
            Assert.False(MacroItem.TryBuildTriggerEntry(new InputChoice { Descriptor = "Axis 6" }, out _));
        }

        /// <summary>The Extended clone maps the numbers the mode reads. Its
        /// axes are all plain ones, since a joystick's own numbers do not say
        /// which of them is a trigger.</summary>
        [Fact]
        public void AClone_MapsTheNumbersTheModeReads()
        {
            var clone = PadForge.Views.PadPage.CloneOf(Pad(forceRaw: true));
            Assert.Equal(To(12).Select(i => $"RawBtn{i} Button {i}"),
                clone.Rows.Where(r => r.Target.StartsWith("RawBtn", StringComparison.Ordinal)).Select(r => r.Target + " " + r.Descriptor));
            Assert.Equal((3, 0, 1), (clone.Sticks, clone.Triggers, clone.Povs));
            Assert.Equal(To(5).Select(i => $"RawAxis{i} Axis {i}"),
                clone.Rows.Where(r => r.Target.StartsWith("RawAxis", StringComparison.Ordinal)).Select(r => r.Target + " " + r.Descriptor));

            // The mode off, the gamepad's positions with its two triggers.
            var off = PadForge.Views.PadPage.CloneOf(Pad(forceRaw: false));
            Assert.Equal((2, 2, 12), (off.Sticks, off.Triggers, off.Buttons));
            Assert.Equal("Button 16", off.Rows.Last(r => r.Target.StartsWith("RawBtn", StringComparison.Ordinal)).Descriptor);
            Assert.Empty(PadForge.Views.PadPage.CloneOf(null).Rows);
        }

        /// <summary>A linked PC gets the numbers the mode reads, and names them
        /// as its input list does: in a macro, for a script and by the
        /// assistant.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ALinkedPc_GetsTheNumbersTheModeReads(bool forceRaw)
        {
            var pad = Pad(forceRaw);
            SettingsManager.UserDevices.Items.Add(pad);
            var build = typeof(InputService).GetMethod("BuildExposedDevices", BindingFlags.NonPublic | BindingFlags.Instance);
            var sent = (IReadOnlyList<RemotePeerDeviceInfo>)build.Invoke(new InputService(new MainViewModel()), null);
            var received = Assert.Single(LinkConnection.DecodeDeviceList(LinkConnection.EncodeDeviceList(sent, "")));
            Assert.Equal(forceRaw ? To(12) : To(10).Append(16).ToArray(), received.SupportedButtonIndices);

            var linked = Linked(received);
            Assert.Equal(received.SupportedButtonIndices, Listed(linked, "Button"));
            var (button, axis) = forceRaw ? ("Button 4", "Axis 2") : ("Left Shoulder", "Left Trigger");
            var rows = AutomationDevices.Caps(linked, ScriptNames.Of(linked));
            Assert.Multiple(
                () => Assert.Equal((button, axis), (ListName(linked, "Button 4"), ListName(linked, "Axis 2"))),
                () => Assert.EndsWith(": " + button, new MacroItem { TriggerInputs = "in:" + linked.InstanceGuid + ":btn:4" }.TriggerInputItems.Single().Label),
                () => Assert.Equal(button, Pressed(linked, "button", 4)),
                () => Assert.Equal(axis, Pressed(linked, "axis", 2)),
                () => Assert.Contains($"button index=4 name=\"{button}\" script={(forceRaw ? "Button4" : "LeftShoulder")}", rows),
                () => Assert.Contains(forceRaw ? "hat index=0 name=\"POV 0\" script=Hat0" : "hat index=0 name=\"D-Pad\" script=DPad", rows));
        }
    }
}
