using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Threading;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The window thread's bench meter (PADFORGE_DIAG): it names each
    /// dispatcher operation by its source through two private WPF fields, so
    /// these pin that the names come out on this WPF, and how one report
    /// line is laid out.
    /// </summary>
    public class UiThreadMeterTests
    {
        private static void RunSta(Action body)
        {
            Exception failure = null;
            var t = new Thread(() =>
            {
                try { body(); }
                catch (Exception ex) { failure = ex; }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            Assert.True(t.Join(30000), "STA test body timed out");
            if (failure != null) throw failure;
        }

        private static void TimerHandlerForTheTest(object sender, EventArgs e) { }

        private static void PostedForTheTest() { }

        [Fact]
        public void A_timer_is_named_by_its_interval_and_handler_and_a_post_by_its_method()
        {
            var names = new List<string>();
            RunSta(() =>
            {
                var d = Dispatcher.CurrentDispatcher;
                d.Hooks.OperationStarted += (_, e) => names.Add(UiThreadMeter.OpName(e.Operation));
                var timer = new DispatcherTimer(DispatcherPriority.Normal, d) { Interval = TimeSpan.FromMilliseconds(5) };
                timer.Tick += TimerHandlerForTheTest;
                var frame = new DispatcherFrame();
                timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
                timer.Start();
                d.BeginInvoke(new Action(PostedForTheTest));
                Dispatcher.PushFrame(frame);
            });
            Assert.Contains(names, n => n.StartsWith("timer 5ms UiThreadMeterTests.TimerHandlerForTheTest+UiThreadMeterTests.<", StringComparison.Ordinal));
            Assert.Contains("UiThreadMeterTests.PostedForTheTest", names);
            Assert.DoesNotContain("?", names);
        }

        [Fact]
        public void Without_the_bench_variable_nothing_is_attached()
        {
            Assert.Equal(!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PADFORGE_DIAG")), UiThreadMeter.On);
            if (UiThreadMeter.On) return;
            bool attached = true;
            RunSta(() =>
            {
                UiThreadMeter.Install(Dispatcher.CurrentDispatcher);
                attached = UiThreadMeter.Attached;
                UiThreadMeter.Detach();
            });
            Assert.False(attached);
        }

        [Fact]
        public void Attached_it_writes_a_line_naming_the_timer_that_ran()
        {
            RunSta(() =>
            {
                var d = Dispatcher.CurrentDispatcher;
                UiThreadMeter.Attach(d, 300);
                try
                {
                    Assert.True(UiThreadMeter.Attached);
                    var timer = new DispatcherTimer(DispatcherPriority.Normal, d) { Interval = TimeSpan.FromMilliseconds(10) };
                    timer.Tick += TimerForTheLineTest;
                    timer.Start();
                    var frame = new DispatcherFrame();
                    var stop = new DispatcherTimer(DispatcherPriority.Normal, d) { Interval = TimeSpan.FromMilliseconds(1500) };
                    stop.Tick += (_, _) => { stop.Stop(); timer.Stop(); frame.Continue = false; };
                    stop.Start();
                    Dispatcher.PushFrame(frame);
                }
                finally { UiThreadMeter.Detach(); }
            });
            string line = PadForge.Engine.SdlDiagLog.Snapshot().Split('\n')
                .FirstOrDefault(l => l.Contains("UITHREAD ") && l.Contains("timer 10ms UiThreadMeterTests.TimerForTheLineTest"));
            Assert.NotNull(line);
            Assert.Matches(@"cpu=\d+\.\d\dms self=\d+\.\d\dms times=", line);
            Assert.Contains(" | msg n=", line);
            Assert.False(UiThreadMeter.Attached);
        }

        private static void TimerForTheLineTest(object sender, EventArgs e) { }

        [Fact]
        public void The_line_lists_each_kind_dearest_first_and_empties_the_window()
        {
            var tally = new UiThreadMeter.Tally();
            tally.Add(UiThreadMeter.Tally.Kind.Op, "cheap", 100);
            tally.Add(UiThreadMeter.Tally.Kind.Op, "dear", 3000);
            tally.Add(UiThreadMeter.Tally.Kind.Op, "dear", 1000);
            tally.Add(UiThreadMeter.Tally.Kind.Cross, "posted", 0);
            tally.Add(UiThreadMeter.Tally.Kind.Tick, "syncvm", 500);

            string line = tally.TakeLine("UITHREAD", 10.0);

            Assert.Equal(
                "UITHREAD | op n=3 us=410; dear n=2 us=400; cheap n=1 us=10"
                + " | msg n=0 us=0 | tick n=1 us=50; syncvm n=1 us=50 | cross n=1; posted n=1",
                line);
            Assert.Equal("UITHREAD | op n=0 us=0 | msg n=0 us=0 | tick n=0 us=0 | cross n=0",
                tally.TakeLine("UITHREAD", 10.0));
        }
    }
}
