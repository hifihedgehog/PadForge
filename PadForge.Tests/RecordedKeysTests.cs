using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Xml.Linq;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Space, Enter and Escape where a key is recorded. A click on the button
    /// that records leaves the keyboard's focus there, and Space and Enter
    /// click the button that has it. Escape closes a dialog.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class RecordedKeysTests : IDisposable
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly MainViewModel _vm = new();
        private readonly RecorderService _recorder;

        public RecordedKeysTests()
        {
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            _recorder = new RecorderService(_vm);
        }

        public void Dispose()
        {
            _recorder.CancelRecording();
            SettingsManager.UserDevices = _devices;
            SettingsManager.UserSettings = _settings;
        }

        /// <summary>A device on the first controller.</summary>
        private UserDevice Device(int type)
        {
            var device = new UserDevice { InstanceGuid = Guid.NewGuid(), ProductName = "Device", IsOnline = true, CapType = type, InputState = new CustomInputState() };
            lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(device);
            lock (SettingsManager.UserSettings.SyncRoot)
                SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = device.InstanceGuid, MapTo = 0 });
            _vm.Pads[0].MappedDevices.Add(new PadViewModel.MappedDeviceInfo { InstanceGuid = device.InstanceGuid, Name = "Device", IsOnline = true });
            return device;
        }

        /// <summary>The dialog of a shift layer, one of its two Record buttons
        /// and what the list beside it shows.</summary>
        private (ShiftActivatorDialog Dialog, ButtonBase Record, Func<string> Picked) Dialog(string part, UserDevice device)
        {
            var choices = new[] { 0x0D, 0x1B, 0x20 }.Select(key => new InputChoice
                { Descriptor = "Button " + key, DisplayName = "Key " + key, DeviceGuid = device.InstanceGuid.ToString().ToLowerInvariant() }).ToArray();
            var dialog = new ShiftActivatorDialog(choices, null, Array.Empty<ShiftActivator>(), _recorder, 0);
            var list = (ComboBox)dialog.FindName(part + "Combo");
            return (dialog, (ButtonBase)dialog.FindName(part + "RecordButton"), () => (list.SelectedItem as InputChoice)?.Descriptor);
        }

        private void Look()
        {
            if (_recorder.IsRecording) typeof(RecorderService).GetMethod("PollTick", Any).Invoke(_recorder, new object[] { null, EventArgs.Empty });
        }

        private static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

        /// <summary>Presses a key where the keyboard's focus is, as WPF does
        /// it: the preview, and the press itself when no one took that. Enter
        /// clicks a button at its press. In a window that shows, a press that
        /// no one took clicks the default button for Enter and the cancel
        /// button for Escape (dotnet/wpf AccessKeyManager.OnKeyDown). Space
        /// clicks at its release and has the mouse until then, so its press
        /// goes no farther here.</summary>
        /// <param name="at">When it is pressed, by the clock of a key's
        /// message. Left out, it is after all that was done before, whatever
        /// the step of that clock.</param>
        /// <param name="repeats">Whether it is a held key's repeat.</param>
        /// <returns>Whether the press was an input and does nothing
        /// else.</returns>
        private static bool Press(UIElement focused, Key key, uint? at = null, bool repeats = false)
        {
            using var window = new HwndSource(new HwndSourceParameters("test") { WindowStyle = 0, ParentWindow = new IntPtr(-3) });
            int time = (int)(at ?? RecordedKeys.GetTickCount() + 100);
            bool Taken(RoutedEvent what)
            {
                var press = new KeyEventArgs(Keyboard.PrimaryDevice, window, time, key) { RoutedEvent = what };
                typeof(KeyEventArgs).GetMethod("SetRepeat", Any).Invoke(press, new object[] { repeats });
                focused.RaiseEvent(press);
                return press.Handled;
            }
            if (Taken(Keyboard.PreviewKeyDownEvent)) return true;
            if (key != Key.Space && !Taken(Keyboard.KeyDownEvent) && PresentationSource.FromVisual(focused) is { } shown)
                AccessKeyManager.ProcessKey(shown, key == Key.Escape ? "\x1B" : "\r", false);
            return false;
        }

        /// <summary>Enter is recorded and does not end the recording as a click
        /// would. Space does not start it again as it is let go. Escape does
        /// not close the window.</summary>
        [Theory]
        [InlineData("Input", Key.Enter, 0x0D)]
        [InlineData("Input", Key.Space, 0x20)]
        [InlineData("Input", Key.Escape, 0x1B)]
        [InlineData("ChordSecond", Key.Enter, 0x0D)]
        [InlineData("ChordSecond", Key.Space, 0x20)]
        [InlineData("ChordSecond", Key.Escape, 0x1B)]
        public void AKeyOfARecordedKeyboard_IsTheInput_AndClicksNothing(string part, Key key, int code) => DialogTestHost.Run(() =>
        {
            var keyboard = Device(InputDeviceType.Keyboard);
            var (dialog, record, picked) = Dialog(part, keyboard);
            Click(record);
            Look();
            Assert.True(_recorder.IsRecording);
            keyboard.InputState.Buttons[code] = true;
            bool spared = Press(record, key);
            Look();
            Assert.Equal("Button " + code, picked());
            Assert.False(_recorder.IsRecording);
            Assert.True(spared);
            dialog.Close();
        });

        /// <summary>The recorder reads the keyboard itself, so the recording
        /// can be over before the window hears of the press. The next press is
        /// a click again.</summary>
        [Theory]
        [InlineData(Key.Enter, 0x0D)]
        [InlineData(Key.Space, 0x20)]
        [InlineData(Key.Escape, 0x1B)]
        public void ThePressThatEndedTheRecording_ClicksNothing_HoweverLateItComes(Key key, int code) => DialogTestHost.Run(() =>
        {
            var keyboard = Device(InputDeviceType.Keyboard);
            var (dialog, record, picked) = Dialog("Input", keyboard);
            Click(record);
            Look();
            uint pressed = RecordedKeys.GetTickCount();
            keyboard.InputState.Buttons[code] = true;
            Look();
            Assert.Equal("Button " + code, picked());
            Assert.True(Press(record, key, pressed));
            Assert.True(Press(record, key, repeats: true));
            Assert.False(_recorder.IsRecording);
            keyboard.InputState.Buttons[code] = false;
            Assert.False(Press(record, key));
            dialog.Close();
        });

        /// <summary>Escape closes the window of a shift layer wherever the
        /// focus is in it. A recorded one leaves the window open with what it
        /// recorded, also while it is still held, and the next one closes it.
        /// With a gamepad alone on the controller it closes the window while
        /// that is recorded.</summary>
        [Theory]
        [InlineData("InputRecordButton", InputDeviceType.Keyboard)]
        [InlineData("LayerNameBox", InputDeviceType.Keyboard)]
        [InlineData("InputRecordButton", InputDeviceType.Gamepad)]
        [InlineData("LayerNameBox", InputDeviceType.Gamepad)]
        public void Escape_ClosesTheLayersWindow_UnlessItIsTheInput(string focus, int type) => DialogTestHost.Run(() =>
        {
            var device = Device(type);
            bool heard = type == InputDeviceType.Keyboard;
            var (dialog, record, picked) = Dialog("Input", device);
            var open = new List<bool>();
            void Escape(uint? at = null, bool repeats = false)
            {
                Press((UIElement)dialog.FindName(focus), Key.Escape, at, repeats);
                open.Add(dialog.IsVisible);
            }
            dialog.ShowActivated = false;
            dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                Click(record);
                Look();
                if (heard)
                {
                    uint pressed = RecordedKeys.GetTickCount();
                    Escape(pressed);
                    device.InputState.Buttons[0x1B] = true;
                    Look();
                    Escape(pressed);
                    Escape(repeats: true);
                }
                Escape();
                if (dialog.IsVisible) dialog.Close();
            }));
            dialog.ShowDialog();
            Assert.Equal(heard ? new[] { true, true, true, false } : new[] { false }, open);
            Assert.Equal(heard ? "Button 27" : null, picked());
        });

        /// <summary>Escape lets go of the control picked on the picture. The
        /// one that was recorded for it does not, also while it is still
        /// held.</summary>
        [Fact]
        public void AnEscapeThatWasRecorded_KeepsThePickOnThePicture() => DialogTestHost.Run(() =>
        {
            var keyboard = Device(InputDeviceType.Keyboard);
            var pad = _vm.Pads[0];
            var row = pad.Mappings.First(mapping => mapping.Category == MappingCategory.Buttons);
            pad.PickedTarget = row.TargetSettingName;
            // The page without its markup.
            var page = (PadPage)RuntimeHelpers.GetUninitializedObject(typeof(PadPage));
            typeof(UserControl).GetConstructor(Type.EmptyTypes).Invoke(page, null);
            page.DataContext = pad;
            page.KeyDown += typeof(PadPage).GetMethod("PadPage_KeyDown", Any).CreateDelegate<KeyEventHandler>(page);
            _recorder.StartRecording(row, 0);
            Look();
            uint pressed = RecordedKeys.GetTickCount();
            keyboard.InputState.Buttons[0x1B] = true;
            Look();
            Assert.False(_recorder.IsRecording);
            Press(page, Key.Escape, pressed);
            Assert.Same(row, pad.PickedRow);
            Press(page, Key.Escape, repeats: true);
            Assert.Same(row, pad.PickedRow);
            Press(page, Key.Escape);
            Assert.Null(pad.PickedRow);
        });

        /// <summary>An analog keyboard types as well as it reads how far a key
        /// is down.</summary>
        [Fact]
        public void AnAnalogKeyboardsKey_ClicksNothing() => DialogTestHost.Run(() =>
        {
            var (dialog, record, _) = Dialog("Input", Device(InputDeviceType.AnalogKeyboard));
            Click(record);
            Assert.True(Press(record, Key.Enter));
            Assert.True(_recorder.IsRecording);
            dialog.Close();
        });

        /// <summary>The Pick of a plugin's input.</summary>
        [Fact]
        public void AKeyOnPick_IsTheInputOfAPlugin()
        {
            var keyboard = Device(InputDeviceType.Keyboard);
            bool spared = false;
            Assert.Equal("Button 13", RecordedClickTests.Pick(new object(), () =>
            {
                var pick = new Button();
                RecordedKeys.SetAreInputs(pick, true);
                spared = Press(pick, Key.Enter);
                keyboard.InputState.Buttons[0x0D] = true;
            }));
            Assert.True(spared);
        }

        /// <summary>The keys are inputs where the recording hears them, and do
        /// what they do where it does not. An axis, a controller's motion
        /// and a button's pressure are no key. A shortcut can be one device's.
        /// The keys of an analog keyboard are taken by the rows and by When.
        /// Either keyboard presses the virtual controller's buttons.</summary>
        [Theory]
        [InlineData("row", InputDeviceType.Keyboard, true)]
        [InlineData("row", InputDeviceType.AnalogKeyboard, true)]
        [InlineData("pressure", InputDeviceType.Keyboard, false)]
        [InlineData("pressure", InputDeviceType.AnalogKeyboard, true)]
        [InlineData("motion", InputDeviceType.Keyboard, false)]
        [InlineData("motion", InputDeviceType.AnalogKeyboard, false)]
        [InlineData("trigger", InputDeviceType.Keyboard, true)]
        [InlineData("trigger", InputDeviceType.AnalogKeyboard, true)]
        [InlineData("trigger, virtual controller", InputDeviceType.Keyboard, true)]
        [InlineData("formula", InputDeviceType.Keyboard, true)]
        [InlineData("formula", InputDeviceType.AnalogKeyboard, false)]
        [InlineData("formula, virtual controller", InputDeviceType.AnalogKeyboard, true)]
        [InlineData("axis", InputDeviceType.Keyboard, false)]
        [InlineData("shortcut", InputDeviceType.Keyboard, true)]
        [InlineData("shortcut", InputDeviceType.AnalogKeyboard, false)]
        [InlineData("shortcut, one gamepad", InputDeviceType.Keyboard, false)]
        [InlineData("pick", InputDeviceType.Keyboard, true)]
        [InlineData("pick", InputDeviceType.AnalogKeyboard, false)]
        public void TheKeysAreInputs_WhereTheRecordingHearsThem(string what, int type, bool heard)
        {
            Device(type);
            var gamepad = Device(InputDeviceType.Gamepad);
            gamepad.HasGyro = true;
            (bool, bool, bool) spared = default;
            void Keys()
            {
                var button = new Button();
                RecordedKeys.SetAreInputs(button, true);
                spared = (Press(button, Key.Enter), Press(button, Key.Space), Press(button, Key.Escape));
            }
            if (what == "pick") RecordedClickTests.Pick(new object(), Keys);
            else DialogTestHost.Run(() =>
            {
                var service = new InputService(_vm) { SettingsService = new SettingsService(_vm) };
                var page = RuntimeHelpers.GetUninitializedObject(typeof(ProfilesPage));
                void Row(string target) => _recorder.StartRecording(new MappingItem(target, target, MappingCategory.Buttons), 0);
                void Trigger(MacroTriggerSource source) => service.StartMacroTriggerRecording(new MacroItem { Name = "m", PadIndex = 0, TriggerSource = source }, 0);
                void Formula(MacroTriggerSource source) => service.StartExpressionVariableRecording(new MacroExpressionVariable { Source = source }, 0);
                void Shortcut(Guid picked) => typeof(ProfilesPage).GetMethod("ShortcutLearn_Click", Any).Invoke(page, new object[]
                    { new Border { DataContext = new ProfileShortcutViewModel(new GlobalMacroData { TriggerDeviceGuid = picked }, null, null) }, null });
                new Dictionary<string, Action>
                {
                    ["row"] = () => Row("ButtonA"),
                    ["pressure"] = () => Row("PressureButtonA"),
                    ["motion"] = () => Row("MotionGyro"),
                    ["trigger"] = () => Trigger(MacroTriggerSource.InputDevice),
                    ["trigger, virtual controller"] = () => Trigger(MacroTriggerSource.OutputController),
                    ["formula"] = () => Formula(MacroTriggerSource.InputDevice),
                    ["formula, virtual controller"] = () => Formula(MacroTriggerSource.OutputController),
                    ["axis"] = () => service.StartMacroActionAxisRecording(new MacroAction(), 0),
                    ["shortcut"] = () => Shortcut(Guid.Empty),
                    ["shortcut, one gamepad"] = () => Shortcut(gamepad.InstanceGuid),
                }[what]();
                Keys();
                if (_recorder.IsRecording) _recorder.CancelRecording();
                service.StopMacroTriggerRecording();
                service.StopExpressionVariableRecording();
                service.StopMacroActionAxisRecording();
                typeof(ProfilesPage).GetMethod("StopRecording", Any).Invoke(page, null);
            });
            Assert.Equal((heard, heard, heard), spared);
        }

        /// <summary>Every button that records has the rule, from its style or
        /// by itself.</summary>
        [Fact]
        public void EveryButtonThatRecords_HasTheRule()
        {
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml", common = "clr-namespace:PadForge.Common";
            const string rule = "RecordedKeys.AreInputs";
            foreach (var (file, style) in new[] { ("App.xaml", "RecordButton"), ("Resources/Dialogs.xaml", "DialogRecordButton") })
                Assert.Contains(Page(file).Descendants().Single(e => (string)e.Attribute(x + "Key") == style).Elements(),
                    setter => (string)setter.Attribute("Property") == "common:" + rule && (string)setter.Attribute("Value") == "True");

            int found = 0;
            foreach (string file in new[] { "PadPage", "ProfilesPage", "ShiftActivatorDialog", "PluginSettingsView" })
                foreach (var button in Page("Views/" + file + ".xaml").Descendants().Where(e => e.Name.LocalName == "Button"))
                {
                    string does = (string)button.Attribute("Command") ?? (string)button.Attribute("Click") ?? "";
                    bool records = does.Contains("Record", StringComparison.Ordinal) || does.Contains("PickCommand", StringComparison.Ordinal)
                        || does == "ShortcutLearn_Click";
                    // This one opens the window that draws a gesture.
                    if (!records || does.Contains("RecordTouchpadGesture", StringComparison.Ordinal)) continue;
                    found++;
                    Assert.True((string)button.Attribute(common + rule) == "True"
                        || (string)button.Attribute("Style") is "{StaticResource RecordButton}" or "{StaticResource DialogRecordButton}", file + ": " + does);
                }
            Assert.InRange(found, 20, 100);
        }

        private static XDocument Page(string file) => XDocument.Parse(ExtrasPageTests.RepoText(("PadForge.App/" + file).Split('/')));

        /// <summary>A user without a mouse, whose keyboard is not on the
        /// controller, starts and stops with both keys.</summary>
        [Fact]
        public void WithNoKeyboardAmongTheDevices_TheKeysWorkTheButton() => DialogTestHost.Run(() =>
        {
            var (dialog, record, _) = Dialog("Input", Device(InputDeviceType.Gamepad));
            Press(record, Key.Enter);
            Assert.True(_recorder.IsRecording);
            Assert.False(Press(record, Key.Space));
            Press(record, Key.Enter);
            Assert.False(_recorder.IsRecording);
            dialog.Close();
        });
    }
}
