using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.Menus;
using PadForge.Services;
using PadForge.Services.Automation;
using PadForge.Services.Plugins;
using PadForge.ViewModels;
using PadForge.Views;
using Xunit;
using InputManager = PadForge.Common.Input.InputManager;

namespace PadForge.Tests
{
    /// <summary>
    /// A recording ends when the user picks, clears or removes the input
    /// another way, and the next press replaces nothing. The recorder's own
    /// write does not end it, nor does a reload that reads the same rows.
    /// The rows are wired as the main window wires them.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class RecordingEndsOnAPickTests : IDisposable
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly MappingSet _set = SettingsManager.SlotMappingSets[0];
        private readonly bool _created = SettingsManager.SlotCreated[0];
        private readonly MainViewModel _vm = new();
        private readonly PadViewModel _pad;
        private readonly RecorderService _recorder;
        private readonly MainWindow _window;
        private readonly UserDevice _device;
        private static readonly MethodInfo Tick = typeof(RecorderService).GetMethod("PollTick", Any);

        public RecordingEndsOnAPickTests()
        {
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.SlotMappingSets[0] = new MappingSet();
            SettingsManager.SlotCreated[0] = true;
            var state = new CustomInputState();
            Array.Fill(state.Axis, 32768);
            _device = new UserDevice
            {
                InstanceGuid = Guid.NewGuid(), ProductName = "Device", IsOnline = true,
                CapType = InputDeviceType.Joystick, InputState = state,
            };
            lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(_device);
            lock (SettingsManager.UserSettings.SyncRoot)
                SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = _device.InstanceGuid, MapTo = 0 });

            _pad = _vm.Pads[0];
            _pad.OutputType = VirtualControllerType.PlayStation;
            _pad.MappingsViewLoaded = true;
            _pad.MappedDevices.Add(new PadViewModel.MappedDeviceInfo { InstanceGuid = _device.InstanceGuid, Name = "Device", IsOnline = true });
            _vm.SelectedNavTag = "Pad1";

            _recorder = new RecorderService(_vm);
            _window = (MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
            Set("_viewModel", _vm);
            Set("_settingsService", new SettingsService(_vm));
            Set("_recorderService", _recorder);
            var wire = typeof(MainWindow).GetMethod("WireMappingItemEvents", Any);
            foreach (var row in _pad.Mappings) wire.Invoke(_window, new object[] { row, _pad });
            // The window's own handler of a finished recording.
            var completed = typeof(MainWindow).GetMethods(Any)
                .Single(m => m.GetParameters() is { Length: 2 } p && p[1].ParameterType == typeof(RecordingResult));
            _recorder.RecordingCompleted += (EventHandler<RecordingResult>)completed.CreateDelegate(typeof(EventHandler<RecordingResult>), _window);
        }

        private void Set(string field, object value) => typeof(MainWindow).GetField(field, Any).SetValue(_window, value);

        public void Dispose()
        {
            _recorder.CancelRecording();
            SettingsManager.UserDevices = _devices;
            SettingsManager.UserSettings = _settings;
            SettingsManager.SlotMappingSets[0] = _set;
            SettingsManager.SlotCreated[0] = _created;
        }

        private MappingItem Row(string target) => _pad.Mappings.Single(m => m.TargetSettingName == target);

        private string DeviceGuid => _device.InstanceGuid.ToString().ToLowerInvariant();

        private InputChoice Choice(int button) => new() { Descriptor = "Button " + button, DisplayName = "Button " + button, DeviceGuid = DeviceGuid };

        private static MappingSourceItem Added(string descriptor, string kind = "Direct") => new() { Kind = kind, Descriptor = descriptor };

        /// <summary>Lets the recorder look once, as its timer does.</summary>
        private void Look()
        {
            if (_recorder.IsRecording) Tick.Invoke(_recorder, new object[] { null, EventArgs.Empty });
        }

        /// <summary>Presses a button of the device and lets it go.</summary>
        private void Press(int button)
        {
            Look();
            _device.InputState.Buttons[button] = true;
            Look();
            _device.InputState.Buttons[button] = false;
            Look();
        }

        [Fact]
        public void AnInputPickedFromTheList_StaysAtTheNextPress()
        {
            var row = Row("ButtonA");
            row.ToggleRecordCommand.Execute(null);
            Assert.True(row.IsRecording);
            row.SelectedInput = Choice(3);
            Press(7);
            Assert.Equal("Button 3", row.SourceDescriptor);
            Assert.False(row.IsRecording);
            Assert.False(_recorder.IsRecording);
            Assert.Null(_pad.CurrentRecordingTarget);
        }

        [Fact]
        public void ARowClearedWhileItRecords_StaysEmpty()
        {
            var row = Row("ButtonA");
            row.LoadDescriptor("Button 3");
            row.ToggleRecordCommand.Execute(null);
            row.ClearCommand.Execute(null);
            Press(7);
            Assert.Equal("", row.SourceDescriptor);
            Assert.False(_recorder.IsRecording);
        }

        [Fact]
        public void AnAddedSource_KeepsThePick_AndTheClear_AndStaysRemoved()
        {
            var row = Row("ButtonA");
            row.LoadDescriptor("Button 1");
            var source = Added("Button 2");
            row.ExtraSources.Add(source);

            source.ToggleRecordCommand.Execute(null);
            Assert.True(source.IsRecording);
            source.SelectedInput = Choice(3);
            Press(7);
            Assert.Equal("Button 3", source.Descriptor);

            source.ToggleRecordCommand.Execute(null);
            source.ClearCommand.Execute(null);
            Press(7);
            Assert.Equal("", source.Descriptor);

            source.ToggleRecordCommand.Execute(null);
            row.RemoveExtraSourceCommand.Execute(source);
            Press(7);
            Assert.Empty(row.ExtraSources);
            Assert.Equal("Button 1", row.SourceDescriptor);
        }

        /// <summary>The first source removed, the next one moves up, and the
        /// press the removed one waited for does not land there.</summary>
        [Fact]
        public void TheSourceThatMovesUp_IsNotReplaced()
        {
            var row = Row("ButtonA");
            row.LoadDescriptor("Button 1");
            row.ExtraSources.Add(Added("Button 2"));
            row.ToggleRecordCommand.Execute(null);
            row.RemoveFirstSourceCommand.Execute(null);
            Press(7);
            Assert.Equal("Button 2", row.SourceDescriptor);
        }

        /// <summary>The keys of Ramp: the user's pick of Up ends the
        /// sequence, on an added source and on the row's first.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AKeyPickedFromTheList_StaysAtTheNextPress(bool first)
        {
            var row = Row("LeftThumbAxisX");
            MappingSourceItem source;
            if (first)
            {
                row.LoadPrimaryKind(new MappingSource { Kind = "Ramped" });
                source = row.PrimaryKindSource;
                row.ToggleRecordCommand.Execute(null);
            }
            else
            {
                row.LoadDescriptor("Axis 0");
                source = Added("", "Ramped");
                row.ExtraSources.Add(source);
                source.LineRecordCommand.Execute(null);
            }
            Assert.True(source.IsRecording);
            source.ParamUpInputChoice = Choice(3);
            Press(7);
            Assert.Equal("Button 3", source.ParamUp);
            Assert.Equal("", source.ParamDown ?? "");
            Assert.False(row.IsRecording);
            Assert.False(_recorder.IsRecording);
        }

        /// <summary>The recorder's own write of the first key goes on to the
        /// second.</summary>
        [Fact]
        public void TheKeysOfRamp_AreStillRecordedInTurn()
        {
            var row = Row("LeftThumbAxisX");
            row.LoadPrimaryKind(new MappingSource { Kind = "Ramped" });
            row.ToggleRecordCommand.Execute(null);
            Press(4);
            Assert.True(_recorder.IsRecording);
            Press(5);
            Assert.Equal(("Button 4", "Button 5"), (row.PrimaryKindSource.ParamUp, row.PrimaryKindSource.ParamDown));
            Assert.False(row.IsRecording);
        }

        /// <summary>A stick's axis takes two presses, one for each way, and
        /// the recorder's write of the first does not end the second.</summary>
        [Theory]
        [InlineData("LeftThumbAxisX", "Button 4", "Button 5")]
        [InlineData("LeftThumbAxisY", "Button 5", "Button 4")]
        public void BothWaysOfAnAxis_AreStillRecordedInTurn(string target, string first, string second)
        {
            var row = Row(target);
            row.ToggleRecordCommand.Execute(null);
            Press(4);
            Assert.True(_recorder.IsRecording);
            Press(5);
            Assert.Equal((first, second), (row.SourceDescriptor, row.ExtraSources.Single().Descriptor));
            Assert.False(_recorder.IsRecording);
        }

        /// <summary>A reload that reads the same rows, as a device that
        /// connects brings one, ends no recording, between the two presses of
        /// an axis either.</summary>
        [Fact]
        public void AReloadOfTheSameRows_EndsNoRecording()
        {
            var row = Row("ButtonA");
            row.SelectedInput = Choice(3);
            new SettingsService(_vm).PushUiExtraSourcesIntoSlotMappingSets();
            row.ToggleRecordCommand.Execute(null);
            Reload();
            Press(7);
            Assert.Equal("Button 7", row.SourceDescriptor);

            var axis = Row("LeftThumbAxisX");
            axis.ToggleRecordCommand.Execute(null);
            Press(4);
            Reload();
            Press(5);
            Assert.Equal(("Button 4", "Button 5"), (axis.SourceDescriptor, axis.ExtraSources.Single().Descriptor));
        }

        /// <summary>The press for one way of a vertical axis stands in the
        /// row whatever comes after it. A reload makes it the row's first
        /// source, where the press for the other way would replace it.</summary>
        [Fact]
        public void TheFirstPressOfAnAxis_StaysThroughAReload()
        {
            var axis = Row("LeftThumbAxisY");
            axis.ToggleRecordCommand.Execute(null);
            Press(4);
            Reload();
            Press(5);
            Assert.Equal("IButton 4", axis.SourceDescriptor);
        }

        private void Reload() => typeof(InputService)
            .GetMethod("RefreshMappingsCore", BindingFlags.Static | BindingFlags.NonPublic)
            .Invoke(null, new object[] { _pad });

        /// <summary>A reload that gives the row another input, as a paste, a
        /// profile or another layer does, ends its recording.</summary>
        [Fact]
        public void AnInputThatArrivesWithAReload_StaysAtTheNextPress()
        {
            var row = Row("ButtonA");
            row.ToggleRecordCommand.Execute(null);
            SettingsManager.SlotMappingSets[0] = new MappingSet
            {
                Rows = { new MappingRow { Target = "ButtonA", LayerMask = "Base", Sources = { new MappingSource { Kind = "Direct", Descriptor = "Button 3", DeviceGuid = DeviceGuid } } } },
            };
            Reload();
            Press(7);
            Assert.Equal("Button 3", row.SourceDescriptor);
            Assert.False(_recorder.IsRecording);
        }

        /// <summary>An input that an assistant gives the row.</summary>
        [Fact]
        public void AnInputFromAnAssistant_StaysAtTheNextPress()
        {
            var row = Row("ButtonA");
            row.ToggleRecordCommand.Execute(null);
            SettingsManager.SlotOrders.Add(0, VirtualControllerType.PlayStation);
            try
            {
                var app = RuntimeHelpers.GetUninitializedObject(typeof(MainWindow).GetNestedType("WindowAssistantApp", BindingFlags.NonPublic));
                app.GetType().GetField("_w", Any).SetValue(app, _window);
                ((IAssistantApp)app).SetMappings(SettingsManager.SlotOrders.GetGlobalSlotNumber(0),
                    new[] { new AssistantMappingEdit { Target = "ButtonA", Source = "Button 3" } });
            }
            finally { SettingsManager.SlotOrders.Remove(0, VirtualControllerType.PlayStation); }
            Press(7);
            Assert.Equal("Button 3", row.SourceDescriptor);
            Assert.False(_recorder.IsRecording);
        }

        [Fact]
        public void RowsClearedTogether_StayEmpty()
        {
            var row = Row("ButtonA");
            row.LoadDescriptor("Button 3");
            row.ToggleRecordCommand.Execute(null);
            _pad.ClearMappingsCommand.Execute(null);
            Press(7);
            Assert.Equal("", row.SourceDescriptor);

            row.LoadDescriptor("Button 3");
            var source = Added("Button 4");
            row.ExtraSources.Add(source);
            source.ToggleRecordCommand.Execute(null);
            _pad.ClearMappingsCommand.Execute(null);
            Press(7);
            Assert.Empty(row.ExtraSources);
            Assert.False(_recorder.IsRecording);
        }

        /// <summary>Map All goes on with its next row after a pick in the row
        /// it stands at, as it does when the row's time runs out.</summary>
        [Fact]
        public void MapAll_GoesOnAfterAPick()
        {
            var row = Row("LeftThumbAxisX");
            _pad.IsMapAllActive = true;
            row.ToggleRecordCommand.Execute(null);
            Press(4);
            Assert.True(_pad.MapAllRecordingNeg);
            row.SelectedInput = Choice(3);
            Press(7);
            Assert.Equal("Button 3", row.SourceDescriptor);
            // The delay before the next row runs, and that row is not this
            // one again for its other direction.
            Assert.NotNull(typeof(PadViewModel).GetField("_mapAllDelayTimer", Any).GetValue(_pad));
            Assert.False(_pad.MapAllRecordingNeg);
            _pad.StopMapAll();
        }

        /// <summary>A stick's axis whose recording was stopped, or that gave
        /// way to another row's, takes no press of that other row.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AStoppedAxis_TakesNoPressOfAnotherRow(bool stopped)
        {
            var axis = Row("LeftThumbAxisY");
            axis.LoadDescriptor("Axis 1");
            axis.ToggleRecordCommand.Execute(null);
            if (stopped) axis.ToggleRecordCommand.Execute(null);
            var button = Row("ButtonA");
            button.ToggleRecordCommand.Execute(null);
            Press(7);
            Assert.Equal("Button 7", button.SourceDescriptor);
            Assert.Equal("Axis 1", axis.SourceDescriptor);
            Assert.Empty(axis.ExtraSources);
        }

        /// <summary>The pickers beside the rows, each with a Record button of
        /// its own that the window toggles: a pick and a reset end what it
        /// began.</summary>
        [Theory]
        [InlineData("GyroAimEngage", "ResetGyroAimEngageButtonCommand", "ResetGyroEngageCardCommand")]
        [InlineData("LeftTriggerRouteActivator", "ResetLeftTriggerRouteActivatorCommand", "ResetTriggerRouteCardCommand")]
        [InlineData("RightTriggerRouteActivator", "ResetRightTriggerRouteActivatorCommand", "ResetTriggerRouteCardCommand")]
        [InlineData("MouseGestureCustomEngage", "ResetMouseGestureCustomEngageCommand", "ResetMouseGesturesCardCommand")]
        [InlineData("MirrorEngage", "ResetMirrorEngageInputCommand", "ResetSoundOutputAllCommand")]
        public void APickerWithItsOwnRecord_KeepsThePick_AndTheReset(string name, string reset, string resetCard)
        {
            _pad.SelectedMappedDevice = _pad.MappedDevices[0];
            foreach (int button in new[] { 3, 7 }) _pad.SlotAvailableInputs.Add(Choice(button));
            var flag = typeof(PadViewModel).GetProperty(name + "Recording");
            var picked = typeof(PadViewModel).GetProperty(name + "SelectedInput");
            typeof(PadViewModel).GetEvent(name + "RecordRequested").AddEventHandler(_pad, new EventHandler((_, _) =>
            {
                bool on = (bool)flag.GetValue(_pad);
                flag.SetValue(_pad, !on);
                if (on) _recorder.CancelRecording();
                else _recorder.StartRecordingFreeform(0, (guid, descriptor) =>
                {
                    flag.SetValue(_pad, false);
                    picked.SetValue(_pad, new InputChoice { Descriptor = descriptor, DeviceGuid = guid });
                });
            }));
            void Record() => typeof(PadViewModel).GetMethod("Fire" + name + "Record").Invoke(_pad, null);
            string Read() => ((InputChoice)picked.GetValue(_pad))?.Descriptor;

            // The recorder's own result is taken.
            Record();
            Press(7);
            Assert.Equal("Button 7", Read());

            Record();
            Assert.True(_recorder.IsRecording);
            picked.SetValue(_pad, Choice(3));
            Press(7);
            Assert.Equal("Button 3", Read());
            Assert.False((bool)flag.GetValue(_pad));

            foreach (string command in new[] { reset, resetCard })
            {
                Record();
                ((System.Windows.Input.ICommand)typeof(PadViewModel).GetProperty(command).GetValue(_pad)).Execute(null);
                Press(7);
                Assert.Null(Read());
            }
        }

        /// <summary>Another recording takes the recorder from a Record button
        /// beside a picker, on another controller too. The button shows Record
        /// again, so a press there starts its own and ends no other.</summary>
        [Theory]
        [InlineData("GyroAimEngage")]
        [InlineData("LeftTriggerRouteActivator")]
        [InlineData("RightTriggerRouteActivator")]
        [InlineData("MouseGestureCustomEngage")]
        [InlineData("MirrorEngage")]
        public void ARecordButtonBesideAPicker_ShowsRecordAgain_WhenAnotherRecordingStarts(string name)
        {
            // As the window wires them.
            _recorder.RecordingCanceled += (_, _) => _vm.ClearRecordButtons();
            var other = _vm.Pads[1];
            other.MappedDevices.Add(_pad.MappedDevices[0]);
            var flag = typeof(PadViewModel).GetProperty(name + "Recording");
            bool Shows(PadViewModel pad) => (bool)flag.GetValue(pad);
            void Record(PadViewModel pad)
            {
                _recorder.StartRecordingFreeform(pad.PadIndex, (_, _) => flag.SetValue(pad, false));
                flag.SetValue(pad, _recorder.IsRecording);
            }

            Record(other);
            Assert.True(Shows(other));
            Record(_pad);
            Assert.Equal((false, true), (Shows(other), Shows(_pad)));

            var row = Row("ButtonA");
            row.ToggleRecordCommand.Execute(null);
            Assert.False(Shows(_pad));
            Press(7);
            Assert.Equal("Button 7", row.SourceDescriptor);

            // The window's own handler has this order: the start cancels the
            // recording before it, which clears every state.
            string window = ExtrasPageTests.RepoText("PadForge.App", "MainWindow.xaml.cs");
            int at = window.IndexOf($"pad.{name}RecordRequested += (s, e) =>", StringComparison.Ordinal);
            string handler = window.Substring(at, window.IndexOf("                };", at, StringComparison.Ordinal) - at);
            Assert.True(handler.IndexOf($"pvm.{name}Recording = _recorderService.IsRecording;", StringComparison.Ordinal)
                > handler.IndexOf("_recorderService.StartRecordingFreeform(", StringComparison.Ordinal));
            Assert.DoesNotContain($"pvm.{name}Recording = true;", handler);
        }

        /// <summary>A row gives way to a Record button beside a picker: a
        /// mode's row leaves its Stop, its mark leaves the picture, and Map
        /// All ends.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ARow_ShowsRecordAgain_WhenAButtonBesideAPickerStarts(bool mapAll)
        {
            var stop = typeof(MainWindow).GetMethod("StopRowRecording", Any);
            _pad.MapAllCancelRequested += (_, _) => stop.Invoke(_window, new object[] { _pad });
            var row = Row("LeftThumbAxisX");
            row.LoadPrimaryKind(new MappingSource { Kind = "Ramped" });
            _pad.IsMapAllActive = mapAll;
            row.ToggleRecordCommand.Execute(null);
            Assert.True(row.IsRecording);
            Assert.NotNull(_pad.CurrentRecordingTarget);

            string taken = null;
            _recorder.StartRecordingFreeform(0, (_, descriptor) => taken = descriptor);
            Assert.False(row.IsRecording);
            Assert.False(_pad.IsMapAllActive);
            Assert.Null(_pad.CurrentRecordingTarget);
            Press(7);
            Assert.Equal("Button 7", taken);
            Assert.Equal("", row.PrimaryKindSource.ParamUp ?? "");
        }

        /// <summary>A menu's opener and its controls, and a row of Opens With
        /// or of a keyboard.</summary>
        [Fact]
        public void AMenusInputs_KeepThePick_AndTheReset()
        {
            var before = PadPage.Recorder;
            PadPage.Recorder = _recorder;
            try
            {
                _recorder.RecordingCanceled += (_, _) => _vm.ClearRecordButtons();
                var menu = new MenuEditorItem(new MenuDefinitionEntry { MenuId = 1, Kind = MenuKind.Radial, CellCount = 4, HostDescriptor = "Custom" });
                _pad.Menus.Add(menu);
                void Record(MenuEditorItem.MenuRecordTarget target) => menu.BeginRecordAfterStart(target, () =>
                {
                    _recorder.StartRecordingFreeform(0, (_, descriptor) =>
                    {
                        menu.HostRecording = false;
                        menu.TryApplyRecorded(target, descriptor);
                    });
                    return _recorder.IsRecording;
                });

                Record(MenuEditorItem.MenuRecordTarget.Click);
                Press(7);
                Assert.Equal("Button 7", menu.ClickSelected);

                Record(MenuEditorItem.MenuRecordTarget.Click);
                menu.ClickSelected = "Button 3";
                Press(7);
                Assert.Equal("Button 3", menu.ClickSelected);
                Record(MenuEditorItem.MenuRecordTarget.Click);
                menu.ResetClickCommand.Execute(null);
                Press(7);
                Assert.Equal("", menu.ClickSelected);

                Record(MenuEditorItem.MenuRecordTarget.Host);
                menu.SelectedHost = menu.HostOptions.First(h => h.Descriptor == "Gamepad LeftStick");
                Assert.False(menu.HostRecording);
                Assert.False(_recorder.IsRecording);

                menu.Entry.Kind = MenuKind.Hotbar;
                Record(MenuEditorItem.MenuRecordTarget.HotbarNext);
                menu.HotbarNextSelected = "Button 3";
                Press(7);
                Assert.Equal("Button 3", menu.HotbarNextSelected);

                var keyboard = new MenuEditorItem(KeyboardMenuDefaults.Create(2, "Keyboard")) { InputChoicesProvider = () => new[] { Choice(3) } };
                _pad.Menus.Add(keyboard);
                var row = keyboard.KeyboardControlRows.First(k => !k.RecordsAnAxis);
                void RecordRow()
                {
                    _recorder.StartRecordingPress(0, press =>
                    {
                        keyboard.RecordingKeyboardRow = null;
                        keyboard.TryApplyKeyboardPress(row, press);
                    });
                    keyboard.RecordingKeyboardRow = row;
                }
                RecordRow();
                Press(7);
                Assert.Equal("Button 7", row.Input.Descriptor);
                RecordRow();
                row.ResetInputCommand.Execute(null);
                Assert.False(row.IsRecording);
                Press(7);
                Assert.Equal(row.Default.Descriptor, row.Input.Descriptor);
                RecordRow();
                row.SelectedKey = MenuEditorItem.KeyOf(new KeyboardInput("Button 3", DeviceGuid));
                Press(7);
                Assert.Equal("Button 3", row.Input.Descriptor);
                RecordRow();
                keyboard.ResetKeyboardControlsCommand.Execute(null);
                Press(7);
                Assert.Equal(row.Default.Descriptor, row.Input.Descriptor);
            }
            finally { PadPage.Recorder = before; }
        }

        /// <summary>The inputs of a shift layer, in its dialog.</summary>
        [Fact]
        public void AShiftLayersInput_KeepsThePick() => DialogTestHost.Run(() =>
        {
            var dialog = new ShiftActivatorDialog(new[] { Choice(3), Choice(7) }, null, Array.Empty<ShiftActivator>(), _recorder, 0);
            foreach (string part in new[] { "Input", "ChordSecond" })
            {
                var combo = (ComboBox)dialog.FindName(part + "Combo");
                var record = typeof(ShiftActivatorDialog).GetMethod(part + "Record_Click", Any);
                record.Invoke(dialog, new object[] { null, null });
                Press(7);
                Assert.Equal("Button 7", (combo.SelectedItem as InputChoice)?.Descriptor);
                record.Invoke(dialog, new object[] { null, null });
                Assert.True(_recorder.IsRecording);
                combo.SelectedItem = combo.Items.Cast<InputChoice>().Single(c => c.Descriptor == "Button 3");
                Press(7);
                Assert.Equal("Button 3", (combo.SelectedItem as InputChoice)?.Descriptor);
                Assert.False(_recorder.IsRecording);
            }
            dialog.Close();
        });

        /// <summary>The two Record buttons of a shift layer's dialog: the one
        /// that gave way to the other shows Record again, and a press there
        /// records for it.</summary>
        [Fact]
        public void AShiftLayersRecord_GivesWayToTheOther() => DialogTestHost.Run(() =>
        {
            var dialog = new ShiftActivatorDialog(new[] { Choice(3), Choice(7) }, null, Array.Empty<ShiftActivator>(), _recorder, 0);
            string Shown(string part) => (string)((ContentControl)dialog.FindName(part + "RecordButton")).Content;
            void Record(string part) => typeof(ShiftActivatorDialog).GetMethod(part + "Record_Click", Any).Invoke(dialog, new object[] { null, null });
            string record = Shown("Input");
            Record("Input");
            string stop = Shown("Input");
            Assert.NotEqual(record, stop);
            Record("ChordSecond");
            Assert.Equal((record, stop), (Shown("Input"), Shown("ChordSecond")));
            Record("Input");
            Assert.Equal((stop, record), (Shown("Input"), Shown("ChordSecond")));
            Press(7);
            Assert.Equal("Button 7", (((ComboBox)dialog.FindName("InputCombo")).SelectedItem as InputChoice)?.Descriptor);
            Assert.Null(((ComboBox)dialog.FindName("ChordSecondCombo")).SelectedItem);
            // Its time runs out, and it shows Record again.
            Record("Input");
            typeof(RecorderService).GetField("_recordingStartTime", Any).SetValue(_recorder, DateTime.UtcNow.AddMinutes(-1));
            Look();
            Assert.Equal((record, record), (Shown("Input"), Shown("ChordSecond")));
            dialog.Close();
        });

        /// <summary>A list as a page binds it, with its entries in the tree
        /// and no window open.</summary>
        private static ComboBox List(IEnumerable entries, object source, string property, string valuePath = null)
        {
            InputListPick.Start();
            var list = new ComboBox { ItemsSource = entries, SelectedValuePath = valuePath ?? "" };
            list.SetBinding(valuePath == null ? Selector.SelectedItemProperty : Selector.SelectedValueProperty,
                new Binding(property) { Source = source, Mode = BindingMode.TwoWay });
            return Lay(list);
        }

        private static ComboBox Lay(ComboBox list)
        {
            list.Template = (ControlTemplate)XamlReader.Parse(
                "<ControlTemplate TargetType='ComboBox' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><ItemsPresenter/></ControlTemplate>");
            list.Measure(new Size(400, 4000));
            list.Arrange(new Rect(0, 0, 400, 4000));
            return list;
        }

        /// <summary>Picks an entry with the mouse, or with Enter.</summary>
        private static void Pick(ComboBox list, Func<object, bool> entry, bool byKey = false)
        {
            var item = (ComboBoxItem)list.ItemContainerGenerator.ContainerFromItem(list.Items.Cast<object>().First(entry));
            if (!byKey)
            {
                item.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.MouseUpEvent });
                return;
            }
            using var source = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("test") { WindowStyle = 0, ParentWindow = new IntPtr(-3) });
            item.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
        }

        private static bool Is3(object entry) => (entry as InputChoice)?.Descriptor == "Button 3";

        /// <summary>The entry a list already shows, picked again while Record
        /// waits beside it: the user has chosen, and the next press replaces
        /// nothing. First the five lists beside the rows.</summary>
        [Theory]
        [InlineData("GyroAimEngage", false)]
        [InlineData("GyroAimEngage", true)]
        [InlineData("LeftTriggerRouteActivator", false)]
        [InlineData("RightTriggerRouteActivator", false)]
        [InlineData("MouseGestureCustomEngage", false)]
        [InlineData("MirrorEngage", false)]
        public void TheEntryShown_PickedAgain_StaysAtTheNextPress(string name, bool byKey)
        {
            _pad.SelectedMappedDevice = _pad.MappedDevices[0];
            foreach (int button in new[] { 3, 7 }) _pad.SlotAvailableInputs.Add(Choice(button));
            DialogTestHost.Run(() =>
            {
                _recorder.RecordingCanceled += (_, _) => _vm.ClearRecordButtons();
                var flag = typeof(PadViewModel).GetProperty(name + "Recording");
                var picked = typeof(PadViewModel).GetProperty(name + "SelectedInput");
                typeof(PadViewModel).GetEvent(name + "RecordRequested").AddEventHandler(_pad, new EventHandler((_, _) =>
                {
                    if ((bool)flag.GetValue(_pad)) { _recorder.CancelRecording(); return; }
                    _recorder.StartRecordingFreeform(0, (guid, descriptor) =>
                    {
                        flag.SetValue(_pad, false);
                        picked.SetValue(_pad, new InputChoice { Descriptor = descriptor, DeviceGuid = guid });
                    });
                    flag.SetValue(_pad, _recorder.IsRecording);
                }));
                picked.SetValue(_pad, _pad.SlotAvailableInputs[0]);
                var list = List(_pad.SlotAvailableInputs, _pad, name + "SelectedInput");
                Assert.True(Is3(list.SelectedItem));

                typeof(PadViewModel).GetMethod("Fire" + name + "Record").Invoke(_pad, null);
                Assert.True(_recorder.IsRecording);
                Pick(list, Is3, byKey);
                Assert.False((bool)flag.GetValue(_pad));
                Press(7);
                Assert.Equal("Button 3", ((InputChoice)picked.GetValue(_pad)).Descriptor);
            });
        }

        /// <summary>A row's first source, an added one and a key of a
        /// mode.</summary>
        [Fact]
        public void TheEntryARowShows_PickedAgain_StaysAtTheNextPress() => DialogTestHost.Run(() =>
        {
            var choices = new[] { Choice(3), Choice(7) };
            var row = Row("ButtonA");
            row.SelectedInput = choices[0];
            row.ToggleRecordCommand.Execute(null);
            Pick(List(choices, row, "SelectedInput"), Is3);
            Press(7);
            Assert.Equal("Button 3", row.SourceDescriptor);

            var source = Added("Button 1");
            row.ExtraSources.Add(source);
            source.SelectedInput = choices[0];
            source.ToggleRecordCommand.Execute(null);
            Pick(List(choices, source, "SelectedInput"), Is3);
            Press(7);
            Assert.Equal("Button 3", source.Descriptor);

            var axis = Row("LeftThumbAxisX");
            axis.LoadPrimaryKind(new MappingSource { Kind = "Ramped" });
            var keys = axis.PrimaryKindSource;
            keys.ParamUpInputChoice = choices[0];
            axis.ToggleRecordCommand.Execute(null);
            Assert.True(_recorder.IsRecording);
            Pick(List(choices, keys, "ParamUpInputChoice"), Is3);
            Press(7);
            Assert.Equal(("Button 3", ""), (keys.ParamUp, keys.ParamDown ?? ""));
            Assert.False(axis.IsRecording);
        });

        /// <summary>A menu's opener, its click and a keyboard's row, and a
        /// shift layer's two inputs.</summary>
        [Fact]
        public void TheEntryAMenuOrALayerShows_PickedAgain_StaysAtTheNextPress() => DialogTestHost.Run(() =>
        {
            var before = PadPage.Recorder;
            PadPage.Recorder = _recorder;
            try
            {
                _recorder.RecordingCanceled += (_, _) => _vm.ClearRecordButtons();
                var menu = new MenuEditorItem(new MenuDefinitionEntry { MenuId = 1, Kind = MenuKind.Radial, CellCount = 4, HostDescriptor = "Gamepad LeftStick", ClickDescriptor = "Button 3" });
                _pad.Menus.Add(menu);
                void Record(MenuEditorItem.MenuRecordTarget target) => menu.BeginRecordAfterStart(target, () =>
                {
                    _recorder.StartRecordingFreeform(0, (_, descriptor) => menu.TryApplyRecorded(target, descriptor));
                    return _recorder.IsRecording;
                });
                Record(MenuEditorItem.MenuRecordTarget.Click);
                Pick(List(new[] { Choice(3), Choice(7) }, menu, "ClickSelected", "Descriptor"), Is3);
                Press(7);
                Assert.Equal("Button 3", menu.ClickSelected);
                Record(MenuEditorItem.MenuRecordTarget.Host);
                Pick(List(menu.HostOptions, menu, "SelectedHost"), h => ((MenuHostOption)h).Descriptor == "Gamepad LeftStick");
                Assert.False(_recorder.IsRecording);
                Assert.Equal("Gamepad LeftStick", menu.Entry.HostDescriptor);
                // Another list of the menu ends nothing.
                Record(MenuEditorItem.MenuRecordTarget.Host);
                Pick(List(new[] { Choice(3), Choice(7) }, menu, "ClickSelected", "Descriptor"), Is3);
                Assert.True(menu.HostRecording);
                _recorder.CancelRecording();

                var keyboard = new MenuEditorItem(KeyboardMenuDefaults.Create(2, "Keyboard")) { InputChoicesProvider = () => new[] { Choice(3), Choice(7) } };
                _pad.Menus.Add(keyboard);
                var row = keyboard.KeyboardControlRows.First(k => !k.RecordsAnAxis);
                row.SelectedKey = MenuEditorItem.KeyOf(new KeyboardInput("Button 3", DeviceGuid));
                _recorder.StartRecordingPress(0, press => keyboard.TryApplyKeyboardPress(row, press));
                keyboard.RecordingKeyboardRow = row;
                Pick(List(row.ChoicesView, row, "SelectedKey", "Key"), c => ((KeyboardChoice)c).Key == row.SelectedKey);
                Press(7);
                Assert.Equal("Button 3", row.Input.Descriptor);
            }
            finally { PadPage.Recorder = before; }

            var dialog = new ShiftActivatorDialog(new[] { Choice(3), Choice(7) }, null, Array.Empty<ShiftActivator>(), _recorder, 0);
            foreach (string part in new[] { "Input", "ChordSecond" })
            {
                var list = Lay((ComboBox)dialog.FindName(part + "Combo"));
                list.SelectedItem = list.Items.Cast<InputChoice>().Single(Is3);
                typeof(ShiftActivatorDialog).GetMethod(part + "Record_Click", Any).Invoke(dialog, new object[] { null, null });
                Assert.True(_recorder.IsRecording);
                Pick(list, Is3);
                Press(7);
                Assert.True(Is3(list.SelectedItem));
            }
            dialog.Close();
        });

        /// <summary>The axis a macro's action reads, and a letter of a
        /// macro's formula that reads the virtual controller. A pick there
        /// ended no recording of the letter at all.</summary>
        [Fact]
        public void TheEntryAMacroShows_PickedAgain_StaysAtTheNextPress() => DialogTestHost.Run(() =>
        {
            var service = Service();
            var action = new MacroAction { Type = MacroActionType.SystemVolume, SourceDeviceGuid = _device.InstanceGuid, SourceDeviceAxisIndex = 2 };
            action.RecordSourceRequested += (_, _) =>
            {
                if (action.IsRecordingSource) service.StartMacroActionAxisRecording(action, 0);
                else service.StopMacroActionAxisRecording();
            };
            var tick = typeof(InputService).GetMethod("UpdateMacroActionAxisRecording", Any);
            var axes = new[] { 0, 2 }.Select(a => new { InputIndex = a }).ToArray();
            action.RecordSourceCommand.Execute(null);
            tick.Invoke(service, null);
            Pick(List(axes, action, "SourceDeviceAxisIndex", "InputIndex"), a => ReferenceEquals(a, axes[1]));
            _device.InputState.Axis[0] = 65535;
            tick.Invoke(service, null);
            Assert.Equal(2, action.SourceDeviceAxisIndex);
            Assert.False(action.IsRecordingSource);

            var engine = typeof(InputService).GetField("_inputManager", Any).GetValue(service);
            var output = new Gamepad[InputManager.MaxPads];
            typeof(InputManager).GetField("<CombinedOutputStates>k__BackingField", Any).SetValue(engine, output);
            var letter = new MacroExpressionVariable { Source = MacroTriggerSource.OutputController };
            letter.RecordRequested += (_, _) =>
            {
                if (letter.IsRecording) service.StartExpressionVariableRecording(letter, 0);
                else service.StopExpressionVariableRecording();
            };
            var look = typeof(InputService).GetMethod("UpdateExpressionVariableRecording", Any);
            var channels = new[] { MacroOutputChannel.A, MacroOutputChannel.X }.Select(c => new { Value = c }).ToArray();
            var list = List(channels, letter, "OutputChannel", "Value");
            for (int turn = 0; turn < 2; turn++)
            {
                output[0] = default;
                letter.RecordCommand.Execute(null);
                look.Invoke(service, null);
                Assert.True(letter.IsRecording);
                Pick(list, entry => ReferenceEquals(entry, channels[1]));
                output[0].Buttons = Gamepad.B;
                look.Invoke(service, null);
                Assert.Equal(MacroOutputChannel.X, letter.OutputChannel);
                Assert.False(letter.IsRecording);
            }
        });

        private InputService Service()
        {
            var service = new InputService(_vm) { SettingsService = new SettingsService(_vm) };
            typeof(InputService).GetField("_inputManager", Any).SetValue(service, RuntimeHelpers.GetUninitializedObject(typeof(InputManager)));
            return service;
        }

        /// <summary>A macro's trigger keeps the input added from the list
        /// while Record listened.</summary>
        [Fact]
        public void AMacrosTrigger_KeepsTheInputAddedFromTheList() => DialogTestHost.Run(() =>
        {
            Set("_inputService", Service());
            var service = (InputService)typeof(MainWindow).GetField("_inputService", Any).GetValue(_window);
            var macro = new MacroItem { Name = "m", PadIndex = 0, TriggerSource = MacroTriggerSource.InputDevice };
            typeof(MainWindow).GetMethod("WireMacroRecording", Any).Invoke(_window, new object[] { macro, 0 });
            var tick = typeof(InputService).GetMethod("UpdateMacroTriggerRecording", Any);
            macro.RecordTriggerCommand.Execute(null);
            Assert.True(macro.IsRecordingTrigger);
            tick.Invoke(service, null);

            var list = new ComboBox { ItemsSource = new[] { Choice(3) }, DataContext = macro };
            list.SelectedIndex = 0;
            typeof(PadPage).GetMethod("MacroTriggerPick_SelectionChanged", Any)
                .Invoke(RuntimeHelpers.GetUninitializedObject(typeof(PadPage)), new object[] { list, null });

            foreach (bool down in new[] { true, false })
            {
                _device.InputState.Buttons[7] = down;
                tick.Invoke(service, null);
            }
            service.StopMacroTriggerRecording();
            Assert.Equal(new[] { 3 }, macro.GetTriggerInputEntries().Select(e => e.RawButton));
        });

        /// <summary>The device axis a macro's action reads.</summary>
        [Fact]
        public void AMacroActionsAxis_KeepsThePick()
        {
            var service = Service();
            var action = new MacroAction { Type = MacroActionType.SystemVolume };
            var tick = typeof(InputService).GetMethod("UpdateMacroActionAxisRecording", Any);
            service.StartMacroActionAxisRecording(action, 0);
            tick.Invoke(service, null);
            Assert.True(action.IsRecordingSource);
            action.SourceDeviceGuid = _device.InstanceGuid;
            action.SourceDeviceAxisIndex = 2;
            _device.InputState.Axis[0] = 65535;
            tick.Invoke(service, null);
            Assert.Equal(2, action.SourceDeviceAxisIndex);
            Assert.False(action.IsRecordingSource);
        }

        /// <summary>Clear on a profile's shortcut while it records. With
        /// nothing pressed the combination came back.</summary>
        [Fact]
        public void AProfilesShortcut_ClearedWhileItRecords_StaysEmpty() => DialogTestHost.Run(() =>
        {
            var held = new[] { new TriggerButtonEntry { ButtonIndex = 3, DeviceInstanceGuid = _device.InstanceGuid } };
            var shortcut = new ProfileShortcutViewModel(new GlobalMacroData { TriggerEntries = held }, null, null);
            var page = RuntimeHelpers.GetUninitializedObject(typeof(ProfilesPage));
            typeof(ProfilesPage).GetMethod("ShortcutLearn_Click", Any).Invoke(page, new object[] { new Border { DataContext = shortcut }, null });
            Assert.True(shortcut.IsRecording);
            shortcut.ClearCommand.Execute(null);
            _device.InputState.Buttons[7] = true;
            typeof(ProfilesPage).GetMethod("RecordTimer_Tick", Any).Invoke(page, new object[] { null, EventArgs.Empty });
            typeof(ProfilesPage).GetMethod("CancelRecording", Any).Invoke(page, null);
            Assert.Null(shortcut.Data.TriggerEntries);
            Assert.False(shortcut.IsRecording);
        });

        /// <summary>An input that a plugin declared, reset while it waits for
        /// a press.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void APluginsInput_ResetWhileItListens_ListensNoMore(bool all)
        {
            var source = PluginInputPick.Source;
            PluginInputPick.Source = () => new[] { (_device.InstanceGuid, _device.InputState) };
            try
            {
                var set = new PluginSettingSet();
                PluginLines.Answer(set, AutomationLine.Parse("setting key=shift kind=input name=Shift"));
                var host = new PluginSettingsHost(set, null, "Test", System.Windows.Threading.Dispatcher.CurrentDispatcher);
                var item = host.Item("shift");
                item.PickCommand.Execute(null);
                Assert.True(PluginInputPick.Listening);
                (all ? host.ResetAllCommand : item.ResetCommand).Execute(null);
                Assert.False(PluginInputPick.Listening);
                Assert.Equal(PadForge.Resources.Strings.Strings.Instance.Plugins_Input_None, item.InputText);
            }
            finally
            {
                // A pick with no device to listen to ends the one before it.
                PluginInputPick.Source = () => Array.Empty<(Guid, CustomInputState)>();
                PluginInputPick.Start(null, null);
                PluginInputPick.Source = source;
            }
        }
    }
}
