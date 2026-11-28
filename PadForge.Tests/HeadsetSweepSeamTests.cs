using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using PadForge.Common.Input;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The headset sweep and the pass that starts it, driven through their
    /// seams: the HID interface list, the failed tracker check, the walk of
    /// every node and the tracker enumeration are stand-ins, the rebind is
    /// refused by the test host's fence, and the PnP record mining is marked
    /// done, so no test reaches a device or the Bluetooth radio. The class
    /// sits in the DeviceChanges collection because the gates it consumes
    /// read the change count.
    /// </summary>
    [Collection("DeviceChanges")]
    public class HeadsetSweepSeamTests : IDisposable
    {
        private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

        private readonly InputManager _im = new InputManager();
        private int _checks, _walks, _enumerations;

        public HeadsetSweepSeamTests()
        {
            Assert.Empty(SonyHeadsetMotionRuntime.GetPersistedAddresses());
            InputManager.HeadsetHidPathsSeam = () => new[] { @"\\?\hid#a" };
            InputManager.HeadsetEnumerateSeam = () =>
            {
                Interlocked.Increment(ref _enumerations);
                return new List<SonyHeadsetMotionRuntime.Candidate>();
            };
            Set("_headsetMinedPnpTree", true);
        }

        public void Dispose()
        {
            WaitForSweep();
            InputManager.HeadsetHidPathsSeam = null;
            InputManager.HeadsetFailedTrackersSeam = null;
            InputManager.HeadsetWalkSeam = null;
            InputManager.HeadsetEnumerateSeam = null;
            _im.Dispose();
        }

        private object Get(string field) => typeof(InputManager).GetField(field, Private).GetValue(_im);
        private void Set(string field, object value) => typeof(InputManager).GetField(field, Private).SetValue(_im, value);

        private void Check(HeadsetTrackerRepair.FailedTrackers answer)
            => InputManager.HeadsetFailedTrackersSeam = () => { Interlocked.Increment(ref _checks); return answer; };

        private void Walk(int matches, string instance, string hardwareId)
            => InputManager.HeadsetWalkSeam = (out string i, out string h) =>
            {
                Interlocked.Increment(ref _walks);
                i = instance;
                h = hardwareId;
                return matches;
            };

        private void Sweep()
            => typeof(InputManager).GetMethod("HeadsetMotionSweep", Private).Invoke(_im, new object[] { null });

        private void Pass() => typeof(InputManager).GetMethod("UpdateHeadsetMotionDevices", Private).Invoke(_im, null);

        private void WaitForSweep()
        {
            var clock = Stopwatch.StartNew();
            while ((bool)Get("_headsetSweepRunning") && clock.ElapsedMilliseconds < 5000) Thread.Sleep(5);
            Assert.False((bool)Get("_headsetSweepRunning"));
        }

        /// <summary>Both gates' first ask comes back yes. Taking it here
        /// leaves them answering no until a device change or 15 s.</summary>
        private void SpendTheGates(bool timedToo)
        {
            long now = Environment.TickCount64;
            ((DeviceScanGate)Get("_headsetScan")).Due(now);
            if (timedToo) ((DeviceScanGate)Get("_headsetTimed")).Due(now);
        }

        [Fact]
        public void AFailedTrackerTheCheckFinds_IsRebound_WithNoWalk()
        {
            Check(new HeadsetTrackerRepair.FailedTrackers(1, @"BTHENUM\T1", "HID_A&UP:0020_U:00E1"));
            Walk(0, null, null);
            Sweep();
            Assert.Equal(1, _checks);
            Assert.Equal(0, _walks);
            Assert.Equal(1, (int)Get("_headsetRepairMatches"));
            Assert.Equal(@"BTHENUM\T1", (string)Get("_headsetLastRebindInstance"));
        }

        [Fact]
        public void ACheckWithNoAnswer_FallsBackToTheWalk()
        {
            Check(HeadsetTrackerRepair.FailedTrackers.NoAnswer);
            Walk(1, @"BTHENUM\W1", "HID_W&UP:0020_U:00E1");
            Sweep();
            Assert.Equal(1, _walks);
            Assert.Equal(1, (int)Get("_headsetRepairMatches"));
            Assert.Equal(@"BTHENUM\W1", (string)Get("_headsetLastRebindInstance"));
        }

        /// <summary>A timed look that finds work (here a failed tracker)
        /// hands its check to the sweep it starts: one check for both.</summary>
        [Fact]
        public void ATimedLookThatFindsWork_HandsItsCheckToTheSweep()
        {
            Check(new HeadsetTrackerRepair.FailedTrackers(1, @"BTHENUM\T1", "HID_A&UP:0020_U:00E1"));
            Walk(0, null, null);
            Set("_headsetKeepSweeping", false);
            Set("_headsetHidPaths", new[] { @"\\?\hid#a" });
            Set("_headsetNextSweepTicks", 0L);
            SpendTheGates(timedToo: false);

            Pass();
            WaitForSweep();
            Assert.Equal(1, _enumerations);
            Assert.Equal(1, _checks);
            Assert.Equal(0, _walks);
            Assert.Equal(1, (int)Get("_headsetRepairMatches"));
        }

        /// <summary>A tracker the poll thread retires with no device change
        /// (here a row the user removed) is swept for on the next pass due,
        /// with both gates answering no, and the sweep clears the mark.</summary>
        [Fact]
        public void ARetiredTracker_KeepsTheIntervalUntilTheNextSweep()
        {
            Check(new HeadsetTrackerRepair.FailedTrackers(0, null, null));
            Walk(0, null, null);
            Set("_headsetKeepSweeping", false);
            Set("_headsetNextSweepTicks", long.MaxValue);
            SpendTheGates(timedToo: true);
            var opened = (Dictionary<string, SonyHeadsetMotionDevice>)Get("_openedHeadsets");
            var dev = new SonyHeadsetMotionDevice(new SonyHeadsetMotionRuntime.Candidate { Path = @"\\?\hid#tracker", Name = "Tracker" });
            lock (Get("_headsetLock")) opened[dev.DevicePath] = dev;

            Pass();
            Assert.True((bool)Get("_headsetRetired"));
            Assert.Empty(opened);
            Assert.Equal(0, _enumerations);

            Set("_headsetNextSweepTicks", 0L);
            Pass();
            WaitForSweep();
            Assert.Equal(1, _enumerations);
            Assert.False((bool)Get("_headsetRetired"));
            Assert.False((bool)Get("_headsetKeepSweeping"));
        }
    }
}
