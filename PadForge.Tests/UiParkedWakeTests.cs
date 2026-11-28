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

            public Bench()
            {
                SettingsManager.UserDevices = new DeviceCollection();
                SettingsManager.UserSettings = new SettingsCollection();
                Main.Dashboard.EnableMenuOverlay = false;
                Main.Dashboard.EnableShiftLayerFlyout = false;
                Main.Dashboard.EnableDeviceDisconnectedNote = false;
                Main.Dashboard.EnableDeviceConnectedNote = false;
                Service = new InputService(Main);
                typeof(InputManager).GetField("_running", Private)!.SetValue(Engine, true);
                Set(Service, "_inputManager", Engine);
                Timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(InputService.ParkedIntervalMs) };
                Set(Service, "_uiTimer", Timer);
                Set(Service, "_uiTimerParked", true);
                Set(Service, "_deviceNotesQuiet", true);
                Service.WindowCannotRender = () => true;
                Action wake = Service.RequestUiPass;
                Set(Service, "_uiWakeTarget", wake);
                UiWake.Attach(wake);
                UserDevice.OnlineChanged = wake;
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
                UserDevice.OnlineChanged = null;
                Set(Service, "_inputManager", null);
                SettingsManager.UserDevices = _devices;
                SettingsManager.UserSettings = _settings;
                SettingsManager.SlotCreated[0] = _created0;
                SettingsManager.SlotEnabled[0] = _enabled0;
                Engine.Dispose();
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
            b.Main.Dashboard.EnableDeviceDisconnectedNote = true;
            b.Main.Dashboard.EnableDeviceConnectedNote = true;
            Assert.True(b.Service.UiTimerParked);
            pad.IsOnline = true;
            b.Pump();
            Assert.False(b.Engine.IsIdle);
            var notes = Get<DeviceNoteDirector>(b.Service, "_deviceNotes");
            Assert.True(!b.Service.UiTimerParked || notes.Knows(pad.InstanceGuid));
        });

        [Fact]
        public void The_radial_menu_takes_the_full_rate_on_its_wake() => RunSta(b =>
        {
            Set(b.Engine, "_activeMenuOverlay", new InputManager.MenuOverlayState { StampMs = PadForge.Engine.Menus.MenuClock.NowMs });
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

        /// <summary>A gyro pad online with no reader of the low-pass in the
        /// configuration: the timer parks, a parked pass steps nothing, and
        /// the first step at the full rate seeds the pad from its sample.</summary>
        /// <summary>A measurement for the polling rate's pick holds the
        /// engine awake from the pass its start wakes, and lets it idle on
        /// the pass its end wakes, with no tick in between: nothing is on a
        /// slot, so the engine idles whenever no measurement runs.</summary>
        [Fact]
        public void A_pick_measurement_holds_the_engine_awake_and_lets_it_go_on_its_wakes() => RunSta(b =>
        {
            b.Engine.IsIdle = true;
            var measure = b.Engine.MeasurePassMicroseconds();
            b.Pump();
            Assert.False(b.Engine.IsIdle);
            for (int i = 0; i < InputManager.RatePickWarmupPasses + InputManager.RatePickPasses; i++)
                b.Engine.RatePickPass(passGap: 1);
            Assert.True(measure.IsCompleted);
            b.Pump();
            Assert.True(b.Engine.IsIdle);

            // Given up, as a stop gives it up.
            b.Engine.MeasurePassMicroseconds();
            b.Pump();
            Assert.False(b.Engine.IsIdle);
            b.Engine.CancelRatePick();
            b.Pump();
            Assert.True(b.Engine.IsIdle);
        });

        [Fact]
        public void A_gyro_pad_with_no_reader_parks_and_the_low_pass_seeds_again_after() => RunSta(b =>
        {
            var state = new PadForge.Engine.CustomInputState();
            state.Accel[0] = 1f; state.Accel[1] = 2f; state.Accel[2] = -9f;
            var pad = new UserDevice { InstanceGuid = Guid.NewGuid(), ProductName = "Gyro", InstanceName = "Gyro", HasAccel = true, IsOnline = true, InputState = state };
            lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(pad);
            var gravity = Get<System.Collections.Generic.Dictionary<Guid, (float gx, float gy, float gz)>>(b.Service, "_gravityState");

            // Parked: the pass steps nothing, sees the pad, and parks again.
            b.Service.RequestUiPass();
            b.Pump();
            Assert.Empty(gravity);
            Assert.True(Get<bool>(b.Service, "_gravityDevicesOnline"));
            Assert.True(b.Service.UiTimerParked);

            // At the full rate the low-pass steps, seeded from the sample.
            Set(b.Service, "_uiTimerParked", false);
            typeof(InputService).GetMethod("UpdateGravityEstimates", Private)!.Invoke(b.Service, null);
            Assert.Equal((1f, 2f, -9f), gravity[pad.InstanceGuid]);
        });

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
    }
}
