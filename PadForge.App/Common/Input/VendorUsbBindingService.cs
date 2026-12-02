using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using PadForge.Services;

namespace PadForge.Common.Input
{
    /// <summary>
    /// Watches for the controllers <see cref="VendorUsbDriverInstaller"/>
    /// binds and binds each one when it appears (hifihedgehog/SDL#33), with no
    /// prompt, as the DualShock 3 is bound on plug-in (Ds3DirectService's
    /// OpenUsb). SDL opens a device at its next device change once WinUSB or
    /// xusb22 serves it, so nothing here talks to SDL. The monitor loop is
    /// SpaceMouseService's.
    /// </summary>
    public sealed class VendorUsbBindingService
    {
        private const int SweepMs = 3000;

        /// <summary>At most one bind per ID in this window. A device Windows
        /// keeps moving back to HidUsb is bound again at this pace, never on
        /// every sweep.</summary>
        private const long RetryMs = 30000;

        /// <summary>Failed binds of one ID before this session stops
        /// trying.</summary>
        private const int MaxFailures = 3;

        private readonly Action<string> _log;
        private volatile bool _running;
        private Thread _monitor;
        private CancellationTokenSource _cts;

        // Monitor thread only.
        private readonly Dictionary<string, (long At, int Failures)> _attempts = new(StringComparer.OrdinalIgnoreCase);
        private string _lastVerdict;

        /// <summary>A sweep walks every present USB node. A controller comes
        /// as a device change the main window counts, so the walk runs at the
        /// monitor's start, after a change and every interval while a bind
        /// waits for its retry or the last walk failed
        /// (<see cref="DeviceWalkPacer"/>). With nothing owed the monitor
        /// sleeps with no timeout, until Stop or the next change.</summary>
        private readonly DeviceWalkPacer _pacer;
        private bool _retryWaits;

        /// <summary>The sweep, true when a node is left to bind.
        /// <see cref="Sweep"/> unless a test gives its own.</summary>
        private readonly Func<bool> _sweep;

        /// <summary>The monitor's one wait, set by Stop and by every device
        /// change.</summary>
        private readonly AutoResetEvent _wake = new(false);

        private int _walks, _passes;

        /// <summary>Sweeps made and the monitor's passes so far, for the
        /// tests.</summary>
        internal int Walks => Volatile.Read(ref _walks);
        internal int Passes => Volatile.Read(ref _passes);

        public VendorUsbBindingService(Action<string> log = null) : this(log, null, SweepMs) { }

        /// <summary>Test seam: <paramref name="sweep"/> stands in for the
        /// sweep and <paramref name="sweepMs"/> for the interval.</summary>
        internal VendorUsbBindingService(Action<string> log, Func<bool> sweep, int sweepMs)
        {
            _log = log ?? (_ => { });
            _sweep = sweep ?? Sweep;
            _pacer = new DeviceWalkPacer(sweepMs);
        }

        public void Start()
        {
            if (_running) return;
            _running = true;
            _cts = new CancellationTokenSource();
            _monitor = new Thread(MonitorLoop) { IsBackground = true, Name = "VendorUsbBinder" };
            _monitor.Start();
        }

        public void Stop()
        {
            _running = false;
            try { _cts?.Cancel(); } catch { }
            _wake.Set();
            try { _monitor?.Join(3000); } catch { }
            _monitor = null;
        }

        private void MonitorLoop()
        {
            DeviceChanges.Listen(_wake);
            try
            {
                while (_running)
                {
                    if (_pacer.Walk(Environment.TickCount64, _retryWaits))
                    {
                        PadForge.Engine.LoopWakes.Mark(PadForge.Engine.LoopWakes.Site.VendorUsbWalk);
                        Interlocked.Increment(ref _walks);
                        try { _retryWaits = _sweep(); }
                        catch (Exception ex)
                        {
                            // A failed walk is tried again at the next interval.
                            _retryWaits = true;
                            _log("sweep failed: " + ex.Message);
                        }
                    }

                    // Stop sets the wake, which ends the wait at once.
                    int wait = _pacer.WaitMs(Environment.TickCount64, _retryWaits);
                    PadForge.Engine.LoopWakes.Mark(PadForge.Engine.LoopWakes.Site.VendorUsb);
                    Interlocked.Increment(ref _passes);
                    _wake.WaitOne(wait);
                }
            }
            finally
            {
                DeviceChanges.Unlisten(_wake);
            }
        }

        /// <summary>True when a node is left to bind on a later sweep.</summary>
        private bool Sweep()
        {
            var nodes = VendorUsbDriverInstaller.ListPresentUsbNodes();
            var wanted = new List<(VendorUsbDriverInstaller.UsbNode Node, VendorUsbDriverInstaller.BindPlan Plan)>();
            bool refused = Ds3DriverInstaller.PackageRefused;
            foreach (var node in nodes)
            {
                // A node whose inbox bind failed this run, or a plan this PC
                // has no route for since it refused PadForge's package, is
                // left alone and owes no retry: each try would drop the
                // device again, or offer the refused package again.
                if (VendorUsbDriverInstaller.Plan(node) is { } plan)
                {
                    if (!VendorUsbDriverInstaller.AutoBindLeaves(node, plan, refused))
                        wanted.Add((node, plan));
                }
            }

            // Said when it changes, so sweeps that run every interval, after
            // a device change or while a bind waits, cannot flood the ring.
            string verdict = wanted.Count == 0 ? null : string.Join(", ", wanted.Select(w =>
                $"{w.Plan.Name} {w.Node.InstanceId} on {(string.IsNullOrEmpty(w.Node.Service) ? "(no driver)" : w.Node.Service)}"
                + $" for {(w.Plan.Driver == VendorUsbDriverInstaller.BindDriver.Xusb22 ? "xusb22" : "WinUSB")}"));
            if (verdict != _lastVerdict)
            {
                _lastVerdict = verdict;
                if (verdict != null) _log("needs a driver: " + verdict);
            }

            // One bind covers every node its ID names.
            var bound = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool left = false;
            foreach (var (node, plan) in wanted)
            {
                if (!_running) return left;
                if (!bound.Add(plan.BindId)) continue;

                long now = Environment.TickCount64;
                _attempts.TryGetValue(plan.BindId, out var last);
                if (last.Failures >= MaxFailures) continue;
                if (last.At != 0 && now - last.At < RetryMs) { left = true; continue; }

                bool ok = VendorUsbDriverInstaller.Bind(plan, node.InstanceId, nodes, _log, _cts.Token);
                int failures = ok ? 0 : last.Failures + 1;
                _attempts[plan.BindId] = (now, failures);
                if (failures == MaxFailures)
                    _log($"{plan.Name}: {MaxFailures} binds of {plan.BindId} failed, so this session stops trying.");
                else if (!ok) left = true;
            }
            return left;
        }
    }
}
