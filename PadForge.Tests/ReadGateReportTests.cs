using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using PadForge.Common;
using PadForge.Common.Input;
using PadForge.Engine.Data;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The two reports the engine's read gate waits for from the window
    /// thread: whether the window is shown (hidden only in the tray, a
    /// minimized window counting as shown), and the devices Remote Link
    /// shares. Each is heard at an engine start and on a change.
    /// </summary>
    public class ReadGateReportTests
    {
        private static string Text(params string[] parts) => ExtrasPageTests.RepoText(parts).Replace("\r", "");

        private static T Field<T>(object target, string name)
            => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);

        private static InputManager Engine() => (InputManager)RuntimeHelpers.GetUninitializedObject(typeof(InputManager));

        [Fact]
        public void The_window_reads_as_hidden_only_in_the_tray()
        {
            var probe = new AmbientMotionProbe();
            int changes = 0;
            probe.WindowHiddenChanged += (_, _) => changes++;
            Assert.False(probe.IsWindowHidden);

            probe.ApplyWindowState(minimized: true, visible: true, active: false);
            Assert.False(probe.IsWindowHidden);
            Assert.Equal(0, changes);

            probe.ApplyWindowState(minimized: false, visible: false, active: false);
            Assert.True(probe.IsWindowHidden);
            Assert.Equal(1, changes);
            probe.ApplyWindowState(minimized: false, visible: false, active: false);
            Assert.Equal(1, changes);

            probe.ApplyWindowState(minimized: false, visible: true, active: true);
            Assert.False(probe.IsWindowHidden);
            Assert.Equal(2, changes);

            probe.MarkStartedWithoutWindow();
            Assert.True(probe.IsWindowHidden);
            Assert.Equal(3, changes);
        }

        /// <summary>A window that comes back tells the read gate first, so the
        /// engine reads every device again before the display lanes that run
        /// on its return read them.</summary>
        [Fact]
        public void A_return_reports_the_window_shown_before_the_lanes_run()
        {
            var probe = new AmbientMotionProbe();
            probe.MarkStartedWithoutWindow();
            var order = new System.Collections.Generic.List<string>();
            probe.WindowHiddenChanged += (_, _) => order.Add("shown " + !probe.IsWindowHidden);
            probe.RenderabilityChanged += (_, _) => order.Add("renders " + !probe.IsWindowMinimized);
            probe.ApplyWindowState(minimized: false, visible: true, active: true);
            Assert.Equal(new[] { "shown True", "renders True" }, order);
        }

        [Fact]
        public void The_engine_hears_whether_the_window_is_shown()
        {
            var probe = new AmbientMotionProbe();
            var engine = Engine();
            InputService.ReportWindowShownTo(engine, probe);
            Assert.True(Field<bool>(engine, "_windowShown"));
            probe.MarkStartedWithoutWindow();
            InputService.ReportWindowShownTo(engine, probe);
            Assert.False(Field<bool>(engine, "_windowShown"));
            probe.ApplyWindowState(minimized: true, visible: true, active: false);
            InputService.ReportWindowShownTo(engine, probe);
            Assert.True(Field<bool>(engine, "_windowShown"));
            InputService.ReportWindowShownTo(null, probe);
        }

        [Fact]
        public void The_engine_hears_every_device_Remote_Link_shares()
        {
            var engine = Engine();
            var a = new UserDevice { InstanceGuid = Guid.NewGuid() };
            var b = new UserDevice { InstanceGuid = Guid.NewGuid() };
            InputService.ReportRemoteLinkSharedTo(engine, new[] { a, null, b });
            Assert.Equal(new[] { a.InstanceGuid, b.InstanceGuid }, Field<Guid[]>(engine, "_remoteLinkShared"));
            InputService.ReportRemoteLinkSharedTo(engine, Array.Empty<UserDevice>());
            Assert.Empty(Field<Guid[]>(engine, "_remoteLinkShared"));
        }

        [Fact]
        public void Both_reports_come_at_the_start_and_on_each_change()
        {
            string park = Text("PadForge.App", "Services", "InputService.UiPark.cs");
            Assert.Contains("probe.WindowHiddenChanged += OnWindowHiddenChanged;\n            ReportWindowShownTo(_inputManager, probe);\n            ReportRemoteLinkShared();", park);
            Assert.Contains("PadForge.Common.AmbientMotionProbe.Instance.WindowHiddenChanged -= OnWindowHiddenChanged;", park);
            string service = Text("PadForge.App", "Services", "InputService.cs");
            Assert.Contains("_remoteLinkExposedSnapshot = System.Array.Empty<(RemotePeerDeviceInfo, ISdlInputDevice, UserDevice, RemoteDeltaAccumulator, byte)>();\n                ReportRemoteLinkShared();", service);
            Assert.Contains("_remoteLinkExposedSnapshot = sources.ToArray();\n                ReportRemoteLinkShared();", service);
        }
    }
}
