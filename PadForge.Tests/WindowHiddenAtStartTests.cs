using System;
using System.Collections.Generic;
using PadForge.Services;
using PadForge.ViewModels;
using System.Text.RegularExpressions;
using PadForge.Common;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// A start to the tray shows no window, and the handlers that keep the
    /// ambient probe true are hooked when the window first loads. These pin
    /// that the probe says such a window draws nothing and is not in front
    /// until its first show, that the first show reads as in front as a
    /// window shown at the start does, and that the window's return runs the
    /// display lanes once before it draws.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class WindowHiddenAtStartTests
    {
        private static string Text(params string[] parts) => ExtrasPageTests.RepoText(parts).Replace("\r", "");

        [Fact]
        public void A_start_without_a_window_reads_as_hidden_and_behind_until_its_first_show()
        {
            var probe = new AmbientMotionProbe();
            int changes = 0;
            probe.RenderabilityChanged += (_, _) => changes++;
            Assert.False(probe.IsWindowMinimized);
            Assert.True(probe.IsAppActive);
            Assert.False(probe.TakeFirstShow());

            probe.MarkStartedWithoutWindow();

            Assert.True(probe.IsWindowMinimized);
            Assert.False(probe.IsAppActive);
            Assert.Equal(1, changes);
            Assert.True(probe.TakeFirstShow());
            Assert.False(probe.TakeFirstShow());
        }

        /// <summary>What each reader of the probe reads. The views' frame
        /// subscriptions (RenderingSubscription: the 3D, 2D, schematic, KBM,
        /// MIDI, mouse and VR previews), the gates written inline in those
        /// views, the stick trail and peak hold, and the Pad page's centering
        /// and bass shaker meters all read IsWindowMinimized beside their own
        /// visibility. The halos and marquees read IsAppActive. The service
        /// reads both for its mirrors, its dashboard lane and its page lanes.</summary>
        private static List<string> Readings(AmbientMotionProbe probe, InputService service)
            => new()
            {
                "IsWindowMinimized=" + probe.IsWindowMinimized,
                "IsAppActive=" + probe.IsAppActive,
                "view frames attach=" + RenderingSubscription.ShouldAttach(true, true, probe.IsWindowMinimized),
                "mirrors stopped=" + (bool)typeof(InputService).GetMethod("DisplayMirrorsSuspended",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(service, null),
                "dashboard every ms=" + probe.DashboardGateMs,
            };

        /// <summary>The same probe, from its state at launch, through one
        /// path, read by every reader.</summary>
        private static List<string> After(InputService service, Action<AmbientMotionProbe> path)
        {
            var probe = AmbientMotionProbe.Instance;
            probe.TakeFirstShow();
            probe.IsWindowMinimized = false;
            probe.IsAppActive = true;
            path(probe);
            return Readings(probe, service);
        }

        [Fact]
        public void Every_reader_gets_from_a_tray_start_what_a_window_shown_then_sent_to_the_tray_gives_it()
        {
            var probe = AmbientMotionProbe.Instance;
            bool minimized = probe.IsWindowMinimized, active = probe.IsAppActive;
            var main = new MainViewModel();
            main.Settings.EnablePollingOnFocusLoss = true;
            var service = new InputService(main);
            try
            {
                // In the tray: shown and active, then hidden by minimize to
                // tray (Hide, which deactivates), against a start to the tray.
                var sentToTray = After(service, p => { p.ApplyWindowState(false, true, true); p.ApplyWindowState(false, false, false); });
                var trayStart = After(service, p => p.MarkStartedWithoutWindow());
                Assert.Equal(sentToTray, trayStart);
                Assert.Contains("IsWindowMinimized=True", trayStart);
                Assert.Contains("IsAppActive=False", trayStart);

                // Shown again and activated: the same readings both ways.
                var shownAgain = After(service, p => { p.ApplyWindowState(false, true, true); p.ApplyWindowState(false, false, false); p.ApplyWindowState(false, true, true); });
                var firstShow = After(service, p => { p.MarkStartedWithoutWindow(); p.ApplyWindowState(false, true, true); });
                Assert.Equal(shownAgain, firstShow);

                // A first show that is not activated reads as a tray start's
                // first show read before: renders, in front.
                var launchDefaults = After(service, p => { });
                var firstShowInactive = After(service, p => { p.MarkStartedWithoutWindow(); p.ApplyWindowState(false, true, false); });
                Assert.Equal(launchDefaults, firstShowInactive);
            }
            finally
            {
                probe.TakeFirstShow();
                probe.IsWindowMinimized = minimized;
                probe.IsAppActive = active;
            }
        }

        [Fact]
        public void The_halos_and_marquees_read_the_probe_itself()
        {
            Assert.Contains("internal static Func<bool> AppInFront = () => PadForge.Common.AmbientMotionProbe.Instance.IsAppActive;",
                Text("PadForge.App", "Controls", "Halo.cs"));
            Assert.Contains("internal static Func<bool> AppInFront = () => Common.AmbientMotionProbe.Instance.IsAppActive;",
                Text("PadForge.App", "Controls", "MarqueeLabel.cs"));
        }

        [Fact]
        public void The_main_window_marks_a_tray_start_and_reads_its_state_once_it_loads()
        {
            string window = Text("PadForge.App", "MainWindow.xaml.cs");
            Assert.Matches(new Regex(@"ShouldStartMinimizedToTray = firstWindow == CommandLineSwitches\.WindowStart\.Tray;\n(\s+//.*\n)+\s+if \(ShouldStartMinimizedToTray\)\n\s+PadForge\.Common\.AmbientMotionProbe\.Instance\.MarkStartedWithoutWindow\(\);"), window);
            Assert.Matches(new Regex(@"IsVisibleChanged \+= \(_, _\) => UpdateWindowRenderability\(\);\n(\s+//.*\n)+\s+UpdateWindowRenderability\(\);\n"), window);
            Assert.Contains("PadForge.Common.AmbientMotionProbe.Instance.ApplyWindowState(\n                WindowState == WindowState.Minimized, IsVisible, IsActive);", window);
        }

        [Fact]
        public void The_window_return_runs_the_display_lanes_a_tick_runs()
        {
            string service = Text("PadForge.App", "Services", "InputService.cs");
            Assert.Contains("_uiTimer.Start();\n            PadForge.Common.AmbientMotionProbe.Instance.RenderabilityChanged += OnWindowRenderabilityChanged;", service);
            Assert.Contains("PadForge.Common.AmbientMotionProbe.Instance.RenderabilityChanged -= OnWindowRenderabilityChanged;", service);

            int at = service.IndexOf("private void OnWindowRenderabilityChanged(object sender, EventArgs e)", StringComparison.Ordinal);
            Assert.True(at > 0);
            string handler = service.Substring(at, service.IndexOf("\n        }\n", at, StringComparison.Ordinal) - at);
            Assert.Contains("if (PadForge.Common.AmbientMotionProbe.Instance.IsWindowMinimized) return;", handler);
            Assert.Contains("if (_inputManager == null || !_inputManager.IsRunning) return;", handler);
            Assert.Matches(new Regex(@"if \(!DisplayMirrorsSuspended\(\)\)\n\s+UpdatePadMirrors\(\);\n\s+UpdateHomeHeld\(\);\n\s+if \(!BackgroundUiSuspended\(\)\)\n\s+\{\n\s+_lastGatedDashboardTick = Environment\.TickCount64;\n\s+UpdateDashboard\(\);\n\s+\}\n\s+UpdatePageLanes\(\);"), handler);

            int tick = service.IndexOf("private void UiTimer_Tick(object sender, EventArgs e)", StringComparison.Ordinal);
            string body = service.Substring(tick, service.IndexOf("\n        }\n", tick, StringComparison.Ordinal) - tick);
            Assert.Matches(new Regex(@"bool skipPadVmMirrors = DisplayMirrorsSuspended\(\);\n\s+if \(!skipPadVmMirrors\)\n\s+UpdatePadMirrors\(\);"), body);
            Assert.Contains("UpdatePageLanes();", body);
        }
    }
}
