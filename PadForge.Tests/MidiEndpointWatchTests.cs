using System;
using System.Collections.Generic;
using System.Threading;
using PadForge.Common.Input;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The MIDI endpoint query ran every 15 s with nothing changed, and on
    /// every 2 s device pass while an endpoint was listed, because nothing
    /// told PadForge of a renamed endpoint or one the MIDI service adds with
    /// no device node. A Windows MIDI Services backend now watches the
    /// endpoints (MidiEndpointDeviceWatcher), each event asks for the next
    /// query, and while the watch reports the query runs on those events and
    /// on device changes alone. The watcher's events are driven here through
    /// the run a watch hands its start, since the test host reaches no MIDI
    /// service.
    /// </summary>
    public class MidiEndpointWatchTests
    {
        private static readonly List<(string Id, string Name)> One = new() { ("id", "Port") };

        [Fact]
        public void AStartedWatch_Reports_AndEachEventAsksForAQuery()
        {
            var watch = new MidiEndpointWatch();
            MidiEndpointWatch.Run run = null;
            int asks = 0, starts = 0, stops = 0;
            Assert.True(watch.Ensure(r => { run = r; starts++; return () => stops++; }, () => asks++));
            Assert.True(watch.Watching);
            Assert.True(watch.Ensure(_ => { starts++; return () => { }; }, () => asks++));
            Assert.Equal(1, starts);

            run.Changed();
            run.Changed();
            Assert.Equal(2, asks);

            // Stopped: the watch ends, asks once more, and the next ask
            // starts a new watcher after stopping the old one.
            run.End();
            Assert.False(watch.Watching);
            Assert.Equal(3, asks);
            MidiEndpointWatch.Run second = null;
            Assert.True(watch.Ensure(r => { second = r; starts++; return () => stops++; }, () => asks++));
            Assert.Equal(2, starts);
            Assert.Equal(1, stops);
            // A late event of the first watcher ends nothing.
            run.End();
            Assert.True(watch.Watching);
        }

        [Fact]
        public void AWatcherThatCannotStart_LeavesNoWatch()
        {
            var watch = new MidiEndpointWatch();
            Assert.False(watch.Ensure(_ => null, () => { }));
            Assert.False(watch.Watching);
            Assert.False(watch.Ensure(_ => throw new InvalidOperationException(), () => { }));
            Assert.False(watch.Watching);
            // A watcher that stops while it starts reads as not reporting.
            Assert.False(watch.Ensure(r => { r.End(); return () => { }; }, () => { }));
            Assert.False(watch.Watching);
            // A watcher whose status stops reporting with no Stopped event,
            // an abort, ends the watch at the next read.
            bool reporting = true;
            Assert.True(watch.Ensure(r => { r.Reporting = () => reporting; return () => { }; }, () => { }));
            Assert.True(watch.Watching);
            reporting = false;
            Assert.False(watch.Watching);
            reporting = true;
            Assert.False(watch.Watching);
        }

        [Fact]
        public void AClosedWatch_StopsItsWatcher_AndStartsNoOther()
        {
            var watch = new MidiEndpointWatch();
            int stops = 0, starts = 0;
            watch.Ensure(_ => { starts++; return () => stops++; }, () => { });
            watch.Close();
            Assert.Equal(1, stops);
            Assert.False(watch.Watching);
            Assert.False(watch.Ensure(_ => { starts++; return () => { }; }, () => { }));
            Assert.Equal(1, starts);
        }

        /// <summary>While a watch reports, a listed endpoint asks for no
        /// query, and the gate it is asked through has no rescan: thirty
        /// seconds of 2 s passes with nothing changed make no query. A device
        /// change still makes one.</summary>
        [Fact]
        public void WhileWatched_QuietPassesMakeNoQuery_AndADeviceChangeMakesOne()
        {
            var gate = new DeviceScanGate(DeviceScanGate.NoRescan);
            int changes = 0;
            long now = 1_000_000;
            Assert.True(InputManager.MidiQueryDue(false, One, () => gate.Due(now, changes), watched: true));
            now += DeviceScanGate.SettleMs;
            int queries = 0;
            for (int pass = 0; pass < 15; pass++)
            {
                now += 2000;
                if (InputManager.MidiQueryDue(false, One, () => gate.Due(now, changes), watched: true)) queries++;
            }
            Assert.Equal(0, queries);
            changes++;
            now += 2000;
            Assert.True(InputManager.MidiQueryDue(false, One, () => gate.Due(now, changes), watched: true));
            // An event of the watch asks for the next query.
            Assert.True(InputManager.MidiQueryDue(true, One, () => false, watched: true));
            // With no watch reporting, a listed endpoint asks on every pass.
            Assert.True(InputManager.MidiQueryDue(false, One, () => false, watched: false));
        }

        /// <summary>A query that failed quietly, an empty or short list with
        /// nothing thrown, disagrees with the watch's own list and asks for
        /// the next query, since no 15 s rescan follows it while the watch
        /// reports. A list that agrees by id asks for nothing.</summary>
        [Fact]
        public void AQueryTheWatchDisagreesWith_AsksForTheNextOne()
        {
            var watched = new List<string> { "SWD#MIDISRV#A" };
            Assert.True(InputManager.MidiQueryAgrees(new() { ("swd#midisrv#a", "Port") }, () => watched));
            Assert.False(InputManager.MidiQueryAgrees(new(), () => watched));
            Assert.False(InputManager.MidiQueryAgrees(new() { ("x", "X") }, () => watched));
            Assert.False(InputManager.MidiQueryAgrees(new() { ("swd#midisrv#a", "Port") }, () => throw new InvalidOperationException()));
            // No watch reporting: the 15 s rule is in place, nothing to agree with.
            Assert.True(InputManager.MidiQueryAgrees(new(), () => null));
            var watch = new MidiEndpointWatch();
            Assert.Null(watch.WatchedNormalIds());
            watch.Ensure(r => { r.NormalIds = () => watched; return () => { }; }, () => { });
            Assert.Same(watched, watch.WatchedNormalIds());
        }

        /// <summary>The device pass picks the gate by the backend's watch, the
        /// worker starts the watch before its query, and every Windows MIDI
        /// Services backend closes its watch when it stops.</summary>
        [Fact]
        public void ThePassAsksTheWatch_TheWorkerStartsIt_AndEachBackendClosesIt()
        {
            var d = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !System.IO.File.Exists(System.IO.Path.Combine(d.FullName, "PadForge.sln"))) d = d.Parent;
            Assert.NotNull(d);
            string Read(string file) => System.IO.File.ReadAllText(System.IO.Path.Combine(d.FullName, "PadForge.App", "Common", "Input", file));
            string step1 = Read("InputManager.Step1.UpdateDevices.cs");
            Assert.Contains("bool watched = MidiVirtualController.Backend?.EndpointsWatched == true;", step1);
            Assert.Contains("watching?.WatchEndpoints(_midiEndpointsChanged ??= () => _midiEnumAgain = true);", step1);
            Assert.Contains("if (watching != null && !MidiQueryAgrees(found, watching.WatchedNormalEndpointIds))", step1);
            foreach (var file in new[] { "MidiBackendAppSdk.cs", "MidiBackendInBox.cs" })
            {
                string backend = Read(file);
                Assert.Contains("_endpointWatch.Close();", backend);
                Assert.Contains("watcher.Stopped += stopped;", backend);
                Assert.Contains("watcher.Updated += updated;", backend);
                Assert.Contains("watcher.Added += added;", backend);
                Assert.Contains("watcher.Removed += removed;", backend);
                Assert.Contains("if (OffLimitsForTest) return false;", backend);
            }
        }
    }
}
