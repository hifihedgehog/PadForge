using System;
using System.Collections.Generic;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// A press leg that was cut short still owes its key-up.
    ///
    /// <para>The leg sends its down on the tick it becomes current and its up
    /// when the duration elapses. Every other way a run can end retired the
    /// pending entry without that up, so a macro stopped mid-press left the
    /// key down in the operating system with nothing left to release it. The
    /// engine stop was the plainest case: the method whose whole purpose is to
    /// strand nothing cleared the pending set wholesale.</para>
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class MacroPressLegReleaseTests
    {
        private static HashSet<MacroAction> Pending(InputManager im)
        {
            var f = typeof(InputManager).GetField("_pressDownSent",
                BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(f);
            return (HashSet<MacroAction>)f.GetValue(im);
        }

        private static void ReleasePendingPress(InputManager im, MacroAction a)
        {
            var m = typeof(InputManager).GetMethod("ReleasePendingPress",
                BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(m);
            m.Invoke(im, new object[] { a });
        }

        private static MacroAction KeyPress(int vk) => new MacroAction
        {
            Type = MacroActionType.KeyPress,
            KeyCode = vk,
            DurationMs = 5000,
        };

        /// <summary>The owed up retires the entry. Whether the keystroke
        /// reaches the operating system is not observable from a test, so the
        /// pin is that the leg is no longer pending and therefore no longer
        /// held by this engine.</summary>
        [Fact]
        public void ReleasingAPendingPressRetiresIt()
        {
            var im = new InputManager();
            var action = KeyPress(0x41);
            Pending(im).Add(action);

            ReleasePendingPress(im, action);

            Assert.DoesNotContain(action, Pending(im));
        }

        /// <summary>Releasing one leg does not retire another that holds the
        /// same key. The operating system keeps a single logical state per
        /// key, so the up is withheld while a second holder still wants it
        /// down, which would otherwise trade a stuck key for a dropped one.</summary>
        [Fact]
        public void AnotherHolderOfTheSameKeyIsLeftAlone()
        {
            var im = new InputManager();
            var first = KeyPress(0x41);
            var second = KeyPress(0x41);
            Pending(im).Add(first);
            Pending(im).Add(second);

            ReleasePendingPress(im, first);

            Assert.DoesNotContain(first, Pending(im));
            Assert.Contains(second, Pending(im));
        }

        /// <summary>The engine stop drains every owed up instead of dropping
        /// the whole set. Whether a keystroke reaches the operating system is
        /// not observable from here, and clearing the set empties it either
        /// way, so the drain itself is pinned against the source the way this
        /// project pins its other uninstrumentable contracts.</summary>
        [Fact]
        public void TheEngineStopDrainsRatherThanDropsTheOwedReleases()
        {
            var d = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !System.IO.File.Exists(System.IO.Path.Combine(d.FullName, "PadForge.sln")))
                d = d.Parent;
            Assert.NotNull(d);
            string src = System.IO.File.ReadAllText(System.IO.Path.Combine(d.FullName,
                "PadForge.App", "Common", "Input", "InputManager.Step4b.EvaluateMacros.cs"));

            int stop = src.IndexOf("internal void ReleaseAllLatchedMacroKeys()", StringComparison.Ordinal);
            Assert.True(stop > 0, "the engine stop is gone");
            int end = src.IndexOf("\n        }", stop, StringComparison.Ordinal);
            string body = src.Substring(stop, end - stop);

            Assert.Contains("ReleasePendingPress(", body);
            // And the drain runs BEFORE the set is emptied, or it drains nothing.
            Assert.True(body.IndexOf("ReleasePendingPress(", StringComparison.Ordinal)
                      < body.IndexOf("_pressDownSent.Clear();", StringComparison.Ordinal),
                "the set is cleared before the owed releases are drained");
        }

        [Fact]
        public void TheEngineStopEmptiesThePendingSet()
        {
            var im = new InputManager();
            Pending(im).Add(KeyPress(0x41));
            Pending(im).Add(KeyPress(0x42));
            var mouse = new MacroAction { Type = MacroActionType.MouseButtonPress, DurationMs = 5000 };
            Pending(im).Add(mouse);
            Assert.Equal(3, Pending(im).Count);

            im.ReleaseAllLatchedMacroKeys();

            Assert.Empty(Pending(im));
        }

        /// <summary>Ending a run drains the legs that run owns, and leaves
        /// another macro's alone.</summary>
        [Fact]
        public void EndingARunDrainsOnlyItsOwnLegs()
        {
            var im = new InputManager();
            var mine = KeyPress(0x41);
            var theirs = KeyPress(0x42);

            var macro = new MacroItem { Name = "mine" };
            macro.Actions.Add(mine);

            Pending(im).Add(mine);
            Pending(im).Add(theirs);

            var end = typeof(InputManager).GetMethod("EndMacroRun",
                BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(end);
            end.Invoke(im, new object[] { macro });

            Assert.DoesNotContain(mine, Pending(im));
            Assert.Contains(theirs, Pending(im));
        }

        /// <summary>Positive control: a leg that was never pending is not
        /// disturbed, so the helper does not send unowed releases.</summary>
        [Fact]
        public void ALegThatWasNeverPressedOwesNothing()
        {
            var im = new InputManager();
            var action = KeyPress(0x41);

            ReleasePendingPress(im, action);

            Assert.Empty(Pending(im));
        }

        // ── Every way a run ends sends the up its press leg owes ──
        //
        // The release stop of a Repeat Until Release run, the next press that
        // ends an Until Next Press run and a hold pair's cancel of its twin
        // each ended the run without the up, so a key held for a duration
        // stayed down in Windows until the macro next ran that leg.

        /// <summary>A key code no keyboard has (VK_NONAME), so nothing a test
        /// sends could type even outside the test host's fence.</summary>
        private const int InertKey = 0xFC;

        private static MacroAction InertLeg() => new MacroAction
        {
            Type = MacroActionType.KeyPress,
            KeyCode = InertKey,
            KeyString = "",
            DurationMs = 60000,
        };

        private static MacroItem OnA(MacroTriggerMode mode, MacroRepeatMode repeat, MacroAction leg, int pairId = 0)
        {
            var m = new MacroItem
            {
                Name = "leg",
                IsEnabled = true,
                PadIndex = 0,
                TriggerButtons = Gamepad.A,
                TriggerMode = mode,
                RepeatMode = repeat,
                ConsumeTriggerButtons = false,
                PairId = pairId,
            };
            m.Actions.Add(leg);
            return m;
        }

        [Fact]
        public void AReleaseMidLeg_SendsTheLegsUp()
        {
            var im = new InputManager();
            var leg = InertLeg();
            var macros = new[] { OnA(MacroTriggerMode.WhileHeld, MacroRepeatMode.UntilRelease, leg) };

            var gp = new Gamepad { Buttons = Gamepad.A };
            im.EvaluateSlotMacros(ref gp, macros);
            Assert.Contains(leg, Pending(im));

            gp = new Gamepad();
            im.EvaluateSlotMacros(ref gp, macros);
            Assert.False(macros[0].IsExecuting);
            Assert.DoesNotContain(leg, Pending(im));
        }

        [Fact]
        public void AReleaseMidLeg_SendsTheLegsUp_OnAnExtendedSlot()
        {
            var im = new InputManager();
            var leg = InertLeg();
            var m = new MacroItem
            {
                Name = "legX",
                IsEnabled = true,
                PadIndex = 0,
                TriggerCustomButtons = "00000001,00000000,00000000,00000000",
                TriggerMode = MacroTriggerMode.WhileHeld,
                RepeatMode = MacroRepeatMode.UntilRelease,
                ConsumeTriggerButtons = false,
            };
            m.Actions.Add(leg);
            var macros = new[] { m };

            var raw = RawHidState.Create(8, 32, 1);
            raw.Buttons[0] = 1;
            im.EvaluateSlotMacrosExtended(ref raw, macros);
            Assert.Contains(leg, Pending(im));

            raw = RawHidState.Create(8, 32, 1);
            im.EvaluateSlotMacrosExtended(ref raw, macros);
            Assert.False(m.IsExecuting);
            Assert.DoesNotContain(leg, Pending(im));
        }

        [Fact]
        public void TheNextPressThatEndsAnUntilNextPressRun_SendsTheLegsUp()
        {
            var im = new InputManager();
            var leg = InertLeg();
            var macros = new[] { OnA(MacroTriggerMode.WhileHeld, MacroRepeatMode.UntilNextPress, leg) };

            var gp = new Gamepad { Buttons = Gamepad.A };
            im.EvaluateSlotMacros(ref gp, macros);
            gp = new Gamepad();
            im.EvaluateSlotMacros(ref gp, macros);
            // A release changes nothing for this repeat mode: the leg is held.
            Assert.True(macros[0].IsExecuting);
            Assert.Contains(leg, Pending(im));

            gp = new Gamepad { Buttons = Gamepad.A };
            im.EvaluateSlotMacros(ref gp, macros);
            Assert.False(macros[0].IsExecuting);
            Assert.DoesNotContain(leg, Pending(im));
        }

        [Fact]
        public void AHoldPairsCancelOfItsTwin_SendsTheTwinsUp()
        {
            var im = new InputManager();
            var twinLeg = InertLeg();
            var twin = OnA(MacroTriggerMode.WhileHeld, MacroRepeatMode.UntilRelease, twinLeg, pairId: 7);
            twin.TriggerButtons = Gamepad.B;
            var starter = OnA(MacroTriggerMode.WhileHeld, MacroRepeatMode.UntilRelease,
                new MacroAction { Type = MacroActionType.Delay, DurationMs = 60000 }, pairId: 7);
            // The twin first, so its leg is down when the pair's other leg starts.
            var macros = new[] { twin, starter };

            var gp = new Gamepad { Buttons = Gamepad.B };
            im.EvaluateSlotMacros(ref gp, macros);
            Assert.Contains(twinLeg, Pending(im));

            gp = new Gamepad { Buttons = (ushort)(Gamepad.A | Gamepad.B) };
            im.EvaluateSlotMacros(ref gp, macros);
            Assert.True(starter.IsExecuting);
            Assert.False(twin.IsExecuting);
            Assert.DoesNotContain(twinLeg, Pending(im));
        }

        // ── What takes a run away from outside sends the up as well ──

        /// <summary>One whole pass, as the polling loop runs it. The pad is
        /// the person's own, so a window with rights in front of the test run
        /// holds nothing.</summary>
        private static void Pass(InputManager im, bool held)
        {
            im.CombinedOutputStates[0].Buttons = held ? Gamepad.A : (ushort)0;
            im.SlotMacroCauses[0] = OutputCause.Own;
            typeof(InputManager).GetMethod("EvaluateMacros", BindingFlags.NonPublic | BindingFlags.Instance)
                .Invoke(im, null);
            InputManager.FlushPendingInput();
        }

        /// <summary>A press with a minute to go, and everything that can take
        /// its run away: none of it runs one of the run's own ends, so the key
        /// or button stayed down until the engine stopped.</summary>
        [Theory]
        [InlineData("macro off", false)]
        [InlineData("macro off", true)]
        [InlineData("macro off and on", false)]
        [InlineData("another mode", false)]
        [InlineData("macro removed", false)]
        [InlineData("controller removed", false)]
        [InlineData("another profile", false)]
        [InlineData("step removed", false)]
        [InlineData("step removed", true)]
        [InlineData("step moved", false)]
        [InlineData("step names another key", false)]
        [InlineData("step names another key", true)]
        [InlineData("step is a delay now", false)]
        [InlineData("step is a delay now", true)]
        public void WhatTakesTheRunAway_SendsTheUpOfWhatIsDown(string how, bool mouse)
        {
            var sent = new List<InputManager.InjectedEvent>();
            InputManager.FlushPendingInput();
            InputManager.SentForTest = batch => { lock (sent) sent.AddRange(batch); };
            try
            {
                (int Down, int Up) Sent()
                {
                    // KEYEVENTF_KEYUP is 2. X2 goes down as 0x80 and up as 0x100.
                    lock (sent)
                        return mouse
                            ? (sent.FindAll(e => !e.Keyboard && (e.Flags & 0x80) != 0).Count,
                               sent.FindAll(e => !e.Keyboard && (e.Flags & 0x100) != 0).Count)
                            : (sent.FindAll(e => e.Keyboard && e.Vk == InertKey && (e.Flags & 2) == 0).Count,
                               sent.FindAll(e => e.Keyboard && e.Vk == InertKey && (e.Flags & 2) != 0).Count);
                }

                var im = new InputManager();
                var leg = mouse
                    ? new MacroAction { Type = MacroActionType.MouseButtonPress, MouseButton = MacroMouseButton.X2, DurationMs = 60000 }
                    : InertLeg();
                var macro = OnA(MacroTriggerMode.OnPress, MacroRepeatMode.Once, leg);
                macro.Actions.Add(new MacroAction { Type = MacroActionType.Delay, DurationMs = 60000 });
                im.MacroSnapshots[0] = new[] { macro };
                Pass(im, held: false);
                Pass(im, held: true);
                // Control: the run goes on after the release, and so does the press.
                for (int i = 0; i < 3; i++) Pass(im, held: false);
                Assert.Equal((1, 0), Sent());

                switch (how)
                {
                    case "macro off": macro.IsEnabled = false; break;
                    case "macro off and on": macro.IsEnabled = false; macro.IsEnabled = true; break;
                    case "another mode": macro.TriggerMode = MacroTriggerMode.DoublePress; break;
                    case "macro removed": im.MacroSnapshots[0] = Array.Empty<MacroItem>(); break;
                    case "controller removed": im.MacroSnapshots[0] = null; break;
                    case "another profile": im.MacroSnapshots[0] = new[] { OnA(MacroTriggerMode.OnPress, MacroRepeatMode.Once, InertLeg()) }; break;
                    case "step removed": macro.Actions.RemoveAt(0); break;
                    case "step moved": macro.Actions.Move(0, 1); break;
                    case "step names another key":
                        if (mouse) leg.MouseButton = MacroMouseButton.Middle; else leg.KeyCode = 0xFB;
                        break;
                    case "step is a delay now": leg.Type = MacroActionType.Delay; break;
                }
                for (int i = 0; i < 3; i++) Pass(im, held: false);
                Assert.Equal((1, 1), Sent());
            }
            finally
            {
                InputManager.SentForTest = null;
                InputManager.FlushPendingInput();
            }
        }
    }
}
