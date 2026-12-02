using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Threading;
using System.Xml.Serialization;
using PadForge.Common.TouchController;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Resources.Strings;
using PadForge.Services;
using PadForge.Services.TouchController;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The Touch Controller's three macros (#599, ordinals 73 to 75). Toggle
    /// Touch Controller flips the profile's switch, Show Touch Controller Pad
    /// shows a pad by its name or the next or the previous one, and Touch
    /// Controller While Held shows the pad while held. The engine raises a
    /// flag and wakes the UI timer, and the UI tick carries it to the
    /// service, as the magnifier's macros are carried.
    /// </summary>
    [Collection("TouchControllerStatics")]
    public sealed class TouchControllerMacroTests : IDisposable
    {
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;

        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly List<ProfileData> _profiles = SettingsManager.Profiles;
        private readonly string _active = SettingsManager.ActiveProfileId;
        private readonly ProfileData _pendingDefault = SettingsManager.PendingDefaultSnapshot;
        private readonly bool[] _created = SettingsManager.SlotCreated;
        private readonly bool[] _enabled = SettingsManager.SlotEnabled;
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        private readonly TouchControllerPadData[] _pads = TouchControllerPads.Saved();

        public TouchControllerMacroTests()
        {
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.Profiles = new List<ProfileData>();
            SettingsManager.ActiveProfileId = null;
            SettingsManager.PendingDefaultSnapshot = null;
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            TouchControllerPads.Load(null);
        }

        public void Dispose()
        {
            SettingsManager.UserSettings = _settings;
            SettingsManager.UserDevices = _devices;
            SettingsManager.Profiles = _profiles;
            SettingsManager.ActiveProfileId = _active;
            SettingsManager.PendingDefaultSnapshot = _pendingDefault;
            SettingsManager.SlotCreated = _created;
            SettingsManager.SlotEnabled = _enabled;
            SettingsManager.SlotMappingSets = _sets;
            TouchControllerPads.Load(_pads);
        }

        private static string Text(params string[] parts) => ExtrasPageTests.RepoText(parts).Replace("\r", "");

        private static int CountOf(string text, string part)
        {
            int n = 0;
            for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
                n++;
            return n;
        }

        /// <summary>A step that types nothing into the host.</summary>
        private static MacroAction Step(MacroActionType type) => new() { Type = type, KeyString = "", KeyCode = 0xFC };

        private static MacroItem PressMacro(MacroAction action, bool raw)
        {
            var m = new MacroItem
            {
                Name = "599",
                IsEnabled = true,
                PadIndex = 0,
                TriggerMode = MacroTriggerMode.OnPress,
                RepeatMode = MacroRepeatMode.Once,
                ConsumeTriggerButtons = false,
            };
            if (raw) m.TriggerCustomButtons = "00000001,00000000,00000000,00000000";
            else m.TriggerButtons = Gamepad.A;
            m.Actions.Add(action);
            return m;
        }

        private static void Press(InputManager im, MacroItem[] macros, bool raw, bool down)
        {
            if (raw)
            {
                var state = RawHidState.Create(8, 32, 1);
                if (down) state.Buttons[0] = 1;
                im.EvaluateSlotMacrosExtended(ref state, macros);
            }
            else
            {
                var gp = down ? new Gamepad { Buttons = Gamepad.A } : new Gamepad();
                im.EvaluateSlotMacros(ref gp, macros);
            }
        }

        private static void OnSta(Action body)
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try { body(); }
                catch (Exception e) { failure = e; }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "the run timed out");
            if (failure != null) throw new Exception(failure.Message, failure);
        }

        // ── Where the actions sit ──

        [Fact]
        public void TheActions_SitInBothLoops_AndInTheList()
        {
            string loops = Text("PadForge.App", "Common", "Input", "InputManager.Step4b.EvaluateMacros.cs");
            Assert.Equal(2, CountOf(loops, "RequestTouchControllerToggle();"));
            Assert.Equal(2, CountOf(loops, "RequestTouchControllerPad(action.TouchControllerPadStep, action.TouchControllerPadName);"));
            Assert.Equal(2, CountOf(loops, "NoteTouchControllerHeld();"));
            Assert.Contains("or MacroActionType.TouchControllerWhileHeld;", loops);

            // In the Layers group, after Magnifier While Held, each with its
            // tooltip.
            var s = Strings.Instance;
            var order = MacroTypeCatalog.Choices.Select(c => c.Type).ToList();
            int magnifier = order.IndexOf(MacroActionType.MagnifierWhileHeld);
            Assert.Equal(new[] { MacroActionType.ToggleTouchController, MacroActionType.ShowTouchControllerPad, MacroActionType.TouchControllerWhileHeld },
                order.Skip(magnifier + 1).Take(3));
            var byType = MacroTypeCatalog.Choices.ToDictionary(c => c.Type);
            Assert.Equal((s.MacroAction_ToggleTouchController, s.Macro_Cat_Layers, s.MacroAction_ToggleTouchController_Tooltip),
                (byType[MacroActionType.ToggleTouchController].Label, byType[MacroActionType.ToggleTouchController].Category, byType[MacroActionType.ToggleTouchController].Tooltip));
            Assert.Equal((s.MacroAction_Type_ShowTouchControllerPad, s.Macro_Cat_Layers, s.MacroAction_ShowTouchControllerPad_Tooltip),
                (byType[MacroActionType.ShowTouchControllerPad].Label, byType[MacroActionType.ShowTouchControllerPad].Category, byType[MacroActionType.ShowTouchControllerPad].Tooltip));
            Assert.Equal((s.MacroAction_Type_TouchControllerWhileHeld, s.Macro_Cat_Layers, s.MacroAction_TouchControllerWhileHeld_Tooltip),
                (byType[MacroActionType.TouchControllerWhileHeld].Label, byType[MacroActionType.TouchControllerWhileHeld].Category, byType[MacroActionType.TouchControllerWhileHeld].Tooltip));

            Assert.Equal(s.MacroAction_ToggleTouchController, Step(MacroActionType.ToggleTouchController).DisplayText);
            Assert.Equal(s.MacroAction_Type_TouchControllerWhileHeld, Step(MacroActionType.TouchControllerWhileHeld).DisplayText);
        }

        // ── The Show step's fields ──

        /// <summary>Show Touch Controller Pad's fields: Next by default, the
        /// name box only for a pad by name, a summary that names the choice,
        /// the pads' names in the pads' order, and a reset to Next with no
        /// name.</summary>
        [Fact]
        public void TheShowStep_NamesItsPad_OrTheNextOrThePrevious()
        {
            var s = Strings.Instance;
            string format = s.MacroAction_ShowTouchControllerPad_Format;
            var step = Step(MacroActionType.ShowTouchControllerPad);
            Assert.True(step.IsTouchControllerPadType);
            Assert.False(Step(MacroActionType.ToggleTouchController).IsTouchControllerPadType);
            Assert.Equal(TouchControllerPadStep.Next, step.TouchControllerPadStep);
            Assert.False(step.ShowsTouchControllerPadName);
            Assert.Equal(string.Format(format, s.MacroAction_ShowTouchControllerPad_Next), step.DisplayText);

            step.TouchControllerPadStepIndex = 2;
            Assert.Equal(TouchControllerPadStep.Previous, step.TouchControllerPadStep);
            Assert.Equal(string.Format(format, s.MacroAction_ShowTouchControllerPad_Previous), step.DisplayText);

            var changed = new List<string>();
            step.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
            step.TouchControllerPadStepIndex = 0;
            Assert.Equal(TouchControllerPadStep.Named, step.TouchControllerPadStep);
            Assert.Contains(nameof(MacroAction.ShowsTouchControllerPadName), changed);
            Assert.True(step.ShowsTouchControllerPadName);
            // A step that names no pad reads as the step alone.
            Assert.Equal(s.MacroAction_Type_ShowTouchControllerPad, step.DisplayText);
            step.TouchControllerPadName = "Arcade";
            Assert.Equal(string.Format(format, "Arcade"), step.DisplayText);
            step.TouchControllerPadName = null;
            Assert.Equal("", step.TouchControllerPadName);

            // A number past the list reads as Next.
            step.TouchControllerPadStep = (TouchControllerPadStep)9;
            Assert.Equal(TouchControllerPadStep.Next, step.TouchControllerPadStep);

            // The reset.
            step.TouchControllerPadStep = TouchControllerPadStep.Named;
            step.TouchControllerPadName = "Arcade";
            Assert.True(MacroAction.CanResetSetting(nameof(MacroAction.TouchControllerPadStep)));
            step.ResetSettingCommand.Execute(nameof(MacroAction.TouchControllerPadStep));
            Assert.Equal(TouchControllerPadStep.Next, step.TouchControllerPadStep);
            Assert.Equal("", step.TouchControllerPadName);

            // The name box offers the pads' names once each, in the pads'
            // order.
            Assert.Empty(step.TouchControllerPadChoices);
            TouchControllerPads.Save(TouchControllerStarters.Make(TouchControllerStarter.Racing, "Zed"));
            TouchControllerPads.Save(TouchControllerStarters.Make(TouchControllerStarter.FullGamepad, "Arcade"));
            TouchControllerPads.Save(TouchControllerStarters.Make(TouchControllerStarter.Handheld, "Arcade"));
            Assert.Equal(new[] { "Arcade", "Zed" }, step.TouchControllerPadChoices);
        }

        /// <summary>The Pad box reads the pads' names again as its list opens:
        /// a pad made or renamed after the row was made is offered, and the
        /// name typed stays.</summary>
        [Fact]
        public void ThePadBox_OffersAPadMadeAfterTheRow_WhenItOpens()
        {
            TouchControllerPads.Save(TouchControllerStarters.Make(TouchControllerStarter.Racing, "Zed"));
            TouchControllerRendererTests.OnSta(() =>
            {
                var step = Step(MacroActionType.ShowTouchControllerPad);
                step.TouchControllerPadStep = TouchControllerPadStep.Named;
                step.TouchControllerPadName = "Zed";
                var box = new System.Windows.Controls.ComboBox { IsEditable = true, DataContext = step };
                box.SetBinding(System.Windows.Controls.ItemsControl.ItemsSourceProperty, new System.Windows.Data.Binding(nameof(MacroAction.TouchControllerPadChoices)));
                box.SetBinding(System.Windows.Controls.ComboBox.TextProperty, new System.Windows.Data.Binding(nameof(MacroAction.TouchControllerPadName))
                    { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.LostFocus });
                Assert.Equal(new[] { "Zed" }, box.Items.Cast<string>());
                Assert.Equal("Zed", box.Text);

                // A pad made, and the one named renamed, after the row.
                TouchControllerPads.Save(TouchControllerStarters.Make(TouchControllerStarter.FullGamepad, "Arcade"));
                var zed = TouchControllerPads.Ordered().Single(p => p.Name == "Zed");
                zed.Name = "Couch";
                TouchControllerPads.Save(zed);
                PadForge.Views.PadPage.RereadChoices(box);
                Assert.Equal(new[] { "Arcade", "Couch" }, box.Items.Cast<string>());
                Assert.Equal("Zed", box.Text);
                Assert.Equal("Zed", step.TouchControllerPadName);
            });
        }

        /// <summary>The step's choice and name survive a save and a load, and
        /// only a Show step writes them to the file.</summary>
        [Fact]
        public void TheShowStep_SurvivesASaveAndALoad()
        {
            var macro = new MacroItem { Name = "Pads" };
            var named = Step(MacroActionType.ShowTouchControllerPad);
            named.TouchControllerPadStep = TouchControllerPadStep.Named;
            named.TouchControllerPadName = "Arcade";
            var previous = Step(MacroActionType.ShowTouchControllerPad);
            previous.TouchControllerPadStep = TouchControllerPadStep.Previous;
            macro.Actions.Add(named);
            macro.Actions.Add(previous);
            macro.Actions.Add(Step(MacroActionType.ToggleTouchController));
            macro.Actions.Add(Step(MacroActionType.TouchControllerWhileHeld));

            var data = SettingsService.BuildMacroDataForMacro(macro, 0);
            var back = SettingsService.LoadMacroFromData(data, VirtualControllerType.Xbox, null);
            Assert.Equal(new[] { MacroActionType.ShowTouchControllerPad, MacroActionType.ShowTouchControllerPad, MacroActionType.ToggleTouchController, MacroActionType.TouchControllerWhileHeld },
                back.Actions.Select(a => a.Type));
            Assert.Equal((TouchControllerPadStep.Named, "Arcade"), (back.Actions[0].TouchControllerPadStep, back.Actions[0].TouchControllerPadName));
            Assert.Equal((TouchControllerPadStep.Previous, ""), (back.Actions[1].TouchControllerPadStep, back.Actions[1].TouchControllerPadName));

            // The file carries the choice by its name, on the Show steps
            // alone, and a name only where one was given.
            var writer = new StringWriter();
            new XmlSerializer(typeof(MacroData)).Serialize(writer, data);
            string xml = writer.ToString();
            Assert.Equal(1, CountOf(xml, "<TouchControllerPadStep>Named</TouchControllerPadStep>"));
            Assert.Equal(1, CountOf(xml, "<TouchControllerPadStep>Previous</TouchControllerPadStep>"));
            Assert.Equal(2, CountOf(xml, "<TouchControllerPadStep>"));
            Assert.Equal(1, CountOf(xml, "<TouchControllerPadName>Arcade</TouchControllerPadName>"));
            Assert.Equal(1, CountOf(xml, "<TouchControllerPadName>"));
            var read = (MacroData)new XmlSerializer(typeof(MacroData)).Deserialize(new StringReader(xml));
            var again = SettingsService.LoadMacroFromData(read, VirtualControllerType.Xbox, null);
            Assert.Equal((TouchControllerPadStep.Named, "Arcade"), (again.Actions[0].TouchControllerPadStep, again.Actions[0].TouchControllerPadName));
            Assert.Equal(TouchControllerPadStep.Previous, again.Actions[1].TouchControllerPadStep);
        }

        /// <summary>The Show step's fields on the macro editor, in the order
        /// of <see cref="TouchControllerPadStep"/>.</summary>
        [Fact]
        public void TheEditor_ShowsTheStepsFields()
        {
            string page = Text("PadForge.App", "Views", "PadPage.xaml");
            Assert.Contains("<controls:ShownPart PartTemplate=\"{StaticResource StepFieldsTouchControllerPad}\" Show=\"{Binding IsTouchControllerPadType}\"/>", page);
            int start = page.IndexOf("<DataTemplate x:Key=\"StepFieldsTouchControllerPad\">", StringComparison.Ordinal);
            Assert.True(start > 0, "the Show step's fields are gone");
            string part = page.Substring(start, page.IndexOf("</DataTemplate>", start, StringComparison.Ordinal) - start);
            Assert.Contains("SelectedIndex=\"{Binding TouchControllerPadStepIndex}\"", part);
            Assert.Contains("Text=\"{Binding TouchControllerPadName, UpdateSourceTrigger=LostFocus}\"", part);
            Assert.Contains("ItemsSource=\"{Binding TouchControllerPadChoices}\" DropDownOpened=\"TouchControllerPadName_DropDownOpened\"", part);
            Assert.Contains("Visibility=\"{Binding ShowsTouchControllerPadName, Converter={StaticResource BoolToVisibilityConverter}}\"", part);
            Assert.Contains("CommandParameter=\"TouchControllerPadStep\"", part);
            int named = part.IndexOf("MacroAction_ShowTouchControllerPad_Named", StringComparison.Ordinal);
            int next = part.IndexOf("MacroAction_ShowTouchControllerPad_Next", StringComparison.Ordinal);
            int previous = part.IndexOf("MacroAction_ShowTouchControllerPad_Previous", StringComparison.Ordinal);
            Assert.True(named > 0 && named < next && next < previous, "the choices are out of the enum's order");
            Assert.Equal(0, (int)TouchControllerPadStep.Named);
            Assert.Equal(1, (int)TouchControllerPadStep.Next);
            Assert.Equal(2, (int)TouchControllerPadStep.Previous);
        }

        // ── The engine ──

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TheMacros_RaiseTheirRequests(bool raw)
        {
            var toggle = new InputManager();
            Press(toggle, new[] { PressMacro(Step(MacroActionType.ToggleTouchController), raw) }, raw, true);
            Assert.Equal(1, toggle.ToggleTouchControllerRequested);
            Assert.Null(toggle.PendingTouchControllerPad);

            var named = new InputManager();
            var show = Step(MacroActionType.ShowTouchControllerPad);
            show.TouchControllerPadStep = TouchControllerPadStep.Named;
            show.TouchControllerPadName = "Arcade";
            Press(named, new[] { PressMacro(show, raw) }, raw, true);
            Assert.Equal(new TouchControllerPadRequest(TouchControllerPadStep.Named, "Arcade"), named.PendingTouchControllerPad);
            Assert.Equal(0, named.ToggleTouchControllerRequested);

            var previous = new InputManager();
            var back = Step(MacroActionType.ShowTouchControllerPad);
            back.TouchControllerPadStep = TouchControllerPadStep.Previous;
            Press(previous, new[] { PressMacro(back, raw) }, raw, true);
            Assert.Equal(new TouchControllerPadRequest(TouchControllerPadStep.Previous, ""), previous.PendingTouchControllerPad);
        }

        /// <summary>While Held beats each frame while held, and the hold
        /// lapses a moment after release, Magnifier While Held's
        /// contract.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TheHold_LastsWhileHeld_AndLapsesAfter(bool raw)
        {
            var im = new InputManager();
            var macros = new[] { PressMacro(Step(MacroActionType.TouchControllerWhileHeld), raw) };
            Assert.False(im.TouchControllerHeld);
            Press(im, macros, raw, true);
            Assert.True(im.TouchControllerHeld);
            Press(im, macros, raw, true);
            Assert.True(im.TouchControllerHeld);
            Press(im, macros, raw, false);
            Thread.Sleep(InputManager.TouchControllerHoldMs * 3);
            Press(im, macros, raw, false);
            Assert.False(im.TouchControllerHeld);
            Assert.False(im.MagnifierHeld);
        }

        // ── The UI tick ──

        private static void Set(InputService service, string field, object value)
            => (typeof(InputService).GetField(field, Fields) ?? throw new MissingFieldException(field)).SetValue(service, value);

        private static T Get<T>(InputService service, string field)
            => (T)(typeof(InputService).GetField(field, Fields) ?? throw new MissingFieldException(field)).GetValue(service);

        private static void Tick(InputService service)
            => (typeof(InputService).GetMethod("TickTouchController", Fields) ?? throw new MissingMethodException("TickTouchController")).Invoke(service, null);

        /// <summary>Each macro, run through the engine, reaches the service on
        /// the next UI tick, and the tick takes each request once.</summary>
        [Fact]
        public void TheTick_CarriesEachMacro_ToTheService()
            => OnSta(() =>
            {
                var vm = new MainViewModel();
                var input = new InputService(vm);
                var engine = new InputManager();
                Set(input, "_inputManager", engine);
                try
                {
                    var touch = input.TouchController;
                    Assert.NotNull(touch);
                    string racing = TouchControllerPads.Save(TouchControllerStarters.Make(TouchControllerStarter.Racing, "Racing"));
                    string arcade = TouchControllerPads.Save(TouchControllerStarters.Make(TouchControllerStarter.FullGamepad, "Arcade"));

                    Press(engine, new[] { PressMacro(Step(MacroActionType.ToggleTouchController), false) }, false, true);
                    Tick(input);
                    Assert.True(vm.Dashboard.EnableTouchController);
                    Assert.Equal(0, engine.ToggleTouchControllerRequested);
                    Tick(input);
                    Assert.True(vm.Dashboard.EnableTouchController);

                    var show = Step(MacroActionType.ShowTouchControllerPad);
                    show.TouchControllerPadStep = TouchControllerPadStep.Named;
                    show.TouchControllerPadName = "racing";
                    Press(engine, new[] { PressMacro(show, false) }, false, true);
                    Tick(input);
                    Assert.Equal(racing, vm.Dashboard.TouchControllerPadId);
                    Assert.Null(engine.PendingTouchControllerPad);
                    Press(engine, new[] { PressMacro(Step(MacroActionType.ShowTouchControllerPad), false) }, false, true);
                    Tick(input);
                    Assert.Equal(arcade, vm.Dashboard.TouchControllerPadId);

                    vm.Dashboard.EnableTouchController = false;
                    var hold = new[] { PressMacro(Step(MacroActionType.TouchControllerWhileHeld), false) };
                    Press(engine, hold, false, true);
                    Tick(input);
                    Assert.True(touch.WhileHeld);
                    Assert.True(Get<bool>(input, "_touchControllerHeld"));
                    Press(engine, hold, false, false);
                    Thread.Sleep(InputManager.TouchControllerHoldMs * 3);
                    Tick(input);
                    Assert.False(touch.WhileHeld);
                    Assert.False(Get<bool>(input, "_touchControllerHeld"));
                    Assert.False(vm.Dashboard.EnableTouchController);
                }
                finally
                {
                    Set(input, "_inputManager", null);
                    input.Dispose();
                }
            });
    }
}
