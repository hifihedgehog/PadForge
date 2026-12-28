using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Xml.Serialization;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using PadForge.Views;
using Xunit;
using Strings = PadForge.Resources.Strings.Strings;

namespace PadForge.Tests
{
    /// <summary>
    /// The Profiles page's shortcuts: what Record keeps of a combination, and
    /// which controllers answer it.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class ProfileShortcutTests : IDisposable
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly GlobalMacroData[] _shortcuts = SettingsManager.GlobalMacros;

        public ProfileShortcutTests() => SettingsManager.UserDevices = new DeviceCollection();

        public void Dispose() => (SettingsManager.UserDevices, SettingsManager.GlobalMacros) = (_devices, _shortcuts);

        private static UserDevice Device(int type, string name, Guid product = default)
        {
            var state = new CustomInputState();
            Array.Fill(state.Axis, 32768);
            Array.Fill(state.Povs, -1);
            var device = new UserDevice
            {
                InstanceGuid = Guid.NewGuid(), ProductGuid = product == default ? Guid.NewGuid() : product,
                InstanceName = name, IsOnline = true, CapType = type, InputState = state,
            };
            lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(device);
            return device;
        }

        private static void Press(UserDevice device, bool down, params int[] buttons)
        {
            foreach (int button in buttons) device.InputState.Buttons[button] = down;
        }

        /// <summary>Records a shortcut with the page's own Record button, a
        /// tick after each step, and Stop at the end.</summary>
        private static ProfileShortcutViewModel Record(Guid picked, params Action[] steps)
        {
            var row = new ProfileShortcutViewModel(new GlobalMacroData { TriggerDeviceGuid = picked }, null, null);
            OnThePage(row, (page, click, tick) =>
            {
                click();
                Assert.True(row.IsRecording);
                foreach (var step in steps)
                {
                    step();
                    tick();
                }
                click();
                Assert.False(row.IsRecording);
            });
            return row;
        }

        /// <summary>Runs <paramref name="body"/> with the page, a click on the
        /// Record button of <paramref name="row"/>, which is Stop while it
        /// records, and a tick of the recording.</summary>
        private static void OnThePage(ProfileShortcutViewModel row, Action<ProfilesPage, Action, Action> body)
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var page = (ProfilesPage)RuntimeHelpers.GetUninitializedObject(typeof(ProfilesPage));
                    var click = typeof(ProfilesPage).GetMethod("ShortcutLearn_Click", Any);
                    var tick = typeof(ProfilesPage).GetMethod("RecordTimer_Tick", Any);
                    var button = new Border { DataContext = row };
                    body(page, () => click.Invoke(page, new object[] { button, null }),
                        () => tick.Invoke(page, new object[] { null, EventArgs.Empty }));
                }
                catch (Exception error) { failure = error; }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(30000), "the recording did not end");
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        }

        /// <summary>Whether the engine takes the shortcut as held.</summary>
        private static bool Held(ProfileShortcutViewModel row)
            => (bool)typeof(InputManager).GetMethod("CheckGlobalMacroTrigger", Any)
                .Invoke(RuntimeHelpers.GetUninitializedObject(typeof(InputManager)), new object[] { row.Data });

        /// <summary>A shortcut on Any Connected Device answered the
        /// controller it was recorded on and no other.</summary>
        [Fact]
        public void AnyConnectedDevice_AnswersEveryGamepad()
        {
            var own = Device(InputDeviceType.Gamepad, "Own");
            var other = Device(InputDeviceType.Gamepad, "Other");
            var raw = Device(InputDeviceType.Gamepad, "Raw", own.ProductGuid);
            raw.ForceRawJoystickMode = true;
            var row = Record(Guid.Empty, () => Press(own, true, 6, 7));
            Assert.True(Held(row));
            var s = Strings.Instance;
            Assert.Equal(new[] { (s.Btn_Back, ""), (s.Btn_Start, "") }, row.ComboParts.Select(p => (p.Name, p.DeviceTail)));
            Assert.Equal(s.Btn_Back + " + " + s.Btn_Start, row.ButtonComboDisplay);

            Press(own, false, 6, 7);
            Press(other, true, 6, 7);
            Assert.True(Held(row));
            own.IsOnline = false;
            Assert.True(Held(row));
            own.IsOnline = true;

            // One half on each is no combination, and a pad read raw has its
            // buttons elsewhere.
            Press(other, false, 7);
            Press(own, true, 7);
            Press(raw, true, 6, 7);
            Assert.False(Held(row));

            // With a controller picked it is that one alone.
            Press(own, false, 7);
            Press(other, true, 7);
            row.TriggerDeviceGuid = own.InstanceGuid;
            Assert.False(Held(row));
            Press(own, true, 6, 7);
            Assert.True(Held(row));
        }

        /// <summary>A keyboard's keys are every keyboard's. A joystick's
        /// buttons are its model's, so their keys go on naming the
        /// device.</summary>
        [Fact]
        public void AnyConnectedDevice_AnswersTheSameInputsAlone()
        {
            var keyboard = Device(InputDeviceType.Keyboard, "Keyboard");
            var secondKeyboard = Device(InputDeviceType.Keyboard, "Second Keyboard");
            var stick = Device(InputDeviceType.Joystick, "Stick");
            var sameStick = Device(InputDeviceType.Joystick, "Stick", stick.ProductGuid);
            var otherStick = Device(InputDeviceType.Joystick, "Other Stick");
            var pad = Device(InputDeviceType.Gamepad, "Pad");

            var key = Record(Guid.Empty, () => Press(keyboard, true, 0x70));
            Press(keyboard, false, 0x70);
            Assert.False(Held(key));
            Press(pad, true, 0x70);
            Press(stick, true, 0x70);
            Assert.False(Held(key));
            Press(pad, false, 0x70);
            Press(stick, false, 0x70);
            Press(secondKeyboard, true, 0x70);
            Assert.True(Held(key));
            Press(secondKeyboard, false, 0x70);

            var button = Record(Guid.Empty, () => Press(stick, true, 4));
            Assert.Equal("  Stick", Assert.Single(button.ComboParts).DeviceTail);
            Press(stick, false, 4);
            Press(otherStick, true, 4);
            Press(pad, true, 4);
            Assert.False(Held(button));
            Press(sameStick, true, 4);
            Assert.True(Held(button));
        }

        /// <summary>A combination across devices names each on its key. A
        /// third controller stands in for the gamepad beside a keyboard, and
        /// for neither of two gamepads: it would press both halves at
        /// once.</summary>
        [Fact]
        public void ACombinationAcrossDevices_StillTakesTwo()
        {
            var keyboard = Device(InputDeviceType.Keyboard, "Keyboard");
            var first = Device(InputDeviceType.Gamepad, "First");
            var second = Device(InputDeviceType.Gamepad, "Second");
            var third = Device(InputDeviceType.Gamepad, "Third");

            var mixed = Record(Guid.Empty, () => { Press(keyboard, true, 0x10); Press(first, true, 7); });
            Assert.Equal(new[] { "  Keyboard", "  First" }, mixed.ComboParts.Select(p => p.DeviceTail));
            Press(first, false, 7);
            Assert.False(Held(mixed));
            Press(third, true, 7);
            Assert.True(Held(mixed));
            Press(keyboard, false, 0x10);
            Assert.False(Held(mixed));
            Press(third, false, 7);

            var two = Record(Guid.Empty, () => { Press(first, true, 0); Press(second, true, 0); });
            Assert.Equal(2, two.Data.TriggerEntries.Length);
            Assert.True(Held(two));
            Press(second, false, 0);
            Press(third, true, 0);
            Assert.False(Held(two));
            Press(first, false, 0);
            Assert.False(Held(two));
        }

        /// <summary>The D-pad was not recorded. It is one now, with its
        /// direction, and stays one in the settings file. A shortcut of an
        /// older file reads as it did.</summary>
        [Fact]
        public void TheDPad_IsRecorded_AndKeptInTheSettingsFile()
        {
            var pad = Device(InputDeviceType.Gamepad, "Pad");
            var row = Record(Guid.Empty, () => { Press(pad, true, 6); pad.InputState.Povs[0] = 9000; });
            Assert.Equal(new[] { Strings.Instance.DevObj_Back, Strings.Instance.DevObj_DPad + " " + Strings.Instance.POV_Right },
                row.ComboParts.Select(p => p.Name));

            var xml = new XmlSerializer(typeof(GlobalMacroData));
            var text = new StringWriter();
            xml.Serialize(text, row.Data);
            var read = (GlobalMacroData)xml.Deserialize(new StringReader(text.ToString()));
            Assert.Equal(new[] { (6, -1, -1), (-1, 0, 9000) }, read.TriggerEntries.Select(e => (e.ButtonIndex, e.PovIndex, e.PovAngle)));
            // A button's entry is written as it always was.
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(text.ToString(), "<PovIndex>"));

            var again = new ProfileShortcutViewModel(read, null, null);
            Assert.True(Held(again));
            pad.InputState.Povs[0] = 0;
            Assert.False(Held(again));
            pad.InputState.Povs[0] = -1;
            Assert.False(Held(again));
        }

        /// <summary>Nobody lets two buttons go in one instant. The one let go
        /// first dropped out of the combination.</summary>
        [Fact]
        public void ACombinationLetGoUnevenly_KeepsEveryInput()
        {
            var pad = Device(InputDeviceType.Gamepad, "Pad");
            int[] Buttons(ProfileShortcutViewModel row) => row.Data.TriggerEntries.Select(e => e.ButtonIndex).ToArray();
            void Nothing() { }

            Assert.Equal(new[] { 6, 7 }, Buttons(Record(Guid.Empty,
                () => Press(pad, true, 6), () => Press(pad, true, 7), () => Press(pad, false, 6), () => Press(pad, false, 7), Nothing)));

            // The first press after the last button is up starts again.
            Assert.Equal(new[] { 1, 2 }, Buttons(Record(Guid.Empty,
                () => Press(pad, true, 6, 7), () => Press(pad, false, 6), () => Press(pad, false, 7),
                () => Press(pad, true, 1, 2), () => Press(pad, false, 1, 2))));

            // A diagonal is left through one of its halves, and is entered
            // through one.
            var diagonal = Record(Guid.Empty, () => pad.InputState.Povs[0] = 0, () => pad.InputState.Povs[0] = 4500,
                () => pad.InputState.Povs[0] = 9000, () => pad.InputState.Povs[0] = -1);
            Assert.Equal(4500, Assert.Single(diagonal.Data.TriggerEntries).PovAngle);
        }

        /// <summary>A thumb crosses a diagonal on its way to a direction. What
        /// it holds longest is the shortcut's.</summary>
        [Fact]
        public void ADirectionReachedOverADiagonal_IsTheDirection()
        {
            var pad = Device(InputDeviceType.Gamepad, "Pad");
            int Recorded(params int[] angles)
                => Assert.Single(Record(Guid.Empty, angles.Select(angle => (Action)(() => pad.InputState.Povs[0] = angle)).ToArray()).Data.TriggerEntries).PovAngle;
            Assert.Equal(0, Recorded(4500, 0, 0, 0, 0, 0, -1));
            Assert.Equal(9000, Recorded(9000, 9000, 9000, 9000, 4500, -1));
            Assert.Equal(4500, Recorded(0, 4500, 4500, 4500, 4500, 9000, -1));
        }

        /// <summary>A tag, a phrase and a chat command hold their row's "any"
        /// button beside their own. The shortcut has their own
        /// alone.</summary>
        [Theory]
        [InlineData(InputDeviceType.Nfc)]
        [InlineData(InputDeviceType.Microphone)]
        [InlineData(InputDeviceType.TwitchChat)]
        public void ANamedButton_IsTheShortcutsOneInput(int type)
        {
            var device = Device(type, "Device");
            int[] Recorded(params int[] held)
                => Record(Guid.Empty, () => Press(device, true, held), () => Press(device, false, held)).Data.TriggerEntries.Select(e => e.ButtonIndex).ToArray();
            Assert.Equal(new[] { 3 }, Recorded(0, 3));
            // Nobody registered this one.
            Assert.Equal(new[] { 0 }, Recorded(0));

            var pad = Device(InputDeviceType.Gamepad, "Pad");
            Assert.Equal(new[] { 0, 3 }, Record(Guid.Empty, () => Press(pad, true, 0, 3), () => Press(pad, false, 0, 3)).Data.TriggerEntries.Select(e => e.ButtonIndex));
        }

        /// <summary>Stop is clicked with the mouse, which is a connected device
        /// as well. The click took the place of the recorded buttons, or the
        /// pointer's way there did, and the shortcut fired at every click from
        /// then on. A click elsewhere is recorded.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TheClickOnStop_IsNotRecorded(bool swapped)
        {
            var (before, swap) = (RecordedClick.IsOnAButtonOf, RecordedClick.Swapped);
            bool onStop = true;
            RecordedClick.IsOnAButtonOf = row => onStop && row is ProfileShortcutViewModel { IsRecording: true };
            RecordedClick.Swapped = () => swapped;
            try { RecordWithClicks(on => onStop = on, swapped ? 2 : 0); }
            finally { (RecordedClick.IsOnAButtonOf, RecordedClick.Swapped) = (before, swap); }
        }

        /// <param name="click">The button that Windows takes as the
        /// left one.</param>
        private static void RecordWithClicks(Action<bool> pointerOnStop, int click)
        {
            var pad = Device(InputDeviceType.Gamepad, "Pad");
            var mouse = Device(InputDeviceType.Mouse, "Mouse");
            var keyboard = Device(InputDeviceType.Keyboard, "Keyboard");
            (Guid, int)[] Recorded(params Action[] steps)
            {
                foreach (var d in new[] { pad, mouse, keyboard }) Array.Clear(d.InputState.Buttons);
                return Record(Guid.Empty, steps).Data.TriggerEntries?.Select(e => (e.DeviceInstanceGuid, e.ButtonIndex)).ToArray();
            }
            var combo = new[] { (pad.InstanceGuid, 6), (pad.InstanceGuid, 7) };
            void Click() => Press(mouse, true, click);
            void Move(int to) => mouse.InputState.Axis[0] = to;

            Assert.Equal(combo, Recorded(() => Press(pad, true, 6, 7), () => Press(pad, false, 6, 7), () => Move(65535), () => Move(32768), Click));
            // Held until Stop is clicked.
            Assert.Equal(combo, Recorded(() => Press(pad, true, 6, 7), Click));
            // Nothing but the click.
            Assert.Null(Recorded(Click));

            Assert.Equal(new[] { (mouse.InstanceGuid, click), (keyboard.InstanceGuid, 0x11) }, Recorded(
                () => { pointerOnStop(false); Press(keyboard, true, 0x11); Click(); }, () => { Press(keyboard, false, 0x11); Press(mouse, false, click); },
                () => { pointerOnStop(true); Click(); }));
        }

        /// <summary>A trigger recorded with a light pull answers a light pull.
        /// It took 60 percent of its way however lightly it was recorded, and
        /// it takes that after a full pull. A wheel's pedal needs it after a
        /// light one too, at whichever end it rests, and stays off where it
        /// reads as the middle.</summary>
        [Theory]
        [InlineData(InputDeviceType.Gamepad, 5, 0, 25, 32)]
        [InlineData(InputDeviceType.Joystick, 2, 0, 55, 62)]
        [InlineData(InputDeviceType.Joystick, 2, 65535, 55, 62)]
        public void ATriggerRecordedLightly_AnswersALightPull(int type, int axis, int rest, int off, int on)
        {
            var device = Device(type, "Device");
            void Pull(int percent) => device.InputState.Axis[axis] = Math.Abs(rest - 65535 * percent / 100);
            void Answers(ProfileShortcutViewModel row, params (int Percent, bool Held)[] pulls)
            {
                foreach (var (percent, held) in pulls)
                {
                    Pull(percent);
                    Assert.Equal((percent, held), (percent, Held(row)));
                }
                Pull(0);
            }
            Pull(0);
            var light = Record(Guid.Empty, () => Pull(28), () => Pull(35), () => Pull(27), () => Pull(0));
            Answers(light, (0, false), (off, false), (on, true), (100, true));
            var full = Record(Guid.Empty, () => Pull(30), () => Pull(100), () => Pull(40), () => Pull(0));
            Answers(full, (0, false), (55, false), (62, true), (100, true));
        }

        /// <summary>One notch of the wheel is recorded, whether it stands at a
        /// look or comes and goes between two, and one notch that way fires
        /// the shortcut.</summary>
        [Theory]
        [InlineData(1, false)]
        [InlineData(-1, false)]
        [InlineData(1, true)]
        [InlineData(-1, true)]
        public void ANotchOfTheWheel_IsRecorded_AndFiresTheShortcut(int way, bool between)
        {
            const int Rest = SdlMouseWrapper.AxisCenter;
            var mouse = Device(InputDeviceType.Mouse, "Mouse");
            Array.Fill(mouse.InputState.Axis, Rest);
            void Turn(int notches) => mouse.InputState.Axis[2] = Rest + notches * 120 * 128;
            var row = Record(Guid.Empty, () => { }, () =>
            {
                Turn(way);
                if (!between) return;
                RecordedWheel.LookAll();
                Turn(0);
            }, () => Turn(0));
            Assert.Equal((true, 2), row.Data.TriggerEntries is { Length: 1 } entries ? (entries[0].IsAxis, entries[0].AxisIndex) : (false, 0));
            bool Fires(int notches)
            {
                Turn(notches);
                return Held(row);
            }
            Assert.Equal((true, false, false), (Fires(way), Fires(0), Fires(-way)));
        }

        /// <summary>A stick rests in the middle, and the shortcut stays off
        /// there, also when the stick was held to one side as Record was
        /// clicked.</summary>
        [Fact]
        public void AStick_StaysOffInItsMiddle()
        {
            var pad = Device(InputDeviceType.Gamepad, "Pad");
            void Push(int to) => pad.InputState.Axis[0] = to;
            var right = Record(Guid.Empty, () => Push(65535), () => Push(32768));
            Assert.False(Held(right));
            Push(65535);
            Assert.True(Held(right));
            Push(0);
            var held = Record(Guid.Empty, () => Push(32768));
            Assert.False(Held(held));
        }

        /// <summary>The buttons are mostly still held as a recording ends, and
        /// the engine took them for a press: Stop switched the profile. The
        /// recorded shortcut waits until they were let go, and so does
        /// another one on some of the same buttons. The next press runs
        /// each.</summary>
        [Theory]
        [InlineData("Stop")]
        [InlineData("Time limit")]
        [InlineData("Clear")]
        public void ARecordingThatEndsWithItsButtonsHeld_RunsNoShortcut(string end)
        {
            var pad = Device(InputDeviceType.Gamepad, "Pad");
            var one = new GlobalMacroData
            {
                SwitchMode = SwitchProfileMode.ToggleWindow,
                TriggerEntries = new[]
                {
                    new TriggerButtonEntry { ButtonIndex = 6, DeviceInstanceGuid = pad.InstanceGuid, DeviceProductGuid = pad.ProductGuid },
                },
            };
            var row = new ProfileShortcutViewModel(new GlobalMacroData { SwitchMode = SwitchProfileMode.ToggleWindow }, null, null);
            SettingsManager.GlobalMacros = new[] { one, row.Data };

            var engine = new InputManager();
            var service = (InputService)RuntimeHelpers.GetUninitializedObject(typeof(InputService));
            typeof(InputService).GetField("_inputManager", Any).SetValue(service, engine);
            // Whether a pass of the engine runs a shortcut.
            bool Runs()
            {
                engine.PendingToggleWindow = false;
                typeof(InputManager).GetMethod("EvaluateGlobalMacros", Any).Invoke(engine, null);
                return engine.PendingToggleWindow;
            }

            OnThePage(row, (page, click, tick) =>
            {
                page.InputService = service;
                Assert.False(Runs());
                click();
                Press(pad, true, 6, 7);
                tick();
                Assert.False(Runs());

                if (end == "Clear") row.ClearCommand.Execute(null);
                if (end == "Time limit") typeof(ProfilesPage).GetField("_recordStartTime", Any).SetValue(page, DateTime.UtcNow.AddSeconds(-6));
                if (end == "Stop") click();
                else tick();
                Assert.False(row.IsRecording);
                Assert.False(engine.SuppressGlobalMacros);

                Assert.False(Runs(), "a shortcut ran as the recording ended");
                Assert.False(Runs());
                Press(pad, false, 6, 7);
                Assert.False(Runs());
                Press(pad, true, 6);
                Assert.True(Runs(), "the shortcut on one of the buttons");
                Press(pad, true, 7);
                Assert.Equal(end != "Clear", Runs());
            });
        }

        /// <summary>Learn on another shortcut ends the recording as Stop does.
        /// The first row showed what it had recorded, and nothing saved it.
        /// With nothing recorded the row has its old combination back, and what
        /// Clear took stays gone.</summary>
        [Theory]
        [InlineData("Pressed", new[] { 6, 7 }, 1)]
        [InlineData("Nothing", new[] { 3 }, 0)]
        [InlineData("Cleared", new int[0], 1)]
        public void LearnOnAnotherShortcut_EndsTheFirstAsStopDoes(string what, int[] kept, int saves)
        {
            var pad = Device(InputDeviceType.Gamepad, "Pad");
            int saved = 0;
            var first = new ProfileShortcutViewModel(new GlobalMacroData
            {
                TriggerEntries = new[]
                {
                    new TriggerButtonEntry { ButtonIndex = 3, DeviceInstanceGuid = pad.InstanceGuid, DeviceProductGuid = pad.ProductGuid },
                },
            }, null, _ => saved++);
            var second = new ProfileShortcutViewModel(new GlobalMacroData(), null, null);
            OnThePage(first, (page, click, tick) =>
            {
                void LearnOnTheSecond() => typeof(ProfilesPage).GetMethod("ShortcutLearn_Click", Any)
                    .Invoke(page, new object[] { new Border { DataContext = second }, null });
                click();
                if (what != "Nothing") Press(pad, true, 6, 7);
                tick();
                if (what == "Cleared") first.ClearCommand.Execute(null);
                LearnOnTheSecond();
                Assert.False(first.IsRecording);
                Assert.True(second.IsRecording);
                Assert.Equal(kept, (first.Data.TriggerEntries ?? Array.Empty<TriggerButtonEntry>()).Select(e => e.ButtonIndex));
                Assert.Equal(saves, saved);
                LearnOnTheSecond();
                Assert.False(second.IsRecording);
            });
        }

        /// <summary>A shortcut to a profile that has been deleted does
        /// nothing, as a macro's does. One to a profile there is, and one to
        /// Default, ask for it.</summary>
        [Theory]
        [InlineData("gone", "\0")]
        [InlineData("p1", "p1")]
        [InlineData(null, null)]
        public void AShortcutToADeletedProfile_DoesNothing(string target, string asked)
        {
            var saved = SettingsManager.Profiles;
            try
            {
                SettingsManager.Profiles = new() { new ProfileData { Id = "p1", Name = "Racing" } };
                var engine = new InputManager();
                typeof(InputManager).GetMethod("HandleGlobalMacroAction", Any)!.Invoke(engine,
                    new object[] { new GlobalMacroData { SwitchMode = SwitchProfileMode.Specific, TargetProfileId = target } });
                Assert.Equal(asked, engine.PendingProfileSwitchId);
                Assert.Equal(asked != "\0", engine.PendingProfileSwitchIsManual);
            }
            finally
            {
                SettingsManager.Profiles = saved;
            }
        }
    }
}
