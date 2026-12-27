using System;
using System.Linq;
using System.Threading;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Discussion #238 follow-up: Toggle and Turbo as first-class Fire
    /// modes. Toggle is a trigger-level latch (press latches the actions
    /// on, press again releases; disable clears the latch). Turbo repeats
    /// the sequence at RepeatDelayMs while held and stops on release,
    /// regardless of the authored RepeatMode.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class ToggleTurboTriggerTests : IDisposable
    {
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;

        // With no sets at all a macro's layer counts as on.
        public ToggleTurboTriggerTests() => SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];

        public void Dispose() => SettingsManager.SlotMappingSets = _sets;

        private static MacroItem Macro(MacroTriggerMode mode, short value, int repeatDelayMs = 0)
        {
            var m = new MacroItem
            {
                Name = "TT",
                IsEnabled = true,
                PadIndex = 0,
                TriggerButtons = Gamepad.A,
                TriggerMode = mode,
                RepeatMode = MacroRepeatMode.Once,
                ConsumeTriggerButtons = false,
                RepeatDelayMs = repeatDelayMs,
            };
            m.Actions.Add(new MacroAction
            {
                Type = MacroActionType.AxisSet,
                AxisTarget = MacroAxisTarget.LeftTrigger,
                AxisValue = value,
            });
            return m;
        }

        private static ushort Tick(InputManager im, MacroItem[] macros, bool held)
        {
            var gp = new Gamepad { Buttons = held ? Gamepad.A : (ushort)0 };
            im.EvaluateSlotMacros(ref gp, macros);
            return gp.LeftTrigger;
        }

        [Fact]
        public void Toggle_LatchesAcrossRelease_UnlatchesOnSecondPress()
        {
            var im = new InputManager();
            var macros = new[] { Macro(MacroTriggerMode.Toggle, 30000) };

            // First press latches on; the action asserts.
            Assert.Equal(60001, Tick(im, macros, held: true));
            // Physical release: the latch keeps the actions running.
            Assert.Equal(60001, Tick(im, macros, held: false));
            for (int i = 0; i < 5; i++)
                Assert.Equal(60001, Tick(im, macros, held: false));

            // Second press unlatches; the run stops (same tick or next).
            Tick(im, macros, held: true);
            Assert.Equal(0, Tick(im, macros, held: true));
            // And stays stopped after the second press releases.
            Assert.Equal(0, Tick(im, macros, held: false));
        }

        [Fact]
        public void Toggle_HoldingTheFirstPress_DoesNotUnlatch()
        {
            var im = new InputManager();
            var macros = new[] { Macro(MacroTriggerMode.Toggle, 30000) };

            // A long first hold is ONE rising edge: latch stays on the
            // whole time (no repeat-fire of the flip).
            for (int i = 0; i < 8; i++)
                Assert.Equal(60001, Tick(im, macros, held: true));
            Assert.Equal(60001, Tick(im, macros, held: false));
        }

        [Fact]
        public void Toggle_DisableClearsTheLatch()
        {
            var im = new InputManager();
            var macros = new[] { Macro(MacroTriggerMode.Toggle, 30000) };

            Assert.Equal(60001, Tick(im, macros, held: true));
            Assert.Equal(60001, Tick(im, macros, held: false));

            // Disable while latched: the evaluator's reset lane clears it.
            macros[0].IsEnabled = false;
            Tick(im, macros, held: false);
            macros[0].IsEnabled = true;

            // Re-enabled: unlatched, no output until a fresh press,
            // and that press is a fresh latch-ON (not a surprise off).
            Assert.Equal(0, Tick(im, macros, held: false));
            Assert.Equal(60001, Tick(im, macros, held: true));
        }

        [Fact]
        public void Turbo_RepeatsAtInterval_WithRepeatModeOnce()
        {
            var im = new InputManager();
            var macros = new[] { Macro(MacroTriggerMode.Turbo, 30000, repeatDelayMs: 60) };

            // First pass fires on press.
            Assert.Equal(60001, Tick(im, macros, held: true));
            // Inside the interval: the run idles between passes.
            Assert.Equal(0, Tick(im, macros, held: true));
            // Past the interval: the next pass fires, even though the
            // authored RepeatMode is Once (Turbo forces until-release).
            Thread.Sleep(80);
            Assert.Equal(60001, Tick(im, macros, held: true));
        }

        /// <summary>The Repeat section (Mode / Count / Interval) hides for
        /// Turbo and Toggle: the engine overrides RepeatMode and
        /// RepeatCount there, and dead controls that silently do nothing
        /// are the Phase-1h defect class. The one live knob, the interval,
        /// moves to the inline row beside the Fire picker.</summary>
        [Theory]
        [InlineData(MacroTriggerMode.Turbo, false, true)]
        [InlineData(MacroTriggerMode.Toggle, false, true)]
        [InlineData(MacroTriggerMode.WhileHeld, true, false)]
        [InlineData(MacroTriggerMode.OnPress, true, false)]
        [InlineData(MacroTriggerMode.Always, true, false)]
        [InlineData(MacroTriggerMode.SinglePress, true, false)]
        public void RepeatSection_HidesExactlyWhereItIsDead(
            MacroTriggerMode mode, bool repeatSection, bool inlineInterval)
        {
            var m = Macro(mode, 1000);
            Assert.Equal(repeatSection, m.ShowsRepeatSection);
            Assert.Equal(inlineInterval, m.ShowsInlineIntervalRow);
        }

        [Fact]
        public void Turbo_StopsOnRelease()
        {
            var im = new InputManager();
            var macros = new[] { Macro(MacroTriggerMode.Turbo, 30000, repeatDelayMs: 40) };

            Assert.Equal(60001, Tick(im, macros, held: true));
            // Release: no further passes, including past the interval.
            Tick(im, macros, held: false);
            Thread.Sleep(60);
            Assert.Equal(0, Tick(im, macros, held: false));
            // Re-press starts a fresh run.
            Assert.Equal(60001, Tick(im, macros, held: true));
        }

        private static MacroAction Stick(short value)
            => new() { Type = MacroActionType.AxisSet, AxisTarget = MacroAxisTarget.LeftStickX, AxisValue = value };

        private static MacroAction Break() => new() { Type = MacroActionType.ComboBreak };

        /// <summary>A step that lasts as long as its run, and has button B on
        /// in every pass it runs in.</summary>
        private static MacroAction Lasting() => new()
        {
            Type = MacroActionType.RepeatVcButtonWhileHeld, ButtonFlags = Gamepad.B, CustomButtons = "00000002,00000000,00000000,00000000",
        };

        private static (MacroItem Macro, Func<string, int[]> Run) Parts(bool extended, params MacroAction[] steps)
            => Parts(extended, MacroTriggerMode.Toggle, MacroRepeatMode.Once, steps);

        /// <summary>A macro with these steps, and what the left stick reads
        /// after each pass, one more while button B is on: a '#' is a pass with
        /// the trigger held, a '.' one with it up. An Always macro has its layer
        /// for a trigger. A fixed count is two.</summary>
        private static (MacroItem Macro, Func<string, int[]> Run) Parts(bool extended, MacroTriggerMode mode, MacroRepeatMode repeat,
            params MacroAction[] steps)
        {
            var im = new InputManager();
            var m = Macro(mode, 0);
            m.RepeatMode = repeat;
            m.RepeatCount = 2;
            if (extended)
            {
                m.TriggerButtons = 0;
                m.TriggerCustomButtons = "00000001,00000000,00000000,00000000";
            }
            m.Actions.Clear();
            foreach (var step in steps) m.Actions.Add(step);
            var macros = new[] { m };
            return (m, passes => passes.Select(pass =>
            {
                if (mode == MacroTriggerMode.Always) m.LayerMask = pass == '#' ? "" : "a layer that is never on";
                // The pulse of a lasting step starts over in every pass, so no
                // time that passes turns it off.
                foreach (var step in steps) (step.RepeatVcPulseOn, step.RepeatVcLastToggleUtc) = (false, DateTime.MinValue);
                var raw = RawHidState.Create(8, 32, 1);
                raw.SetButton(0, pass == '#');
                var gp = new Gamepad { Buttons = pass == '#' ? Gamepad.A : (ushort)0 };
                if (extended) im.EvaluateSlotMacrosExtended(ref raw, macros);
                else im.EvaluateSlotMacros(ref gp, macros);
                bool pressed = extended ? raw.IsButtonPressed(1) : (gp.Buttons & Gamepad.B) != 0;
                return (extended ? raw.Axes[0] : gp.ThumbLX) + (pressed ? 1 : 0);
            }).ToArray());
        }

        private static readonly bool[] BothSurfaces = [false, true];

        /// <summary>A Combo Break waits for the next press in Toggle mode too.
        /// That press goes on behind the break and leaves the toggle on. The
        /// steps behind the last break repeat until the next press turns the
        /// toggle off, and the press after that starts at the top.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AToggle_WaitsAtEveryComboBreak(bool extended)
        {
            var (macro, run) = Parts(extended, Stick(1000), Break(), Stick(2000), Break(), Stick(3000));

            Assert.Equal([1000, 0, 0, 0, 0, 0], run("##...."));
            Assert.False(macro.IsExecuting);
            Assert.True(macro.ToggleTriggerLatched);

            Assert.Equal([2000, 0, 0, 0], run("#..."));
            Assert.Equal([3000, 3000, 3000, 3000], run("##.."));

            Assert.Equal([0, 0, 0], run("##."));
            Assert.False(macro.ToggleTriggerLatched);

            // Presses of one pass each: a break that runs with the trigger up
            // waits for no release.
            Assert.Equal([1000, 0, 2000, 0, 3000, 3000], run("#.#.#."));
            Assert.Equal([0, 0], run("#."));
        }

        /// <summary>A break as the last step has nothing behind it to go on
        /// with, so the next press turns the toggle off.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AToggle_WithNothingBehindItsBreak_GoesOffAtTheNextPress(bool extended)
        {
            var (macro, run) = Parts(extended, Stick(1000), Break());

            Assert.Equal([1000, 0, 0, 0], run("##.."));
            Assert.True(macro.ToggleTriggerLatched);
            Assert.Equal([0, 0], run("#."));
            Assert.False(macro.ToggleTriggerLatched);
            Assert.Equal([1000, 0, 0], run("#.."));
        }

        /// <summary>A step that lasts as long as the run does, alone behind the
        /// break, keeps the run going until the toggle is turned off. The
        /// passes run on a thread of their own, since a run that never gets to
        /// the end of its pass would hold the test.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AToggle_HoldsALastingStepBehindItsBreak(bool extended)
        {
            var (macro, run) = Parts(extended, Stick(1000), Break(),
                new MacroAction { Type = MacroActionType.RepeatVcButtonWhileHeld });

            run("#..");
            Assert.False(macro.IsExecuting);

            var passes = new Thread(() => run("#...")) { IsBackground = true };
            passes.Start();
            Assert.True(passes.Join(30000));
            Assert.True(macro.IsExecuting);
            run("#");
            Assert.False(macro.IsExecuting);
        }

        /// <summary>What stands below a Combo Break waits for the next press,
        /// a step that lasts as long as its run among it. Alone below the last
        /// break it runs until the trigger is let go, until the next press, or
        /// until the toggle goes off, as it does in a macro without a
        /// break.</summary>
        [Theory]
        [InlineData(MacroTriggerMode.OnPress, MacroRepeatMode.Once, false)]
        [InlineData(MacroTriggerMode.OnPress, MacroRepeatMode.FixedCount, false)]
        [InlineData(MacroTriggerMode.OnPress, MacroRepeatMode.UntilRelease, false)]
        [InlineData(MacroTriggerMode.WhileHeld, MacroRepeatMode.Once, false)]
        [InlineData(MacroTriggerMode.WhileHeld, MacroRepeatMode.UntilRelease, false)]
        [InlineData(MacroTriggerMode.Turbo, MacroRepeatMode.Once, false)]
        [InlineData(MacroTriggerMode.Always, MacroRepeatMode.Once, false)]
        [InlineData(MacroTriggerMode.OnPress, MacroRepeatMode.UntilNextPress, true)]
        [InlineData(MacroTriggerMode.Toggle, MacroRepeatMode.Once, true)]
        public void ALastingStepBelowABreak_WaitsForTheNextPress(MacroTriggerMode mode, MacroRepeatMode repeat, bool untilAnotherPress)
            => Assert.All(BothSurfaces, extended =>
            {
                var (_, run) = Parts(extended, mode, repeat, Stick(1000), Break(), Lasting());

                Assert.Equal([1000, 0, 0], run("##."));
                Assert.Equal([1, 1, untilAnotherPress ? 1 : 0], run("##."));
                if (untilAnotherPress) Assert.Equal([0, 0], run("#."));
                Assert.Equal([1000, 0, 0], run("##."));
            });

        /// <summary>An On Release macro starts with the trigger up. A lasting
        /// step alone below its break runs one pass, as it does in a macro
        /// without a break.</summary>
        [Fact]
        public void ALastingStepBelowABreak_WaitsForTheNextRelease() => Assert.All(BothSurfaces, extended =>
        {
            var (_, run) = Parts(extended, MacroTriggerMode.OnRelease, MacroRepeatMode.Once, Stick(1000), Break(), Lasting());

            Assert.Equal([0, 1000, 0], run("#.."));
            Assert.Equal([0, 1, 0], run("#.."));
            Assert.Equal([0, 1000, 0], run("#.."));
        });

        /// <summary>A lasting step above a Combo Break lasts until the break is
        /// reached, and stays off in the part below.</summary>
        [Fact]
        public void ALastingStepAboveABreak_StaysInItsPart() => Assert.All(BothSurfaces, extended =>
        {
            var (_, run) = Parts(extended, MacroTriggerMode.OnPress, MacroRepeatMode.Once, Lasting(), Stick(1000), Break(), Stick(2000));

            Assert.Equal([1001, 1, 0], run("##."));
            Assert.Equal([2000, 0, 0], run("#.."));
            Assert.Equal([1001, 1, 0], run("##."));
        });

        /// <summary>The part below the last Combo Break belongs to the press
        /// that started it. A macro that repeats runs that part again and
        /// again, until its repeat ends it, and what stands above the break
        /// comes with the press after that.</summary>
        [Theory]
        [InlineData(MacroTriggerMode.OnPress, MacroRepeatMode.UntilRelease, new[] { 2000, 2000, 2000, 0 })]
        [InlineData(MacroTriggerMode.WhileHeld, MacroRepeatMode.UntilRelease, new[] { 2000, 2000, 2000, 0 })]
        [InlineData(MacroTriggerMode.Turbo, MacroRepeatMode.Once, new[] { 2000, 2000, 2000, 0 })]
        [InlineData(MacroTriggerMode.OnPress, MacroRepeatMode.FixedCount, new[] { 2000, 2000, 0, 0 })]
        // Without a repeat a While Held or an Always macro starts again, one
        // pass after its end.
        [InlineData(MacroTriggerMode.WhileHeld, MacroRepeatMode.Once, new[] { 2000, 0, 2000, 0 })]
        [InlineData(MacroTriggerMode.WhileHeld, MacroRepeatMode.FixedCount, new[] { 2000, 2000, 0, 2000, 2000, 0, 0 })]
        [InlineData(MacroTriggerMode.Always, MacroRepeatMode.Once, new[] { 2000, 0, 2000, 0 })]
        public void ARepeat_StaysBelowTheBreakItsPressWentOnFrom(MacroTriggerMode mode, MacroRepeatMode repeat, int[] second)
            => Assert.All(BothSurfaces, extended =>
            {
                var (_, run) = Parts(extended, mode, repeat, Stick(1000), Break(), Stick(2000));

                for (int round = 0; round < 2; round++)
                {
                    Assert.Equal([1000, 0, 0], run("##."));
                    Assert.Equal(second, run(new string('#', second.Length - 1) + "."));
                }
            });

        /// <summary>Until Next Press repeats the part below the break until the
        /// next press, which ends the run and does nothing else, as its row in
        /// the guide says. The press after that starts at the top.</summary>
        [Fact]
        public void UntilNextPress_RepeatsThePartBelowTheBreak() => Assert.All(BothSurfaces, extended =>
        {
            var (_, run) = Parts(extended, MacroTriggerMode.OnPress, MacroRepeatMode.UntilNextPress, Stick(1000), Break(), Stick(2000));

            for (int round = 0; round < 2; round++)
            {
                Assert.Equal([1000, 0, 0], run("##."));
                Assert.Equal([2000, 2000, 2000, 2000, 2000], run("#...."));
                Assert.Equal([0, 0, 0], run("#.."));
            }
        });

        /// <summary>A Combo Break as the last step has nothing below it, so a
        /// macro that repeats until the release runs its one part at every
        /// press, the steps that last among it. An import closes a macro that
        /// is to run once a press that way.</summary>
        [Fact]
        public void AMacroWithNothingBelowItsBreak_RunsItsPartAtEveryPress() => Assert.All(BothSurfaces, extended =>
        {
            var (_, run) = Parts(extended, MacroTriggerMode.OnPress, MacroRepeatMode.UntilRelease, Lasting(), Stick(1000), Break());

            for (int round = 0; round < 3; round++) Assert.Equal([1001, 1, 0], run("##."));
        });

        /// <summary>The break waits for a release only when the trigger is
        /// still held at it. One that is up by then can be pressed again in the
        /// very next pass, and that press goes on below the break.</summary>
        [Theory]
        [InlineData(MacroTriggerMode.OnPress)]
        [InlineData(MacroTriggerMode.WhileHeld)]
        public void APressRightAfterABreak_GoesOnBelowIt(MacroTriggerMode mode) => Assert.All(BothSurfaces, extended =>
        {
            var (_, run) = Parts(extended, mode, MacroRepeatMode.Once, Stick(1000), Stick(1001), Stick(1002), Break(), Stick(2000));

            Assert.Equal([1000, 1001, 1002, 0, 2000, 0], run("#...#."));
            Assert.Equal([1000, 1001, 1002, 0, 0, 0, 2000, 0], run("#####.#."));
        });
    }
}
