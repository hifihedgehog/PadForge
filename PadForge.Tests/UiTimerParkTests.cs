using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.RegularExpressions;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;
using Kind = PadForge.Services.DeviceNoteKind;

namespace PadForge.Tests
{
    /// <summary>
    /// The UI timer while the window cannot render: it parks at a pass a
    /// second while no duty needs its full rate, and the duties' writers ask
    /// for a pass (UiWake). These pin the rule, the change tests that keep
    /// the engine's slot arrays and macro snapshots from being rewritten,
    /// and, side by side with a director walked every quarter second, that
    /// device notes walked only while they count down say the same.
    /// </summary>
    public class UiTimerParkTests
    {
        private static string Text(params string[] parts) => ExtrasPageTests.RepoText(parts).Replace("\r", "");

        [Fact]
        public void The_timer_parks_only_while_the_window_cannot_render_and_no_duty_is_live()
        {
            Assert.True(InputService.ShouldPark(windowCannotRender: true, dutyLive: false));
            Assert.False(InputService.ShouldPark(windowCannotRender: true, dutyLive: true));
            Assert.False(InputService.ShouldPark(windowCannotRender: false, dutyLive: false));
            Assert.False(InputService.ShouldPark(windowCannotRender: false, dutyLive: true));
        }

        [Fact]
        public void A_macro_snapshot_is_replaced_only_when_the_list_changed()
        {
            var a = new MacroItem();
            var b = new MacroItem();
            var list = new ObservableCollection<MacroItem> { a, b };
            var first = InputService.TakeMacroSnapshot(list);
            Assert.Equal(new[] { a, b }, first);
            Assert.True(InputService.SameMacros(first, list));
            // What the old path built each tick holds the same items.
            Assert.Equal(first, InputService.TakeMacroSnapshot(list));

            list.Move(0, 1);
            Assert.False(InputService.SameMacros(first, list));
            list.RemoveAt(0);
            Assert.False(InputService.SameMacros(first, list));
            list.Clear();
            Assert.Null(InputService.TakeMacroSnapshot(list));
            Assert.True(InputService.SameMacros(null, list));
            Assert.False(InputService.SameMacros(first, list));
            list.Add(a);
            Assert.False(InputService.SameMacros(null, list));
        }

        [Fact]
        public void A_slot_array_is_written_only_on_a_change()
        {
            var slots = new[] { 1, 2 };
            InputService.SetIfChanged(slots, 1, 2);
            Assert.Equal(new[] { 1, 2 }, slots);
            InputService.SetIfChanged(slots, 1, 3);
            Assert.Equal(new[] { 1, 3 }, slots);

            var a = new PadForge.Engine.CustomControllerLayout { Axes = 1, Buttons = 2, Povs = 3, Sticks = 4, Triggers = 5, TriggerClickButtonMask = 6 };
            Assert.True(InputService.SameLayout(a, a));
            foreach (var change in new Func<PadForge.Engine.CustomControllerLayout, PadForge.Engine.CustomControllerLayout>[]
            {
                l => { l.Axes++; return l; }, l => { l.Buttons++; return l; }, l => { l.Povs++; return l; },
                l => { l.Sticks++; return l; }, l => { l.Triggers++; return l; }, l => { l.TriggerClickButtonMask++; return l; },
            })
                Assert.False(InputService.SameLayout(a, change(a)));
            // Every field of the layout is one SameLayout compares.
            Assert.Equal(6, typeof(PadForge.Engine.CustomControllerLayout).GetFields().Count(f => !f.IsStatic));
        }

        /// <summary>One side of the comparison: a director, the flyout it
        /// shows on (a drop four seconds, a return two) and what it said.</summary>
        private sealed class Side
        {
            public readonly DeviceNoteDirector Director = new();
            public readonly List<(long At, string Line)> Said = new();
            private long _upUntil = DeviceNoteDirector.Never;
            public long LastWalk = long.MinValue / 2;
            public bool Quiet;

            public void Walk(long now, List<DeviceNoteReading> mapped)
            {
                LastWalk = now;
                bool shown = now < _upUntil;
                var note = Director.Tick(now, now, mapped, true, true, waiting: false, free: !shown, shown: shown);
                Quiet = note.Kind == Kind.None && Director.QuietAfter(mapped, now, true, true);
                if (note.Kind == Kind.None) return;
                if (!note.Grows) _upUntil = now + (note.Kind is Kind.Connected or Kind.IsBack ? 2000 : 4000);
                Said.Add((now, note.Kind + " " + note.Count + " " + note.Device + (note.InPlace ? " in place" : "") + " " + note.Times));
            }
        }

        /// <summary>Old: a walk on every quarter second of the clock. New:
        /// the timer parks while the director is quiet and walks on its tick
        /// once a second, a change asks for a pass, and the walk it owes runs
        /// on the next quarter second at the full rate (WhenToWalk). Both say
        /// the same lines at the same times.</summary>
        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        [InlineData(5)]
        public void Device_notes_walked_only_while_they_count_down_say_what_a_walk_every_quarter_second_says(int seed)
        {
            var random = new Random(seed);
            var devices = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToArray();
            var online = devices.Select(_ => true).ToArray();
            List<DeviceNoteReading> Readings() => devices.Select((d, i) => new DeviceNoteReading(d, online[i], 1, true)).ToList();

            // Changes at whole milliseconds over twenty minutes, some close
            // together (flaps, bursts), some far apart (rate, silence).
            var changes = new SortedDictionary<long, int>();
            long t = 1000;
            while (t < 1_200_000)
            {
                t += random.Next(4) == 0 ? random.Next(50, 800) : random.Next(1000, 90_000);
                changes[t] = random.Next(devices.Length);
            }

            var old = new Side();
            var fresh = new Side();
            long next = 0, heartbeatAt = 0;
            bool changeAsked = false;
            for (long now = 0; now <= 1_300_000; now++)
            {
                if (changes.TryGetValue(now, out int flip))
                {
                    online[flip] = !online[flip];
                    changeAsked = true;
                }
                if (now % DeviceNoteDirector.WalkMs == 0) old.Walk(now, Readings());

                // The new side: a parked timer while the director is quiet,
                // its tick once a second from the park, a pass at once for a
                // change, and the timer at its rate otherwise.
                bool parked = fresh.Quiet;
                InputService.NoteWalk step;
                if (changeAsked) { step = InputService.WhenToWalk(now, next, parked, fresh.Quiet, timerTick: false); changeAsked = false; }
                else if (parked && now >= heartbeatAt) { step = InputService.WhenToWalk(now, next, parked, fresh.Quiet, timerTick: true); heartbeatAt = now + InputService.ParkedIntervalMs; }
                else if (!parked) step = InputService.WhenToWalk(now, next, parked, fresh.Quiet, timerTick: true);
                else continue;
                if (step == InputService.NoteWalk.WaitAtFullRate)
                {
                    next = InputService.NextQuarter(now);
                    fresh.Quiet = false;
                }
                else if (step == InputService.NoteWalk.Walk)
                {
                    fresh.Walk(now, Readings());
                    next = InputService.NextQuarter(now);
                    if (fresh.Quiet) heartbeatAt = now + InputService.ParkedIntervalMs;
                }
            }

            Assert.NotEmpty(old.Said);
            Assert.Equal(old.Said.Select(s => s.Line), fresh.Said.Select(s => s.Line));
            Assert.Equal(old.Said.Select(s => s.At), fresh.Said.Select(s => s.At));
        }

        [Fact]
        public void A_layer_set_to_stay_holds_the_flyout()
        {
            var director = new LayerFlyoutDirector();
            Assert.False(director.Holding);
            director.Reset();
            Assert.False(director.Holding);
        }

        [Fact]
        public void The_writers_of_the_ticks_requests_ask_for_a_pass()
        {
            const string wake = "PadForge.Services.UiWake.Request();";
            string macros = Text("PadForge.App", "Common", "Input", "InputManager.Step4b.EvaluateMacros.cs");
            Assert.Equal(2, Regex.Matches(macros, @"ToggleTouchpadOverlayRequested = true;\n\s+" + Regex.Escape(wake)).Count);
            Assert.Matches(new Regex(@"PendingToggleWindow = true;\n\s+" + Regex.Escape(wake)), macros);
            Assert.Matches(new Regex(@"PendingToggleVCsDisabled = true;\n\s+" + Regex.Escape(wake)), macros);
            Assert.Matches(new Regex(@"PendingProfileSwitchIsManual = true;\n\s+" + Regex.Escape(wake)), macros);
            Assert.Contains(wake, Text("PadForge.App", "Common", "Input", "InputManager.KeyboardScreens.cs"));
            Assert.Equal(3, Regex.Matches(Text("PadForge.App", "Common", "Input", "InputManager.Crosshairs.cs"), Regex.Escape(wake)).Count);
            Assert.Equal(2, Regex.Matches(Text("PadForge.App", "Common", "Input", "InputManager.Recording.cs"), Regex.Escape(wake)).Count);
            Assert.Equal(5, Regex.Matches(Text("PadForge.App", "Common", "Input", "InputManager.Step3.MappingSetEval.cs"), @"rt\.Version\+\+;\n\s+" + Regex.Escape(wake)).Count);
            Assert.Contains("                };\n                " + wake, Text("PadForge.App", "Common", "Input", "InputManager.MenuRuntime.cs"));
            Assert.Contains("if (e.IsOpen) " + wake, Text("PadForge.App", "Common", "Input", "InputManager.OnScreenKeyboard.cs"));
            Assert.Contains("if (changed) OnlineChanged?.Invoke();", Text("PadForge.Engine", "Data", "UserDevice.cs"));
            Assert.Contains("_requests.Enqueue(request);\n            UiWake.Request();", Text("PadForge.App", "Services", "KeyboardScreenService.cs"));
            Assert.Contains("UiWake.Request();", Text("PadForge.App", "Services", "DreamcastScreenService.cs"));
        }

        private static void Set(object target, string field, object value)
            => target.GetType().GetField(field, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(target, value);

        /// <summary>Each duty that keeps the full rate does, alone. With
        /// none, the timer may park.</summary>
        [Fact]
        public void Each_live_duty_alone_keeps_the_full_rate()
        {
            var service = new InputService(new MainViewModel());
            Set(service, "_deviceNotesQuiet", true);
            if (ProblemRecorder.Instance.IsCapturing) return;
            Assert.False(service.UiDutyLive());
            foreach (var (field, on, off) in new (string, object, object)[]
            {
                ("_magCalGuid", Guid.NewGuid(), Guid.Empty),
                ("_deviceNotesQuiet", false, true),
                ("_magnifierHeld", true, false),
                ("_mcuPadOnline", true, false),
                ("_idleTeardownPending", true, false),
                ("_oskOwnerSlot", 0, -1),
            })
            {
                Set(service, field, on);
                Assert.True(service.UiDutyLive(), field);
                Set(service, field, off);
                Assert.False(service.UiDutyLive(), field);
            }

            // A gyro pad online keeps the full rate only with a reader of the
            // low-pass in the configuration.
            long wakes = (long)typeof(InputService).GetField("_uiWakes", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(service);
            Set(service, "_gravityScanWakes", wakes);
            Set(service, "_gravityDevicesOnline", true);
            Set(service, "_gravityReadConfigured", false);
            Assert.False(service.UiDutyLive());
            Set(service, "_gravityReadConfigured", true);
            Assert.True(service.UiDutyLive());
            Set(service, "_gravityDevicesOnline", false);
            Assert.False(service.UiDutyLive());
        }

        [Fact]
        public void A_service_with_the_timer_running_posts_nothing_for_a_request()
        {
            var service = new InputService(new MainViewModel());
            Assert.False(service.UiTimerParked);
            service.RequestUiPass();
            Assert.False(service.UiTimerParked);
        }
    }
}
