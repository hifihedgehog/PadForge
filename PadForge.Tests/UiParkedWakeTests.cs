using System;
using System.Reflection;
using System.Threading;
using System.Windows.Threading;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The parked UI timer's duties driven through their real handlers: an
    /// engine and a service on a test dispatcher, the timer parked and never
    /// started, so whatever runs runs on the pass a wake posts and not on a
    /// one-second tick. The pass is the real UiTimer_Tick.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class UiParkedWakeTests
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        private static void Set(object target, string field, object value)
            => target.GetType().GetField(field, Private)!.SetValue(target, value);

        private static T Get<T>(object target, string field)
            => (T)target.GetType().GetField(field, Private)!.GetValue(target);

        private sealed class Bench : IDisposable
        {
            public readonly MainViewModel Main = new();
            public readonly InputService Service;
            public readonly InputManager Engine = new();
            public readonly DispatcherTimer Timer;
            private readonly DeviceCollection _devices = SettingsManager.UserDevices;
            private readonly SettingsCollection _settings = SettingsManager.UserSettings;
            private readonly bool _created0 = SettingsManager.SlotCreated[0], _enabled0 = SettingsManager.SlotEnabled[0];

            // The engine reads as running, so its dispose stops it, and the
            // stop hands the Sony pads' audio routes back and leaves every
            // later frame routing nothing until an engine starts. Nothing
            // starts one here, so the flag goes back to what it was.
            private static readonly FieldInfo RoutesReleased =
                typeof(UserEffectsDispatcher).GetField("s_audioRoutesReleased", BindingFlags.Static | BindingFlags.NonPublic)!;
            private readonly bool _routesReleased = (bool)RoutesReleased.GetValue(null)!;

            public Bench()
            {
                SettingsManager.UserDevices = new DeviceCollection();
                SettingsManager.UserSettings = new SettingsCollection();
                Main.Dashboard.EnableMenuOverlay = false;
                Main.Dashboard.EnableShiftLayerFlyout = false;
                Main.Dashboard.EnableDeviceDisconnectedOverlay = false;
                Main.Dashboard.EnableDeviceConnectedOverlay = false;
                Service = new InputService(Main);
                typeof(InputManager).GetField("_running", Private)!.SetValue(Engine, true);
                Set(Service, "_inputManager", Engine);
                Timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(InputService.ParkedIntervalMs) };
                Set(Service, "_uiTimer", Timer);
                Set(Service, "_uiTimerParked", true);
                Set(Service, "_deviceOverlaysQuiet", true);
                Service.WindowCannotRender = () => true;
                Action wake = Service.RequestUiPass;
                Set(Service, "_uiWakeTarget", wake);
                UiWake.Attach(wake);
                UserDevice.OnlineNotice += wake;
            }

            /// <summary>Runs what is queued on this dispatcher. The timer
            /// never started, so no one-second tick is among it.</summary>
            public void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

            public void Shortcut(string mode, string id = null)
            {
                var method = typeof(InputManager).GetMethod("RunProfileShortcut", Private)!;
                var type = method.GetParameters()[0].ParameterType;
                method.Invoke(Engine, new[] { Enum.Parse(type, mode), (object)id });
            }

            public void Dispose()
            {
                UiWake.Detach(Get<Action>(Service, "_uiWakeTarget"));
                UserDevice.OnlineNotice -= Get<Action>(Service, "_uiWakeTarget");
                Set(Service, "_inputManager", null);
                SettingsManager.UserDevices = _devices;
                SettingsManager.UserSettings = _settings;
                SettingsManager.SlotCreated[0] = _created0;
                SettingsManager.SlotEnabled[0] = _enabled0;
                Engine.Dispose();
                RoutesReleased.SetValue(null, _routesReleased);
            }
        }

        private static void RunSta(Action<Bench> body)
        {
            Exception failure = null;
            var t = new Thread(() =>
            {
                try
                {
                    using var bench = new Bench();
                    body(bench);
                }
                catch (Exception ex) { failure = ex; }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            Assert.True(t.Join(30000), "STA test body timed out");
            if (failure != null) throw failure;
        }

        [Fact]
        public void A_window_toggle_macro_toggles_on_its_wake() => RunSta(b =>
        {
            int toggled = 0;
            b.Service.ToggleMainWindow = () => toggled++;
            b.Shortcut("ToggleWindow");
            Assert.Equal(0, toggled);
            b.Pump();
            Assert.Equal(1, toggled);
            Assert.False(b.Engine.PendingToggleWindow);
            Assert.False(b.Timer.IsEnabled);
        });

        [Fact]
        public void A_profile_switch_macro_is_taken_on_its_wake() => RunSta(b =>
        {
            b.Shortcut("Specific", "no-such-profile");
            Assert.Equal("no-such-profile", b.Engine.PendingProfileSwitchId);
            b.Pump();
            Assert.Equal("\0", b.Engine.PendingProfileSwitchId);
            Assert.False(b.Timer.IsEnabled);
        });

        [Fact]
        public void A_pad_that_drops_and_returns_moves_the_idle_state_and_the_notes_on_its_wake() => RunSta(b =>
        {
            SettingsManager.SlotCreated[0] = true;
            SettingsManager.SlotEnabled[0] = true;
            var pad = new UserDevice { InstanceGuid = Guid.NewGuid(), ProductName = "Pad", InstanceName = "Pad", IsOnline = true };
            lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(pad);
            lock (SettingsManager.UserSettings.SyncRoot)
                SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = pad.InstanceGuid, MapTo = 0 });
            b.Service.RequestUiPass();
            b.Pump();
            Assert.False(b.Engine.IsIdle);

            // The engine's read takes it offline: the setter's wake.
            pad.IsOnline = false;
            b.Pump();
            Assert.True(b.Engine.IsIdle);

            // With the notes on, the return's pass owes the notes a walk:
            // it walks at once on a quarter second of the clock, else the
            // timer takes its full rate for the walk at the next one.
            b.Main.Dashboard.EnableDeviceDisconnectedOverlay = true;
            b.Main.Dashboard.EnableDeviceConnectedOverlay = true;
            Assert.True(b.Service.UiTimerParked);
            pad.IsOnline = true;
            b.Pump();
            Assert.False(b.Engine.IsIdle);
            var notes = Get<DeviceOverlayDirector>(b.Service, "_deviceOverlays");
            Assert.True(!b.Service.UiTimerParked || notes.Knows(pad.InstanceGuid));
        });

        [Fact]
        public void The_radial_menu_takes_the_full_rate_on_its_wake() => RunSta(b =>
        {
            // Stamped ahead: a menu counts as open for a quarter second, and a
            // busy PC can take longer to reach the pass.
            Set(b.Engine, "_activeMenuOverlay", new InputManager.MenuOverlayState { StampMs = PadForge.Engine.Menus.MenuClock.NowMs + 60_000 });
            Assert.True(b.Service.UiTimerParked);
            UiWake.Request();
            b.Pump();
            Assert.False(b.Service.UiTimerParked);
            Assert.Equal(TimeSpan.FromMilliseconds(33), b.Timer.Interval);
        });

        [Fact]
        public void A_request_while_parked_runs_one_pass_and_the_timer_stays_parked() => RunSta(b =>
        {
            int toggled = 0;
            b.Service.ToggleMainWindow = () => toggled++;
            b.Shortcut("ToggleWindow");
            b.Shortcut("ToggleWindow");
            b.Pump();
            Assert.Equal(1, toggled);
            Assert.True(b.Service.UiTimerParked);
            Assert.Equal(TimeSpan.FromMilliseconds(InputService.ParkedIntervalMs), b.Timer.Interval);
        });

        /// <summary>A measurement for the polling rate's pick holds the
        /// engine awake from the pass its start wakes, and lets it idle on
        /// the pass its end wakes, with no tick in between: nothing is on a
        /// slot, so the engine idles whenever no measurement runs.</summary>
        [Fact]
        public void A_pick_measurement_holds_the_engine_awake_and_lets_it_go_on_its_wakes() => RunSta(b =>
        {
            // A rated speed of the test's own: this PC's registry value
            // may be missing, and then no measurement runs (MeasurePass).
            b.Engine.RatedCyclesPerSecond = () => 1e9;
            b.Engine.IsIdle = true;
            var measure = b.Engine.MeasurePass();
            b.Pump();
            Assert.False(b.Engine.IsIdle);
            for (int i = 0; i < InputManager.RatePickWarmupPasses + InputManager.RatePickPasses; i++)
                b.Engine.RatePickPass(passGap: 1);
            Assert.True(measure.IsCompleted);
            b.Pump();
            Assert.True(b.Engine.IsIdle);

            // Given up, as a stop gives it up.
            b.Engine.MeasurePass();
            b.Pump();
            Assert.False(b.Engine.IsIdle);
            b.Engine.CancelRatePick();
            b.Pump();
            Assert.True(b.Engine.IsIdle);
        });

        /// <summary>Nothing that holds _gravityStateLock waits for a settings
        /// lock: the poll thread runs the filter walk while the timer is
        /// parked, so a window-thread holder of UserSettings.SyncRoot that
        /// reads a lean, shake or compass source would wait for the walk
        /// while the walk waited for it. Every block under the lock and every
        /// step the walk calls is read for SyncRoot.</summary>
        [Fact]
        public void Nothing_under_the_gravity_lock_takes_a_settings_lock()
        {
            string src = System.IO.File.ReadAllText(System.IO.Path.Combine(RepoRoot(), "PadForge.App", "Services", "InputService.cs"));
            var bodies = new System.Collections.Generic.List<(string where, string text)>();
            const string gate = "lock (_gravityStateLock)";
            for (int at = src.IndexOf(gate, StringComparison.Ordinal); at >= 0; at = src.IndexOf(gate, at + gate.Length, StringComparison.Ordinal))
                bodies.Add(("lock at " + at, Block(src, at + gate.Length)));
            foreach (var step in new[] { "void StepSensorDevice(", "void UpdateShakeState(", "void UpdateCompassEstimate(", "bool TakeUiStep(" })
            {
                int at = src.IndexOf(step, StringComparison.Ordinal);
                Assert.True(at >= 0, step);
                bodies.Add((step, Block(src, src.IndexOf(')', at) + 1)));
            }
            Assert.True(bodies.Count >= 14, "lock blocks and steps read: " + bodies.Count);
            foreach (var (where, text) in bodies)
                Assert.False(text.Contains("SyncRoot", StringComparison.Ordinal), where + " takes a SyncRoot under the gravity lock");
        }

        /// <summary>The statement or braced block that starts after
        /// <paramref name="from"/>.</summary>
        private static string Block(string src, int from)
        {
            int i = from;
            while (char.IsWhiteSpace(src[i])) i++;
            if (src[i] != '{') return src.Substring(i, src.IndexOf(';', i) - i + 1);
            int depth = 0;
            for (int j = i; j < src.Length; j++)
            {
                if (src[j] == '{') depth++;
                else if (src[j] == '}' && --depth == 0) return src.Substring(i, j - i + 1);
            }
            throw new InvalidOperationException("unclosed block at " + from);
        }

        private static string RepoRoot()
        {
            var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "PadForge.sln"))) dir = dir.Parent;
            Assert.NotNull(dir);
            return dir!.FullName;
        }

        /// <summary>A gyro pad online with no reader of the low-pass in the
        /// configuration: the timer parks and a parked pass steps nothing,
        /// the poll thread steps the low-pass on the timer's cadence instead,
        /// once for each tick owed, and the first step at the full rate goes
        /// on from where it stands, as when every tick stepped it.</summary>
        [Fact]
        public void A_gyro_pad_with_no_reader_parks_and_the_poll_thread_steps_the_low_pass() => RunSta(b =>
        {
            long now = 100_000;
            Set(b.Service, "SensorClock", (Func<long>)(() => now));
            var state = new PadForge.Engine.CustomInputState();
            state.Accel[0] = 1f; state.Accel[1] = 2f; state.Accel[2] = -9f;
            var pad = new UserDevice { InstanceGuid = Guid.NewGuid(), ProductName = "Gyro", InstanceName = "Gyro", HasAccel = true, IsOnline = true, InputState = state };
            lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(pad);
            var gravity = Get<System.Collections.Generic.Dictionary<Guid, (float gx, float gy, float gz)>>(b.Service, "_gravityState");
            // Where the filter stood at the UI's last step before the park.
            Set(b.Service, "_uiTickMs", 47.0);
            Set(b.Service, "_lastGravityTickMs", now);
            Set(b.Service, "_lastUiStepMs", now);
            gravity[pad.InstanceGuid] = (0f, 0f, -9.8f);

            // Parked: the pass steps nothing and parks again.
            b.Service.RequestUiPass();
            b.Pump();
            Assert.Equal((0f, 0f, -9.8f), gravity[pad.InstanceGuid]);
            Assert.True(b.Service.UiTimerParked);

            // The poll thread steps it, two ticks owed.
            var pollStep = typeof(InputService).GetMethod("StepSensorFiltersWhileParked", Private)!;
            now += 94;
            pollStep.Invoke(b.Service, null);
            var expect = Ema(Ema((0f, 0f, -9.8f), (1f, 2f, -9f)), (1f, 2f, -9f));
            Assert.Equal(expect, gravity[pad.InstanceGuid]);
            // Nothing owed less than a tick later.
            now += 20;
            pollStep.Invoke(b.Service, null);
            Assert.Equal(expect, gravity[pad.InstanceGuid]);

            // At the full rate the timer's step goes on from it, a tick after
            // the poll thread's last.
            Set(b.Service, "_uiTimerParked", false);
            now += 27;
            typeof(InputService).GetMethod("UpdateGravityEstimates", Private)!.Invoke(b.Service, null);
            Assert.Equal(Ema(expect, (1f, 2f, -9f)), gravity[pad.InstanceGuid]);
        });

        /// <summary>A gyro pad online with Player Space in force: the timer
        /// parks all the same, since the poll thread steps the low-pass while
        /// it is parked, and the steps are the ones the timer's ticks make.</summary>
        [Fact]
        public void A_gyro_profile_in_force_lets_the_timer_park_and_the_poll_thread_steps_it() => RunSta(b =>
        {
            long now = 200_000;
            Set(b.Service, "SensorClock", (Func<long>)(() => now));
            var state = new PadForge.Engine.CustomInputState();
            state.Accel[0] = 1f; state.Accel[1] = 2f; state.Accel[2] = -9f;
            var pad = new UserDevice { InstanceGuid = Guid.NewGuid(), ProductName = "Gyro", InstanceName = "Gyro", HasAccel = true, IsOnline = true, InputState = state };
            lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(pad);
            var row = new UserSetting { InstanceGuid = pad.InstanceGuid, MapTo = 0 };
            row.SetPadSetting(new PadSetting { GyroSpace = "Player" });
            lock (SettingsManager.UserSettings.SyncRoot) SettingsManager.UserSettings.Items.Add(row);
            var gravity = Get<System.Collections.Generic.Dictionary<Guid, (float gx, float gy, float gz)>>(b.Service, "_gravityState");
            Set(b.Service, "_uiTickMs", 47.0);
            Set(b.Service, "_lastGravityTickMs", now);
            Set(b.Service, "_lastUiStepMs", now);
            gravity[pad.InstanceGuid] = (0f, 0f, -9.8f);

            b.Service.RequestUiPass();
            b.Pump();
            Assert.True(b.Service.UiTimerParked);
            Assert.Equal(TimeSpan.FromMilliseconds(InputService.ParkedIntervalMs), b.Timer.Interval);
            Assert.Equal((0f, 0f, -9.8f), gravity[pad.InstanceGuid]);

            now += 47;
            typeof(InputService).GetMethod("StepSensorFiltersWhileParked", Private)!.Invoke(b.Service, null);
            Assert.Equal(Ema((0f, 0f, -9.8f), (1f, 2f, -9f)), gravity[pad.InstanceGuid]);
        });

        /// <summary>The engine's stop drops every device's gravity, shake and
        /// compass state, so a start seeds each from its first sample. The
        /// stop closes devices without the confirmed-disconnect path.</summary>
        [Fact]
        public void The_engine_stop_drops_the_compass_state_with_the_gravity_and_shake() => RunSta(b =>
        {
            var forget = typeof(InputService).GetMethod("ForgetAllSensorFilters", Private);
            Assert.NotNull(forget);
            Assert.Contains("ForgetAllSensorFilters();", UiTickReadsGuardTests.Body(UiTickReadsGuardTests.Sources(), "Stop"));
            Guid g = Guid.NewGuid();
            var compass = Get<System.Collections.Generic.Dictionary<Guid, (float integYaw, bool seeded)>>(b.Service, "_compassState");
            var corr = Get<System.Collections.Generic.Dictionary<Guid, float>>(b.Service, "_compassCorr");
            var gravity = Get<System.Collections.Generic.Dictionary<Guid, (float gx, float gy, float gz)>>(b.Service, "_gravityState");
            var gravityAux = Get<System.Collections.Generic.Dictionary<Guid, (float gx, float gy, float gz)>>(b.Service, "_gravityStateAux");
            var shake = Get<System.Collections.Generic.Dictionary<Guid, (float g0, float env)>>(b.Service, "_shakeState");
            var shakeAux = Get<System.Collections.Generic.Dictionary<Guid, (float g0, float env)>>(b.Service, "_shakeStateAux");
            compass[g] = (1f, true); corr[g] = 0.5f; gravity[g] = (0f, 0f, -9.8f); gravityAux[g] = (0f, 0f, -9.8f);
            shake[g] = (9.8f, 0f); shakeAux[g] = (9.8f, 0f);
            forget!.Invoke(b.Service, null);
            Assert.Empty(compass);
            Assert.Empty(corr);
            Assert.Empty(gravity);
            Assert.Empty(gravityAux);
            Assert.Empty(shake);
            Assert.Empty(shakeAux);
        });

        /// <summary>The filter's step, as StepSensorDevice writes it.</summary>
        private static (float gx, float gy, float gz) Ema((float gx, float gy, float gz) p, (float x, float y, float z) s)
        {
            const float a = 0.02f;
            return (p.gx * (1f - a) + s.x * a, p.gy * (1f - a) + s.y * a, p.gz * (1f - a) + s.z * a);
        }

        /// <summary>The poll thread's steps while the timer is parked are the
        /// steps the timer's own ticks make: one series of samples, a tick
        /// apart, gives the same floats both ways, ticks caught up two at
        /// once included.</summary>
        [Fact]
        public void The_parked_steps_are_the_steps_the_timer_makes() => RunSta(b =>
        {
            long now = 0;
            Set(b.Service, "SensorClock", (Func<long>)(() => now));
            var state = new PadForge.Engine.CustomInputState();
            var pad = new UserDevice { InstanceGuid = Guid.NewGuid(), ProductName = "Gyro", InstanceName = "Gyro", HasAccel = true, IsOnline = true, InputState = state };
            lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(pad);
            var gravity = Get<System.Collections.Generic.Dictionary<Guid, (float gx, float gy, float gz)>>(b.Service, "_gravityState");
            var shake = Get<System.Collections.Generic.Dictionary<Guid, (float g0, float env)>>(b.Service, "_shakeState");
            var rng = new Random(7);
            var samples = new (float x, float y, float z)[21];
            for (int i = 0; i < samples.Length; i++)
                samples[i] = ((float)(rng.NextDouble() * 4 - 2), (float)(rng.NextDouble() * 4 - 2), (float)(-9.8 + rng.NextDouble() * 4 - 2));
            // Ticks 2k and 2k+1 read one sample, so a step of two owed ticks
            // reads what both ticks read.
            void Hold(int tick)
            {
                var s = samples[tick / 2];
                state.Accel[0] = s.x; state.Accel[1] = s.y; state.Accel[2] = s.z;
            }
            const int Ticks = 41;
            const long T0 = 500_000;

            var ui = new System.Collections.Generic.List<((float, float, float), (float, float))>();
            Set(b.Service, "_uiTimerParked", false);
            Set(b.Service, "_uiTickMs", 47.0);
            var uiStep = typeof(InputService).GetMethod("UpdateGravityEstimates", Private)!;
            for (int tick = 1; tick <= Ticks; tick++)
            {
                now = T0 + tick * 47L;
                Hold(tick);
                uiStep.Invoke(b.Service, null);
                if (tick % 2 == 1) ui.Add((gravity[pad.InstanceGuid], shake[pad.InstanceGuid]));
            }

            gravity.Clear();
            shake.Clear();
            Set(b.Service, "_lastGravityTickMs", 0L);
            Set(b.Service, "_lastUiStepMs", 0L);
            Set(b.Service, "_parkedGridMs", 0.0);
            Set(b.Service, "_uiTickMs", 47.0);
            Set(b.Service, "_uiTimerParked", true);
            var pollStep = typeof(InputService).GetMethod("StepSensorFiltersWhileParked", Private)!;
            int at = 0;
            for (int tick = 1; tick <= Ticks; tick += 2)
            {
                now = T0 + tick * 47L;
                Hold(tick);
                pollStep.Invoke(b.Service, null);
                Assert.Equal(ui[at++], (gravity[pad.InstanceGuid], shake[pad.InstanceGuid]));
            }
            Assert.Equal(ui.Count, at);
        });

        /// <summary>The poll loop runs the parked step at the top of every
        /// pass, ahead of the idle and focus-suspended branches, and a throw
        /// in it is an engine error, not the loop's end.</summary>
        [Fact]
        public void The_poll_loop_steps_the_parked_low_pass_ahead_of_every_branch()
        {
            string engine = ExtrasPageTests.RepoText("PadForge.App", "Common", "Input", "InputManager.cs").Replace("\r", "");
            int loop = engine.IndexOf("while (_running && System.Threading.Volatile.Read(ref _runGeneration) == generation)", StringComparison.Ordinal);
            int step = engine.IndexOf("StepSensorFilters();", loop, StringComparison.Ordinal);
            int idle = engine.IndexOf("if (BeginIdlePoll())", loop, StringComparison.Ordinal);
            Assert.True(loop > 0 && step > loop && step < idle, "the step is not at the top of the loop");
            string body = UiTickReadsGuardTests.Body(engine, "StepSensorFilters");
            Assert.Contains("try { step(); }", body);
            Assert.Contains("catch (Exception ex) { RaiseEngineError(", body);
            Assert.Contains("AttachSensorFilters(_inputManager);", UiTickReadsGuardTests.Sources());
            Assert.Contains("engine.SensorFilterStep = StepSensorFiltersWhileParked;", UiTickReadsGuardTests.Sources());
        }

        [Fact]
        public void A_return_after_a_long_hide_with_an_unmapped_device_reads_it_and_takes_the_full_rate() => RunSta(b =>
        {
            // Read gate pause: the device is online and publishes no state.
            var unmapped = new UserDevice { InstanceGuid = Guid.NewGuid(), ProductName = "Keys", InstanceName = "Keys", IsOnline = true };
            lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(unmapped);
            Assert.Null(unmapped.InputState);
            b.Service.IsPadPageVisible = true;
            b.Service.IsHomePageVisible = true;
            b.Service.WindowCannotRender = () => false;
            typeof(InputService).GetMethod("OnWindowRenderabilityChanged", Private)!
                .Invoke(b.Service, new object[] { AmbientMotionProbe.Instance, EventArgs.Empty });
            Assert.False(b.Service.UiTimerParked);
            Assert.Equal(TimeSpan.FromMilliseconds(33), b.Timer.Interval);
            // The first tick at the full rate reads it as the window shown.
            typeof(InputService).GetMethod("UiTimer_Tick", Private)!.Invoke(b.Service, new object[] { b.Timer, EventArgs.Empty });
            Assert.False(b.Service.UiTimerParked);
        });

        /// <summary>A slot turned on over the Automation pipe while parked:
        /// the pass its wake posts takes the engine out of idle, with no
        /// parked tick in between.</summary>
        [Fact]
        public void A_slot_turned_on_while_parked_wakes_the_engine_on_its_pass() => RunSta(b =>
        {
            var pad = new UserDevice { InstanceGuid = Guid.NewGuid(), ProductName = "Pad", InstanceName = "Pad", IsOnline = true };
            lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(pad);
            lock (SettingsManager.UserSettings.SyncRoot)
                SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = pad.InstanceGuid, MapTo = 0 });
            SettingsManager.SlotCreated[0] = true;
            SettingsManager.SlotEnabled[0] = false;
            b.Pump();
            Assert.True(b.Engine.IsIdle);

            var devices = new DeviceService(b.Main, new SettingsService(b.Main));
            devices.SetSlotEnabled(0, true);
            b.Pump();
            Assert.False(b.Engine.IsIdle);

            devices.SetSlotEnabled(0, false);
            b.Pump();
            Assert.True(b.Engine.IsIdle);
        });

        /// <summary>A device taken off its slot over the Automation pipe while
        /// parked: the pass its wake posts lets the engine idle, with no
        /// parked tick in between.</summary>
        [Fact]
        public void A_device_unassigned_while_parked_lets_the_engine_idle_on_its_pass() => RunSta(b =>
        {
            var pad = new UserDevice { InstanceGuid = Guid.NewGuid(), ProductName = "Pad", InstanceName = "Pad", IsOnline = true };
            lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(pad);
            lock (SettingsManager.UserSettings.SyncRoot)
                SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = pad.InstanceGuid, MapTo = 0 });
            SettingsManager.SlotCreated[0] = true;
            SettingsManager.SlotEnabled[0] = true;
            b.Pump();
            Assert.False(b.Engine.IsIdle);

            new DeviceService(b.Main, new SettingsService(b.Main)).UnassignDevice(pad.InstanceGuid);
            b.Pump();
            Assert.True(b.Engine.IsIdle);
        });

        /// <summary>A pass whose section throws still ends: the pass flag
        /// clears and the rate is picked, so the next request posts its pass.</summary>
        [Fact]
        public void A_pass_that_throws_still_picks_the_rate_and_lets_the_next_request_post() => RunSta(b =>
        {
            Set(b.Service, "_uiTimerParked", false);
            b.Timer.Interval = TimeSpan.FromMilliseconds(33);
            b.Service.ToggleMainWindow = () => throw new InvalidOperationException("section");
            b.Engine.PendingToggleWindow = true;
            var tick = typeof(InputService).GetMethod("UiTimer_Tick", Private)!;
            var thrown = Assert.Throws<TargetInvocationException>(() => tick.Invoke(b.Service, new object[] { b.Timer, EventArgs.Empty }));
            Assert.IsType<InvalidOperationException>(thrown.InnerException);
            Assert.False(Get<bool>(b.Service, "_inUiPass"));
            Assert.True(b.Service.UiTimerParked);
            Assert.Equal(TimeSpan.FromMilliseconds(InputService.ParkedIntervalMs), b.Timer.Interval);

            b.Service.ToggleMainWindow = null;
            b.Service.RequestUiPass();
            Assert.Equal(1, Get<int>(b.Service, "_uiPassPosted"));
            b.Pump();
            Assert.Equal(0, Get<int>(b.Service, "_uiPassPosted"));
        });

        /// <summary>Windows raises no foreground event for a window restored
        /// from the taskbar, only the end of its minimize, so both are hooked
        /// and each posts a pass while parked.</summary>
        [Fact]
        public void A_window_restored_from_the_taskbar_posts_a_pass_as_a_foreground_change_does() => RunSta(b =>
        {
            var hooked = new System.Collections.Generic.List<uint>();
            var seam = typeof(InputService).GetField("HookWinEvent", Private);
            Assert.NotNull(seam);
            seam!.SetValue(b.Service, new Func<uint, IntPtr>(evt => { hooked.Add(evt); return new IntPtr(100 + hooked.Count); }));
            typeof(InputService).GetMethod("HookForegroundChanges", Private)!.Invoke(b.Service, null);
            Assert.Equal(new uint[] { 0x0003, 0x0017 }, hooked);

            var proc = Get<Delegate>(b.Service, "_foregroundHookProc");
            foreach (uint evt in hooked)
            {
                long wakes = Get<long>(b.Service, "_uiWakes");
                proc.DynamicInvoke(IntPtr.Zero, evt, IntPtr.Zero, 0, 0, 0u, 0u);
                Assert.Equal(wakes + 1, Get<long>(b.Service, "_uiWakes"));
                Assert.Equal(1, Get<int>(b.Service, "_uiPassPosted"));
                b.Pump();
                Assert.Equal(0, Get<int>(b.Service, "_uiPassPosted"));
            }
            foreach (var f in new[] { "_foregroundHook", "_restoreHook" })
                typeof(InputService).GetField(f, Private)?.SetValue(b.Service, IntPtr.Zero);
        });

        /// <summary>A sensor device's confirmed disconnect drops its gravity,
        /// shake and compass state, so its return seeds from its first sample
        /// as a device that connects does.</summary>
        [Fact]
        public void A_confirmed_disconnect_drops_the_device_s_low_pass_state() => RunSta(b =>
        {
            var attach = typeof(InputService).GetMethod("AttachSensorFilters", Private);
            Assert.NotNull(attach);
            // The service's start hands its engine the hook.
            Assert.Contains("AttachSensorFilters(_inputManager);", UiTickReadsGuardTests.Sources());
            attach!.Invoke(b.Service, new object[] { b.Engine });
            Guid gone = Guid.NewGuid(), stays = Guid.NewGuid();
            var gravity = Get<System.Collections.Generic.Dictionary<Guid, (float gx, float gy, float gz)>>(b.Service, "_gravityState");
            var gravityAux = Get<System.Collections.Generic.Dictionary<Guid, (float gx, float gy, float gz)>>(b.Service, "_gravityStateAux");
            var shake = Get<System.Collections.Generic.Dictionary<Guid, (float g0, float env)>>(b.Service, "_shakeState");
            var shakeAux = Get<System.Collections.Generic.Dictionary<Guid, (float g0, float env)>>(b.Service, "_shakeStateAux");
            var compass = Get<System.Collections.Generic.Dictionary<Guid, (float integYaw, bool seeded)>>(b.Service, "_compassState");
            var corr = Get<System.Collections.Generic.Dictionary<Guid, float>>(b.Service, "_compassCorr");
            foreach (var g in new[] { gone, stays })
            {
                gravity[g] = (0f, 0f, -9.8f); gravityAux[g] = (0f, 0f, -9.8f);
                shake[g] = (9.8f, 0f); shakeAux[g] = (9.8f, 0f);
                compass[g] = (1f, true); corr[g] = 0.1f;
            }
            var ud = new UserDevice { InstanceGuid = gone, ProductName = "Gyro", InstanceName = "Gyro", HasAccel = true, IsOnline = true, InputState = new PadForge.Engine.CustomInputState() };
            // The drop comes after the row is offline, so a UI pass between
            // the two cannot seed the low-pass again from the last sample.
            var drop = b.Engine.SensorDeviceGone;
            bool? onlineAtDrop = null;
            b.Engine.SensorDeviceGone = g => { onlineAtDrop = ud.IsOnline || ud.InputState != null; drop(g); };
            typeof(InputManager).GetMethod("MarkDeviceOffline", Private)!.Invoke(b.Engine, new object[] { ud });
            Assert.False(onlineAtDrop);
            Assert.False(gravity.ContainsKey(gone));
            Assert.False(gravityAux.ContainsKey(gone));
            Assert.False(shake.ContainsKey(gone));
            Assert.False(shakeAux.ContainsKey(gone));
            Assert.False(compass.ContainsKey(gone));
            Assert.False(corr.ContainsKey(gone));
            Assert.True(gravity.ContainsKey(stays) && gravityAux.ContainsKey(stays) && shake.ContainsKey(stays)
                && shakeAux.ContainsKey(stays) && compass.ContainsKey(stays) && corr.ContainsKey(stays));
        });
    }
}
