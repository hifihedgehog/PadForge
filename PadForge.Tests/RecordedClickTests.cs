using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Shapes;
using System.Windows.Threading;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.Services.Plugins;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// A connected mouse is an input device too, and a click on what works a
    /// recording is none of the inputs to record: Stop, Record on another row,
    /// a part of the picture, the X of an input, an open list.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class RecordedClickTests : IDisposable
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly Func<object, bool> _pointer = RecordedClick.IsOnAButtonOf;
        private readonly Func<bool> _swapped = RecordedClick.Swapped;
        private readonly UserDevice _mouse;

        /// <summary>The row of the button the pointer is on, or null where it
        /// is on none.</summary>
        private object _under;

        public RecordedClickTests()
        {
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            RecordedClick.IsOnAButtonOf = row => _under != null && ReferenceEquals(row, _under);
            RecordedClick.Swapped = () => false;
            _mouse = Device(InputDeviceType.Mouse);
        }

        public void Dispose()
        {
            RecordedClick.IsOnAButtonOf = _pointer;
            RecordedClick.Swapped = _swapped;
            SettingsManager.UserDevices = _devices;
            SettingsManager.UserSettings = _settings;
        }

        private static UserDevice Device(int type)
        {
            var state = new CustomInputState();
            Array.Fill(state.Axis, SdlMouseWrapper.AxisCenter);
            var device = new UserDevice { InstanceGuid = Guid.NewGuid(), ProductName = "Device", IsOnline = true, CapType = type, InputState = state };
            lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(device);
            lock (SettingsManager.UserSettings.SyncRoot)
                SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = device.InstanceGuid, MapTo = 0 });
            return device;
        }

        /// <summary>The recorder of the rows with the mouse on the first
        /// controller, and one look of it.</summary>
        private (RecorderService Recorder, PadViewModel Pad, Action Look) Recorder()
        {
            var vm = new MainViewModel();
            vm.Pads[0].MappedDevices.Add(new PadViewModel.MappedDeviceInfo { InstanceGuid = _mouse.InstanceGuid, Name = "Mouse", IsOnline = true });
            var recorder = new RecorderService(vm);
            var tick = typeof(RecorderService).GetMethod("PollTick", Any);
            return (recorder, vm.Pads[0], () => { if (recorder.IsRecording) tick.Invoke(recorder, new object[] { null, EventArgs.Empty }); });
        }

        /// <summary>A click with a look while it is held and one
        /// after.</summary>
        private void Click(object on, Action look, int button = 0)
        {
            _under = on;
            _mouse.InputState.Buttons[button] = true;
            look();
            _mouse.InputState.Buttons[button] = false;
            look();
            _under = null;
        }

        private static MappingItem Row(PadViewModel pad, string target = "ButtonA") => pad.Mappings.Single(m => m.TargetSettingName == target);

        /// <summary>A click on Stop, and one on a part of the picture or on
        /// Map All, fills no row. One elsewhere is the input.</summary>
        [Fact]
        public void AClickOnWhatRecords_FillsNoRow()
        {
            var (recorder, pad, look) = Recorder();
            var row = Row(pad);
            recorder.StartRecording(row, 0);
            look();
            Click(row, look);
            Click(pad, look);
            Assert.True(recorder.IsRecording);
            Click(null, look);
            Assert.Equal("Button 0", row.SourceDescriptor);

            var added = new MappingSourceItem();
            recorder.StartRecordingExtraSource(row, added, 0);
            look();
            Click(added, look);
            Assert.True(recorder.IsRecording);
            Click(null, look);
            Assert.Equal("Button 0", added.Descriptor);
        }

        /// <summary>A part of the picture starts its recording at the press.
        /// The left button is held as it begins, and is recorded once it was
        /// up.</summary>
        [Fact]
        public void TheLeftButton_IsRecordedFromThePicture()
        {
            var (recorder, pad, look) = Recorder();
            _mouse.InputState.Buttons[0] = true;
            recorder.StartRecording(Row(pad), 0);
            look();
            _mouse.InputState.Buttons[0] = false;
            look();
            Assert.True(recorder.IsRecording);
            Click(null, look);
            Assert.Equal("Button 0", Row(pad).SourceDescriptor);
        }

        /// <summary>The same for the layer dialog and the settings that take
        /// one input, and for a control of the on-screen keyboard and Opens
        /// With.</summary>
        [Fact]
        public void AClickOnWhatRecords_IsNoPress()
        {
            var (recorder, pad, look) = Recorder();
            string taken = null;
            recorder.StartRecordingFreeform(0, (_, input) => taken = input);
            look();
            Click(recorder, look);
            Click(pad, look);
            Assert.Null(taken);
            Click(null, look);
            Assert.Equal("Button 0", taken);

            var menu = new MenuEditorItem(PadForge.Engine.Menus.KeyboardMenuDefaults.Create(2, "Keyboard"));
            pad.Menus.Add(menu);
            pad.SelectedMenu = menu;
            menu.RecordingKeyboardRow = menu.KeyboardControlRows[0];
            RecorderService.RecordedPress? press = null;
            recorder.StartRecordingPress(0, p => press = p);
            look();
            Click(menu, look);
            Click(menu.RecordingKeyboardRow, look);
            Assert.Null(press);
            Click(null, look);
            Assert.Equal("Button 0", press?.Descriptor);
        }

        /// <summary>A formula's input.</summary>
        [Fact]
        public void AClickOnWhatRecords_IsNoInputOfAFormula()
        {
            var service = Service();
            var variable = new MacroExpressionVariable { Source = MacroTriggerSource.InputDevice };
            void Look() => typeof(InputService).GetMethod("UpdateExpressionVariableRecording", Any).Invoke(service, null);
            service.StartExpressionVariableRecording(variable, 0);
            Look();
            Click(variable, Look);
            Assert.True(variable.IsRecording);
            Click(null, Look);
            Assert.Equal((_mouse.InstanceGuid, 0), (variable.DeviceGuid, variable.RawButton));
        }

        private static InputService Service()
        {
            var vm = new MainViewModel();
            return new InputService(vm) { SettingsService = new SettingsService(vm) };
        }

        /// <summary>With the buttons swapped in Windows the right one clicks.
        /// An input state has each as the mouse has it, so the right one on
        /// Stop is no input, and the left one is.</summary>
        [Fact]
        public void WithTheButtonsSwapped_TheRightOneClicks()
        {
            RecordedClick.Swapped = () => true;
            var (recorder, pad, look) = Recorder();
            var row = Row(pad);
            recorder.StartRecording(row, 0);
            look();
            Click(row, look, 2);
            Assert.True(recorder.IsRecording);
            Click(row, look, 0);
            Assert.Equal("Button 0", row.SourceDescriptor);

            MacroItem.TriggerInputEntry[] Trigger(int button)
            {
                var service = Service();
                typeof(InputService).GetField("_inputManager", Any).SetValue(service, RuntimeHelpers.GetUninitializedObject(typeof(PadForge.Common.Input.InputManager)));
                var macro = new MacroItem { Name = "m", PadIndex = 0, TriggerSource = MacroTriggerSource.InputDevice };
                service.StartMacroTriggerRecording(macro, 0);
                Click(macro, () => typeof(InputService).GetMethod("UpdateMacroTriggerRecording", Any).Invoke(service, null), button);
                service.StopMacroTriggerRecording();
                return macro.GetTriggerInputEntries().ToArray();
            }
            Assert.Empty(Trigger(2));
            Assert.Equal(0, Assert.Single(Trigger(0)).RawButton);
        }

        /// <summary>Picks a plugin's input: what the devices read as the pick
        /// begins, then one step before each of its looks. A pick that has
        /// taken nothing after the last step is canceled.</summary>
        internal static string Pick(object row, params Action[] steps)
        {
            string picked = null;
            Exception failure = null;
            var source = PluginInputPick.Source;
            var thread = new Thread(() =>
            {
                try
                {
                    int look = 0;
                    var frame = new DispatcherFrame();
                    PluginInputPick.Source = () =>
                    {
                        if (look > steps.Length) PluginInputPick.Cancel();
                        else if (look > 0) steps[look - 1]();
                        look++;
                        lock (SettingsManager.UserDevices.SyncRoot)
                            return SettingsManager.UserDevices.Items.Select(d => (d.InstanceGuid, d.InputState.Clone())).ToArray();
                    };
                    PluginInputPick.Start(null, (_, control) => { picked = control; frame.Continue = false; }, row);
                    Dispatcher.PushFrame(frame);
                }
                catch (Exception error) { failure = error; }
                finally
                {
                    PluginInputPick.Source = source;
                    Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "the pick did not end");
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
            return picked;
        }

        /// <summary>A second click on Pick, and a click elsewhere, which is the
        /// input.</summary>
        [Fact]
        public void AClickOnPick_IsNoInputOfAPlugin()
        {
            var row = new object();
            void Down(object on)
            {
                _under = on;
                _mouse.InputState.Buttons[0] = true;
            }
            void Up() => _mouse.InputState.Buttons[0] = false;
            Assert.Equal("Button 1", Pick(row, () => Down(row), Up, () => _mouse.InputState.Buttons[1] = true));
            _mouse.InputState.Buttons[1] = false;
            Assert.Equal("Button 0", Pick(row, () => Down(row), Up, () => Down(null)));
        }

        private static void OnTheInterface(Action body)
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try { body(); }
                catch (Exception error) { failure = error; }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "the body did not end");
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        }

        /// <summary>What the pointer is on, by the elements under it. A button
        /// counts by its row, also where the pointer is on a word in it. So do
        /// what shows a hand, the X of an input and a cell of the list, and
        /// whatever an open list holds.</summary>
        [Fact]
        public void WhatIsUnderThePointer_SaysWhetherAClickWorksTheRecording() => OnTheInterface(() =>
        {
            var macro = new MacroItem { Name = "m" };
            var pad = new MainViewModel().Pads[0];
            var row = pad.Mappings[0];

            var words = new Run("Stop");
            var stop = new Button { DataContext = macro, Content = new TextBlock(words) };
            stop.Measure(new Size(200, 200));
            Assert.True(RecordedClick.IsOn(words, macro));
            Assert.False(RecordedClick.IsOn(words, new MacroItem { Name = "other" }));
            Assert.False(RecordedClick.IsOn(null, macro));

            var removal = new Button { DataContext = new MacroTriggerInputItem("Button 3", null) };
            Assert.True(RecordedClick.IsOn(removal, macro));
            Assert.False(RecordedClick.IsOn(removal, pad));

            var part = new Rectangle { DataContext = pad, Cursor = Cursors.Hand };
            Assert.True(RecordedClick.IsOn(part, pad));
            Assert.False(RecordedClick.IsOn(part, macro));
            Assert.False(RecordedClick.IsOn(new Rectangle { DataContext = pad }, pad));

            // Record on another row, a cell of the list, and a list's box.
            Assert.True(RecordedClick.IsOn(new Button { DataContext = row }, pad));
            Assert.True(RecordedClick.IsOn(new Button { DataContext = new MappingSourceItem() }, pad));
            Assert.True(RecordedClick.IsOn(new Border { DataContext = RuntimeHelpers.GetUninitializedObject(typeof(RowCell)), Cursor = Cursors.Hand }, pad));
            Assert.True(RecordedClick.IsOn(new ComboBox { DataContext = row }, pad));

            // An open list is a window of its own, with no button above its
            // items.
            var item = new TextBlock { Text = "Button 3" };
            using var list = new HwndSource(new HwndSourceParameters("list") { WindowStyle = 0, ParentWindow = new IntPtr(-3) })
                { RootVisual = new Border { Child = item } };
            Assert.True(RecordedClick.IsOn(item, macro));
        });
    }
}
