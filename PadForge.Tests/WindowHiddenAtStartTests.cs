using System;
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

        [Fact]
        public void The_main_window_marks_a_tray_start_and_reads_its_state_once_it_loads()
        {
            string window = Text("PadForge.App", "MainWindow.xaml.cs");
            Assert.Matches(new Regex(@"ShouldStartMinimizedToTray = firstWindow == CommandLineSwitches\.WindowStart\.Tray;\n(\s+//.*\n)+\s+if \(ShouldStartMinimizedToTray\)\n\s+PadForge\.Common\.AmbientMotionProbe\.Instance\.MarkStartedWithoutWindow\(\);"), window);
            Assert.Matches(new Regex(@"IsVisibleChanged \+= \(_, _\) => UpdateWindowRenderability\(\);\n(\s+//.*\n)+\s+UpdateWindowRenderability\(\);\n"), window);
            Assert.Contains("else if (PadForge.Common.AmbientMotionProbe.Instance.TakeFirstShow() | IsActive) SetAmbientMotion(true);", window);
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
