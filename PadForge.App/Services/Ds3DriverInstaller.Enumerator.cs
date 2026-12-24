using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Nefarius.Utilities.DeviceManagement.Exceptions;
using Nefarius.Utilities.DeviceManagement.PnP;

namespace PadForge.Services
{
    /// <summary>
    /// <para>A radio restart Windows refuses, and Windows' Bluetooth
    /// enumerator after a radio restart.</para>
    ///
    /// <para>A radio restart removes every node under the radio: Windows'
    /// Bluetooth enumerator (BthEnum, the function driver of BTH\MS_BTHBRB
    /// and RFCOMM's upper filter on BTH\MS_RFCOMM) and each paired device's
    /// nodes with it. A program that keeps one of those removed nodes open
    /// keeps BthEnum.sys in memory, and every later load of it fails with
    /// STATUS_DRIVER_FAILED_PRIOR_UNLOAD (0xC000038E, Kernel-PnP event 219,
    /// problem 38), so no classic Bluetooth device can appear until the
    /// handles close. On a Surface Pro (2026-12-01) Windows' Audio Endpoint
    /// Builder and Windows Audio services and Dolby's DAX API service held
    /// handles to a removed sound device after a radio restart, and BthEnum
    /// failed to load from the first restart onward. Restarting those
    /// services took BthEnum.sys out of memory, and removing the two failed
    /// nodes and scanning for hardware changes (pnputil /remove-device and
    /// /scan-devices) loaded it again. No restart of Windows.</para>
    ///
    /// <para>PadForge restarts Windows' own audio services and nothing
    /// else. When the enumerator still fails after that, it names the
    /// processes that hold a removed device, and the pairing dialog shows
    /// them.</para>
    /// </summary>
    internal static partial class Ds3DriverInstaller
    {
        // ── A radio restart Windows refuses ─────────────────────────────────

        /// <summary>CONFIGRET's CR_REMOVE_VETOED: a program or a driver
        /// refused the node's removal. On the Surface the Bluetooth Support
        /// Service (bthserv) refused the radio's three times running, each
        /// after about 36 seconds (Kernel-PnP event 225, 2026-12-01).</summary>
        internal const uint CR_REMOVE_VETOED = 0x17;

        /// <summary>The pause before the one retry of a refused removal.</summary>
        internal const int VetoRetryMs = 3000;

        /// <summary>Whether a node removal failed because Windows refused it:
        /// Nefarius.Utilities.DeviceManagement's RemoveAndSetup throws its
        /// ConfigManagerException with the CONFIGRET in Value.</summary>
        internal static bool IsRemovalVetoed(Exception ex) =>
            ex is ConfigManagerException cm && cm.Value == CR_REMOVE_VETOED;

        /// <summary>Removes the radio's node and enumerates it again
        /// (<paramref name="rebuild"/>, PnPDevice.RemoveAndSetup), and once
        /// more after a pause when Windows refuses the removal. True when the
        /// rebuild ran. False when it was refused twice: the radio then runs
        /// as it was, and the log says the restart did not happen. Any other
        /// failure is thrown, as before. BthPS3's setup answers the same
        /// refusal by asking for a restart of Windows (CustomActions.cs
        /// RestartRadioAndAwait), which PadForge never does.</summary>
        internal static bool RebuildWithRetry(Action rebuild, Func<Exception, bool> refused,
            Action<string> log, Action<int> sleep)
        {
            try
            {
                rebuild();
                return true;
            }
            catch (Exception ex) when (refused(ex))
            {
                log("Windows refused to remove the Bluetooth radio for its restart, because a program "
                    + "was using it (" + ex.Message + "). Trying once more.");
            }
            sleep(VetoRetryMs);
            try
            {
                rebuild();
                return true;
            }
            catch (Exception ex) when (refused(ex))
            {
                log("Windows refused the Bluetooth radio restart again (" + ex.Message + "). "
                    + "The radio keeps running as it was, without the restart.");
                return false;
            }
        }

        // ── Windows' Bluetooth enumerator after a radio restart ─────────────

        internal const uint CM_PROB_NEED_RESTART = 14;
        internal const uint CM_PROB_DRIVER_FAILED_PRIOR_UNLOAD = 38;
        private const uint DN_STARTED = 0x00000008;

        /// <summary>A present node of Windows' Bluetooth enumerator, with
        /// its problem code and whether it started.</summary>
        internal readonly record struct EnumeratorNode(string InstanceId, uint Problem, bool Started);

        /// <summary>BTH\MS_BTHBRB, whose function driver BthEnum is, and
        /// BTH\MS_RFCOMM, where it is RFCOMM's upper filter. Both failed
        /// together on the Surface.</summary>
        internal static bool IsEnumeratorNode(string instanceId) =>
            instanceId != null
            && (instanceId.StartsWith(@"BTH\MS_BTHBRB\", StringComparison.OrdinalIgnoreCase)
                || instanceId.StartsWith(@"BTH\MS_RFCOMM\", StringComparison.OrdinalIgnoreCase));

        /// <summary>Problem 38 is BthEnum.sys still in memory from before the
        /// restart. Problem 14 is the same node after a restart of it alone
        /// met that copy again (pnputil /restart-device did that on the
        /// Surface). Both clear only once the old copy has left memory and
        /// the node is removed and enumerated again.</summary>
        internal static bool IsStuck(EnumeratorNode node) =>
            node.Problem is CM_PROB_DRIVER_FAILED_PRIOR_UNLOAD or CM_PROB_NEED_RESTART;

        /// <summary>What <see cref="ReloadEnumerator"/> does to the PC, one
        /// member per step, so a test runs its order with none of it.</summary>
        internal interface IEnumeratorSteps
        {
            /// <summary>The present enumerator nodes.</summary>
            IReadOnlyList<EnumeratorNode> Nodes();

            /// <summary>Restarts Windows' Audio Endpoint Builder and the
            /// services that depend on it.</summary>
            void RestartAudioServices(Action<string> log);

            /// <summary>Removes the node, as pnputil /remove-device does.</summary>
            void Uninstall(string instanceId, Action<string> log);

            /// <summary>Scans for hardware changes, as pnputil /scan-devices
            /// does.</summary>
            void Rescan();

            /// <summary>The programs holding a removed device, by name.</summary>
            IReadOnlyList<string> Holders();

            void Sleep(int ms);
        }

        /// <summary>Rounds of remove and rescan before the holders are named.</summary>
        internal const int ReloadAttempts = 3;

        /// <summary>The wait before each round, for the old copy to leave
        /// memory once its last handle closes.</summary>
        internal const int ReloadSettleMs = 1500;

        /// <summary>How long a rescanned node gets to start. On the Surface
        /// it had started four seconds after the scan.</summary>
        internal const int ReloadStartWaitMs = 5000;

        internal const int ReloadPollMs = 250;

        /// <summary>How long a failed reload is remembered. A ceremony can
        /// restart the radio several times in a row, and while a program
        /// still holds the device, each restart would restart the audio
        /// services again for nothing.</summary>
        internal const int FailedReloadMemoryMs = 60_000;

        /// <summary>What the last check of the enumerator found, and when a
        /// reload last failed.</summary>
        internal sealed class EnumeratorState
        {
            private readonly object _gate = new();
            private long? _failedAt;
            private bool _held;
            private string _heldBy;

            /// <summary>Raised when what <see cref="Held"/> answers has
            /// changed. It comes on the thread of the check, which holds the
            /// lock every radio restart takes, so a handler posts its work and
            /// never waits for another thread.</summary>
            internal event Action Changed;

            /// <summary>Whether the last check found the enumerator stuck
            /// and could not load it, with the programs named then (null
            /// when none was found).</summary>
            internal bool Held(out string heldBy)
            {
                lock (_gate)
                {
                    heldBy = _heldBy;
                    return _held;
                }
            }

            internal bool FailedWithin(long now, int ms)
            {
                lock (_gate) return _failedAt is long at && now - at < ms;
            }

            /// <summary>Whether the enumerator is held and no check has ended
            /// since <paramref name="tick"/>.</summary>
            internal bool HeldSinceBefore(long tick)
            {
                lock (_gate) return _held && _failedAt < tick;
            }

            internal void Loaded()
            {
                bool changed;
                lock (_gate)
                {
                    changed = _held;
                    _failedAt = null;
                    _held = false;
                    _heldBy = null;
                }
                if (changed) Changed?.Invoke();
            }

            internal void Failed(long now, string heldBy)
            {
                bool changed;
                lock (_gate)
                {
                    changed = !_held || _heldBy != heldBy;
                    _failedAt = now;
                    _held = true;
                    _heldBy = heldBy;
                }
                if (changed) Changed?.Invoke();
            }
        }

        /// <summary><para>The stretches of work that PadForge's exit waits
        /// for, since a process that ends inside one leaves the PC without
        /// what the work took away: Windows' audio services from the first
        /// stop to the last start, the enumerator's nodes from the first
        /// removal to the scan that brings them back, and the Bluetooth radio
        /// while it restarts (<see cref="RestartRadio"/>). A stretch begins
        /// under _cycleLock, which the exit never takes.</para>
        ///
        /// <para>The interface thread can wait here as Windows signs out, so
        /// nothing inside a stretch waits for that thread.</para></summary>
        internal sealed class RepairGate
        {
            private readonly object _sync = new();
            private int _inside;
            private long? _until;

            /// <summary>Whether PadForge is closing.</summary>
            internal bool Leaving
            {
                get { lock (_sync) return _until != null; }
            }

            /// <summary>Begins a stretch. False once PadForge is
            /// closing.</summary>
            internal bool Enter()
            {
                lock (_sync)
                {
                    if (_until != null) return false;
                    _inside++;
                    return true;
                }
            }

            internal void Leave()
            {
                lock (_sync)
                {
                    _inside--;
                    Monitor.PulseAll(_sync);
                }
            }

            /// <summary>Lets no stretch begin from here on and waits for the
            /// one that runs, at most <paramref name="maxMs"/>. True when none
            /// runs. An exit can call it twice, and both calls end by the
            /// first one's limit.</summary>
            internal bool Close(int maxMs)
            {
                lock (_sync)
                {
                    _until ??= Environment.TickCount64 + maxMs;
                    while (_inside > 0)
                    {
                        long left = _until.Value - Environment.TickCount64;
                        if (left <= 0) return false;
                        Monitor.Wait(_sync, (int)left);
                    }
                    return true;
                }
            }
        }

        private static readonly RepairGate s_repairs = new();

        /// <summary>How long an exit waits for a repair or a radio restart
        /// that runs.</summary>
        internal const int ExitRepairWaitMs = 20_000;

        /// <summary>The same as Windows signs out or shuts down, under the
        /// 5 seconds after which Windows takes a window for hung.</summary>
        internal const int SessionEndRepairWaitMs = 4_000;

        /// <summary>PadForge's exit (<see cref="RepairGate.Close"/>). With
        /// neither running it takes one lock and returns.</summary>
        internal static bool CloseRepairs(int maxMs) => s_repairs.Close(maxMs);

        private static readonly EnumeratorState s_enumerator = new();

        /// <summary>Whether the last check found the enumerator stuck and
        /// could not load it (<see cref="EnumeratorState.Held"/>).</summary>
        internal static bool EnumeratorHeld(out string heldBy) => s_enumerator.Held(out heldBy);

        /// <summary><see cref="EnumeratorState.Changed"/> of the PC's
        /// enumerator, whichever restart's check changed it.</summary>
        internal static event Action EnumeratorHeldChanged
        {
            add => s_enumerator.Changed += value;
            remove => s_enumerator.Changed -= value;
        }

        /// <summary><see cref="EnumeratorState.HeldSinceBefore"/>.</summary>
        internal static bool EnumeratorHeldSinceBefore(long tick) => s_enumerator.HeldSinceBefore(tick);

        /// <summary>Checks Windows' Bluetooth enumerator and loads it again
        /// when it is stuck. A pairing ceremony calls it before it restarts
        /// anything, since a stack left stuck earlier makes every later step
        /// fail. True when the enumerator runs. When it is false,
        /// <see cref="EnumeratorHeld"/> names what holds it.</summary>
        internal static bool EnsureEnumeratorLoaded(Action<string> log)
        {
            if (OffLimitsForTest) return true;
            lock (_cycleLock)
                return ReloadEnumerator(new LiveEnumeratorSteps(), s_enumerator, s_repairs, log, () => Environment.TickCount64, out _);
        }

        /// <summary>The check every radio restart ends with.</summary>
        private static void ReloadEnumeratorAfterRestart(Action<string> log)
        {
            if (OffLimitsForTest) return;
            try
            {
                lock (_cycleLock)
                    ReloadEnumerator(new LiveEnumeratorSteps(), s_enumerator, s_repairs, log, () => Environment.TickCount64, out _);
            }
            catch (Exception ex) { log("Checking Windows' Bluetooth enumerator failed: " + ex.Message); }
        }

        /// <summary>The check for a radio that has just been switched on or
        /// has arrived without a restart of PadForge's. It waits first, as the
        /// check after a restart does: the radio answers before its nodes are
        /// there, and a check without them finds nothing stuck.</summary>
        internal static void CheckEnumeratorOnArrivedRadio(Action<string> log)
        {
            if (OffLimitsForTest) return;
            Thread.Sleep(3000);
            ReloadEnumeratorAfterRestart(log);
        }

        /// <summary><para>Loads Windows' Bluetooth enumerator again when its
        /// nodes are stuck, the steps that worked on the Surface in their
        /// order: Windows' audio services restarted, then each stuck node
        /// removed and the hardware scanned again, until the nodes start.
        /// The audio services are not restarted again within
        /// <see cref="FailedReloadMemoryMs"/> of a failed reload, counted from
        /// its end, since a reload with slow services can take longer than
        /// that. When the nodes do not start after
        /// <see cref="ReloadAttempts"/> rounds, the programs that hold a
        /// removed device are named in <paramref name="heldBy"/> and the
        /// log.</para>
        ///
        /// <para>True when no node is stuck or the nodes started again. Once
        /// PadForge is closing, <paramref name="gate"/> lets no further step
        /// begin and the answer is false.</para></summary>
        internal static bool ReloadEnumerator(IEnumeratorSteps steps, EnumeratorState state, RepairGate gate, Action<string> log,
            Func<long> clock, out string heldBy)
        {
            heldBy = null;
            List<string> stuck = steps.Nodes().Where(IsStuck).Select(n => n.InstanceId).ToList();
            if (stuck.Count == 0)
            {
                state.Loaded();
                return true;
            }

            log("Windows could not load its Bluetooth enumerator (BthEnum) again on " + string.Join(", ", stuck)
                + ": a program still holds a Bluetooth device that a radio restart removed, which keeps the "
                + "old copy of the driver in memory.");
            if (state.FailedWithin(clock(), FailedReloadMemoryMs))
                log("Windows' audio services were restarted for this less than a minute ago, so they are not restarted again.");
            else if (!During(() => steps.RestartAudioServices(log)))
                return false;

            for (int attempt = 1; attempt <= ReloadAttempts; attempt++)
            {
                steps.Sleep(ReloadSettleMs);
                bool rebuilt = During(() =>
                {
                    foreach (string id in stuck)
                    {
                        try { steps.Uninstall(id, log); }
                        catch (Exception ex) { log("Could not remove " + id + ": " + ex.Message); }
                    }
                    steps.Rescan();
                });
                if (!rebuilt) return false;
                if (WaitForEnumerator(steps, stuck))
                {
                    log("Windows' Bluetooth enumerator loaded again.");
                    state.Loaded();
                    return true;
                }
            }

            IReadOnlyList<string> holders = steps.Holders();
            heldBy = holders.Count > 0 ? string.Join(", ", holders) : null;
            log(heldBy != null
                ? "Windows' Bluetooth enumerator still does not load. Holding a removed device: " + heldBy + "."
                : "Windows' Bluetooth enumerator still does not load, and no program holding a removed device was found.");
            state.Failed(clock(), heldBy);
            return false;

            bool During(Action stretch)
            {
                if (!gate.Enter())
                {
                    log("PadForge is closing, so it leaves Windows' Bluetooth enumerator as it is.");
                    return false;
                }
                try { stretch(); }
                finally { gate.Leave(); }
                return true;
            }
        }

        /// <summary>True once every node that was stuck is present and
        /// started. False as soon as one is stuck again, since the old copy
        /// is still in memory and waiting changes nothing, or when the wait
        /// ends.</summary>
        private static bool WaitForEnumerator(IEnumeratorSteps steps, IReadOnlyCollection<string> ids)
        {
            for (int waited = 0; ; waited += ReloadPollMs)
            {
                IReadOnlyList<EnumeratorNode> nodes = steps.Nodes();
                bool Has(Func<EnumeratorNode, bool> test, string id) =>
                    nodes.Any(n => string.Equals(n.InstanceId, id, StringComparison.OrdinalIgnoreCase) && test(n));
                if (ids.All(id => Has(n => n.Problem == 0 && n.Started, id))) return true;
                if (ids.Any(id => Has(IsStuck, id))) return false;
                if (waited >= ReloadStartWaitMs) return false;
                steps.Sleep(ReloadPollMs);
            }
        }

        private sealed class LiveEnumeratorSteps : IEnumeratorSteps
        {
            public IReadOnlyList<EnumeratorNode> Nodes() => ReadEnumeratorNodes();

            public void RestartAudioServices(Action<string> log) => RestartWindowsAudioServices(log);

            public void Uninstall(string instanceId, Action<string> log)
            {
                PnPDevice.GetDeviceByInstanceId(instanceId).Uninstall(out bool pending);
                log(pending ? "Windows did not finish removing " + instanceId + "." : "Removed " + instanceId + ".");
            }

            public void Rescan() => Devcon.Refresh();

            public IReadOnlyList<string> Holders() => RemovedDeviceHolders(HolderScanBudgetMs);

            public void Sleep(int ms) => Thread.Sleep(ms);
        }

        /// <summary>The present nodes of the BTH enumerator that BthEnum
        /// serves, read as <see cref="TryProbeBthPs3Children"/> reads
        /// BTHPS3BUS's.</summary>
        private static IReadOnlyList<EnumeratorNode> ReadEnumeratorNodes()
        {
            var nodes = new List<EnumeratorNode>();
            Guid none = Guid.Empty;
            IntPtr set = SetupDiGetClassDevsEnum(ref none, "BTH", IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
            if (set == IntPtr.Zero || set == INVALID_HANDLE) return nodes;
            try
            {
                var dev = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                var id = new StringBuilder(256);
                for (int i = 0; SetupDiEnumDeviceInfo(set, i, ref dev); i++)
                {
                    id.Clear();
                    if (!SetupDiGetDeviceInstanceId(set, ref dev, id, id.Capacity, out _)) continue;
                    string instance = id.ToString();
                    if (!IsEnumeratorNode(instance)) continue;
                    if (CM_Get_DevNode_Status(out uint status, out uint problem, dev.DevInst, 0) != 0) continue;
                    nodes.Add(new EnumeratorNode(instance, problem, (status & DN_STARTED) != 0));
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return nodes;
        }

        // ── Windows' audio services ─────────────────────────────────────────

        private const string AudioBuilderService = "AudioEndpointBuilder";
        private const uint SC_MANAGER_ENUMERATE_SERVICE = 0x0004;
        private const uint SERVICE_QUERY_STATUS = 0x0004, SERVICE_ENUMERATE_DEPENDENTS = 0x0008;
        private const uint SERVICE_START = 0x0010, SERVICE_STOP = 0x0020;
        private const uint SERVICE_CONTROL_STOP = 0x1, SERVICE_ACTIVE = 0x1, SERVICE_WIN32 = 0x30;
        private const uint SERVICE_STOPPED = 0x1, SERVICE_RUNNING = 0x4;
        private const int SC_STATUS_PROCESS_INFO = 0, SC_ENUM_PROCESS_INFO = 0;
        private const int ERROR_MORE_DATA = 234, ERROR_SERVICE_REQUEST_TIMEOUT = 1053, ERROR_SERVICE_ALREADY_RUNNING = 1056, ERROR_SERVICE_NOT_ACTIVE = 1062;
        private const int ServiceStopWaitMs = 15_000, ServiceStartWaitMs = 30_000;

        /// <summary>How long the services that have not stopped yet are waited
        /// for, all of them together, before the others start again.</summary>
        internal const int LateStopWaitMs = 30_000;

        /// <summary>What the restart of Windows' audio services does to the
        /// PC, one member per step, so a test runs its order with none of
        /// it.</summary>
        internal interface IAudioServiceSteps
        {
            /// <summary>The running services that depend on the Audio Endpoint
            /// Builder, in the order to stop them in.</summary>
            IReadOnlyList<string> RunningDependents();

            /// <summary>Asks the service to stop. True when it may stop, now or
            /// later, or was not running. False when Windows refused.</summary>
            bool Stop(string name);

            bool WaitStopped(string name, int ms);

            /// <summary>True when Windows took the start or the service
            /// runs.</summary>
            bool Start(string name);

            bool WaitRunning(string name, int ms);

            long NowMs();
        }

        /// <summary><para>Restarts Windows' Audio Endpoint Builder and every
        /// running service that depends on it, Windows Audio among them, and
        /// starts each one again that was asked to stop. Nothing is ended by
        /// force.</para>
        ///
        /// <para>A service can take its stop and end only later. It is waited
        /// for once more, up to <see cref="LateStopWaitMs"/> shared by all of
        /// them, and started once it has stopped: Windows answers a start of a
        /// service that is still stopping as if it ran, and the service then
        /// stays stopped. One that has not stopped by then is named in the log
        /// and left, and the others start without it.</para>
        ///
        /// <para>Once <paramref name="leaving"/> says PadForge is closing, no
        /// further service is stopped, and those that were are started without
        /// a wait for them to run.</para></summary>
        internal static void RestartAudioServices(IAudioServiceSteps steps, Func<bool> leaving, Action<string> log)
        {
            var asked = new List<string>();
            bool StopService(string name)
            {
                if (!steps.Stop(name)) return false;
                asked.Add(name);
                bool stopped = steps.WaitStopped(name, ServiceStopWaitMs);
                log(stopped ? "Stopped the " + name + " service." : "The " + name + " service has not stopped yet.");
                return stopped;
            }
            try
            {
                bool all = true;
                foreach (string name in steps.RunningDependents())
                    all &= !leaving() && StopService(name);
                if (all && !leaving()) StopService(AudioBuilderService);
            }
            finally
            {
                // The builder, which stops last, starts first, and the
                // dependents follow in their start order.
                asked.Reverse();
                long until = steps.NowMs() + LateStopWaitMs;
                foreach (string name in asked)
                {
                    if (!steps.WaitStopped(name, (int)Math.Max(0, until - steps.NowMs())))
                    {
                        log("The " + name + " service still has not stopped, so it was not started again.");
                        continue;
                    }
                    if (!steps.Start(name)) continue;
                    bool runs = !leaving() && steps.WaitRunning(name, ServiceStartWaitMs);
                    log(runs ? "Started the " + name + " service."
                        : leaving() ? "Asked Windows to start the " + name + " service."
                        : "The " + name + " service did not start.");
                }
            }
        }

        /// <summary>The restart (<see cref="RestartAudioServices"/>) through
        /// the Service Control Manager, as MidiServiceRecovery restarts
        /// midisrv. PadForge's own audio lists follow it
        /// (AudioServiceWatch).</summary>
        private static void RestartWindowsAudioServices(Action<string> log)
        {
            IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero)
            {
                log("Could not open the Service Control Manager (" + Marshal.GetLastWin32Error() + ").");
                return;
            }
            try
            {
                IntPtr builder = OpenServiceW(scm, AudioBuilderService,
                    SERVICE_STOP | SERVICE_START | SERVICE_QUERY_STATUS | SERVICE_ENUMERATE_DEPENDENTS);
                if (builder == IntPtr.Zero)
                {
                    log("Could not open the " + AudioBuilderService + " service (" + Marshal.GetLastWin32Error() + ").");
                    return;
                }
                try { RestartAudioServices(new LiveAudioServiceSteps(scm, builder, log), () => s_repairs.Leaving, log); }
                finally { CloseServiceHandle(builder); }
            }
            finally { CloseServiceHandle(scm); }
        }

        private sealed class LiveAudioServiceSteps : IAudioServiceSteps
        {
            private readonly IntPtr _scm, _builder;
            private readonly Action<string> _log;

            internal LiveAudioServiceSteps(IntPtr scm, IntPtr builder, Action<string> log)
            {
                _scm = scm;
                _builder = builder;
                _log = log;
            }

            /// <summary>In the reverse of their start order, which is the
            /// order to stop them in (EnumDependentServices).</summary>
            public IReadOnlyList<string> RunningDependents() => Ds3DriverInstaller.RunningDependents(_builder);

            /// <summary>A stop that timed out in the service's control handler
            /// (ERROR_SERVICE_REQUEST_TIMEOUT) reached the service, which can
            /// still stop, so it counts as taken.</summary>
            public bool Stop(string name)
            {
                IntPtr service = Open(name, SERVICE_STOP | SERVICE_QUERY_STATUS);
                if (service == IntPtr.Zero) return false;
                try
                {
                    var status = new SERVICE_STATUS();
                    if (ControlService(service, SERVICE_CONTROL_STOP, ref status)) return true;
                    int error = Marshal.GetLastWin32Error();
                    if (error is ERROR_SERVICE_NOT_ACTIVE or ERROR_SERVICE_REQUEST_TIMEOUT) return true;
                    _log("Could not stop the " + name + " service (" + error + ").");
                    return false;
                }
                finally { CloseServiceHandle(service); }
            }

            public bool WaitStopped(string name, int ms) => WaitFor(name, SERVICE_STOPPED, ms);

            public bool Start(string name)
            {
                IntPtr service = Open(name, SERVICE_START | SERVICE_QUERY_STATUS);
                if (service == IntPtr.Zero) return false;
                try
                {
                    if (StartServiceW(service, 0, IntPtr.Zero)) return true;
                    int error = Marshal.GetLastWin32Error();
                    if (error == ERROR_SERVICE_ALREADY_RUNNING) return true;
                    _log("Could not start the " + name + " service (" + error + ").");
                    return false;
                }
                finally { CloseServiceHandle(service); }
            }

            /// <summary>Ends early once PadForge is closing.</summary>
            public bool WaitRunning(string name, int ms) => WaitFor(name, SERVICE_RUNNING, ms, () => s_repairs.Leaving);

            public long NowMs() => Environment.TickCount64;

            private bool WaitFor(string name, uint state, int ms, Func<bool> giveUp = null)
            {
                IntPtr service = Open(name, SERVICE_QUERY_STATUS);
                if (service == IntPtr.Zero) return false;
                try { return WaitForServiceState(service, state, ms, giveUp); }
                finally { CloseServiceHandle(service); }
            }

            private IntPtr Open(string name, uint access)
            {
                IntPtr service = OpenServiceW(_scm, name, access);
                if (service == IntPtr.Zero)
                    _log("Could not open the " + name + " service (" + Marshal.GetLastWin32Error() + ").");
                return service;
            }
        }

        private static List<string> RunningDependents(IntPtr service)
        {
            var names = new List<string>();
            EnumDependentServicesW(service, SERVICE_ACTIVE, IntPtr.Zero, 0, out uint needed, out _);
            if (needed == 0) return names;
            IntPtr buffer = Marshal.AllocHGlobal((int)needed);
            try
            {
                if (!EnumDependentServicesW(service, SERVICE_ACTIVE, buffer, needed, out _, out uint count))
                    return names;
                int size = Marshal.SizeOf<ENUM_SERVICE_STATUS>();
                for (int i = 0; i < count; i++)
                {
                    var entry = Marshal.PtrToStructure<ENUM_SERVICE_STATUS>(IntPtr.Add(buffer, i * size));
                    string name = Marshal.PtrToStringUni(entry.lpServiceName);
                    if (!string.IsNullOrEmpty(name)) names.Add(name);
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
            return names;
        }

        private static bool WaitForServiceState(IntPtr service, uint desired, int timeoutMs, Func<bool> giveUp)
        {
            long deadline = Environment.TickCount64 + timeoutMs;
            while (true)
            {
                var status = new SERVICE_STATUS_PROCESS();
                if (!QueryServiceStatusEx(service, SC_STATUS_PROCESS_INFO, ref status,
                        (uint)Marshal.SizeOf<SERVICE_STATUS_PROCESS>(), out _))
                    return false;
                if (status.dwCurrentState == desired) return true;
                if (Environment.TickCount64 >= deadline || giveUp?.Invoke() == true) return false;
                Thread.Sleep(250);
            }
        }

        // ── The programs holding a removed device ───────────────────────────

        internal const int HolderScanBudgetMs = 8000;
        private const int HolderReadTimeoutMs = 200;
        private const int HolderStuckReadersMax = 3;
        private const uint SPDRP_PHYSICAL_DEVICE_OBJECT_NAME = 0x0E;
        private const int SystemExtendedHandleInformation = 64, ObjectNameInformation = 1;
        private const uint STATUS_INFO_LENGTH_MISMATCH = 0xC0000004;
        private const uint PROCESS_DUP_HANDLE = 0x0040, DUPLICATE_SAME_ACCESS = 0x2;

        // SYSTEM_HANDLE_INFORMATION_EX: NumberOfHandles and Reserved, then
        // SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX entries of Object, UniqueProcessId,
        // HandleValue (pointer-sized), GrantedAccess, CreatorBackTraceIndex,
        // ObjectTypeIndex, HandleAttributes and Reserved. PadForge ships for
        // x64 and ARM64 only, where an entry is 40 bytes and ObjectTypeIndex
        // sits at 30 (the layout read on the Surface, 2026-12-01).
        private const int HandleTableHeaderSize = 16, HandleEntrySize = 40;
        private const int HandleProcessOffset = 8, HandleValueOffset = 16, HandleTypeOffset = 30;

        /// <summary>Whether a handle's object name is a device object no
        /// present device has: \Device\ and an eight-digit hexadecimal
        /// number, the name Windows makes up for a device node's physical
        /// device object, as <paramref name="present"/> lists for every
        /// present node. A handle opened on a device interface carries that
        /// name. On the Surface the handles that kept BthEnum.sys in memory
        /// were named \Device\000085a3, which no present node had.</summary>
        internal static bool IsRemovedDeviceName(string name, ISet<string> present)
        {
            const string prefix = @"\Device\";
            int end = prefix.Length + 8;
            if (name == null || name.Length < end || !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return false;
            for (int i = prefix.Length; i < end; i++)
                if (!Uri.IsHexDigit(name[i])) return false;
            if (name.Length > end && name[end] != '\\') return false;
            return !present.Contains(name.Substring(0, end));
        }

        /// <summary>Names the programs holding a removed device: each
        /// service by its display name, any other program by its file name.
        /// It reads every process's file handles, so it runs only once
        /// Windows' audio services have been restarted and the enumerator
        /// still does not load, and stops at <paramref name="budgetMs"/>. It
        /// changes nothing.</summary>
        private static IReadOnlyList<string> RemovedDeviceHolders(int budgetMs)
        {
            HashSet<string> present = PresentDeviceObjectNames();
            if (present.Count == 0) return Array.Empty<string>();
            EnablePrivilege("SeDebugPrivilege");
            try { return DescribeProcesses(ProcessesHoldingRemovedDevices(present, budgetMs)); }
            finally { EnablePrivilege("SeDebugPrivilege", enable: false); }
        }

        private static HashSet<string> PresentDeviceObjectNames()
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Guid none = Guid.Empty;
            IntPtr set = SetupDiGetClassDevs(ref none, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
            if (set == IntPtr.Zero || set == INVALID_HANDLE) return names;
            try
            {
                var dev = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                for (int i = 0; SetupDiEnumDeviceInfo(set, i, ref dev); i++)
                {
                    string name = GetDeviceStringProperty(set, ref dev, SPDRP_PHYSICAL_DEVICE_OBJECT_NAME);
                    if (!string.IsNullOrEmpty(name)) names.Add(name);
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return names;
        }

        /// <summary>The processes with a file handle on a removed device.
        /// Each handle is copied into PadForge and its name read on a reader
        /// thread, since a name read can wait forever on a handle another
        /// thread has a synchronous call pending on. A reader that does not
        /// answer within <see cref="HolderReadTimeoutMs"/> is left to its
        /// call with its copy, and after <see cref="HolderStuckReadersMax"/>
        /// of those the scan ends with what it has.</summary>
        private static HashSet<int> ProcessesHoldingRemovedDevices(ISet<string> present, int budgetMs)
        {
            var found = new HashSet<int>();
            var clock = Stopwatch.StartNew();
            IntPtr nul = CreateFile("NUL", 0, FILE_SHARE_RW, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (nul == INVALID_HANDLE) return found;
            IntPtr table = IntPtr.Zero;
            var processes = new Dictionary<int, IntPtr>();
            var readers = new List<HandleNameReader>();
            try
            {
                table = ReadHandleTable(out long count);
                if (table == IntPtr.Zero) return found;
                int self = Environment.ProcessId;
                int fileType = -1;
                for (long i = 0; i < count && fileType < 0; i++)
                {
                    IntPtr entry = IntPtr.Add(table, HandleTableHeaderSize + (int)(i * HandleEntrySize));
                    if ((int)Marshal.ReadInt64(entry, HandleProcessOffset) == self
                        && Marshal.ReadInt64(entry, HandleValueOffset) == nul.ToInt64())
                        fileType = (ushort)Marshal.ReadInt16(entry, HandleTypeOffset);
                }
                if (fileType < 0) return found;

                var reader = new HandleNameReader();
                readers.Add(reader);
                int stuck = 0;
                IntPtr me = GetCurrentProcess();
                for (long i = 0; i < count && clock.ElapsedMilliseconds < budgetMs; i++)
                {
                    IntPtr entry = IntPtr.Add(table, HandleTableHeaderSize + (int)(i * HandleEntrySize));
                    if ((ushort)Marshal.ReadInt16(entry, HandleTypeOffset) != fileType) continue;
                    int pid = (int)Marshal.ReadInt64(entry, HandleProcessOffset);
                    if (pid == 0 || pid == 4 || found.Contains(pid)) continue;
                    if (!processes.TryGetValue(pid, out IntPtr process))
                    {
                        process = OpenProcess(PROCESS_DUP_HANDLE, false, pid);
                        processes[pid] = process;
                    }
                    if (process == IntPtr.Zero) continue;
                    var value = new IntPtr(Marshal.ReadInt64(entry, HandleValueOffset));
                    if (!DuplicateHandle(process, value, me, out IntPtr copy, 0, false, DUPLICATE_SAME_ACCESS)) continue;
                    string name = reader.Read(copy, HolderReadTimeoutMs);
                    if (reader.Stuck)
                    {
                        if (++stuck > HolderStuckReadersMax) break;
                        reader = new HandleNameReader();
                        readers.Add(reader);
                        continue;
                    }
                    if (IsRemovedDeviceName(name, present)) found.Add(pid);
                }
            }
            finally
            {
                foreach (HandleNameReader r in readers) r.Quit();
                foreach (IntPtr process in processes.Values)
                    if (process != IntPtr.Zero) CloseHandle(process);
                if (table != IntPtr.Zero) Marshal.FreeHGlobal(table);
                CloseHandle(nul);
            }
            return found;
        }

        private static IntPtr ReadHandleTable(out long count)
        {
            count = 0;
            int size = 16 << 20;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                IntPtr buffer = Marshal.AllocHGlobal(size);
                uint status = NtQuerySystemInformation(SystemExtendedHandleInformation, buffer, size, out int needed);
                if (status == 0)
                {
                    count = Marshal.ReadInt64(buffer);
                    return buffer;
                }
                Marshal.FreeHGlobal(buffer);
                if (status != STATUS_INFO_LENGTH_MISMATCH) return IntPtr.Zero;
                size = Math.Max(size * 2, needed + (1 << 20));
            }
            return IntPtr.Zero;
        }

        /// <summary>Reads one handle's object name at a time on its own
        /// thread, and closes the handle once read.</summary>
        private sealed class HandleNameReader
        {
            private const int NameBufferSize = 4096;
            private readonly AutoResetEvent _go = new(false);
            private readonly AutoResetEvent _done = new(false);
            private IntPtr _handle;
            private string _name;
            private volatile bool _quit;

            internal bool Stuck { get; private set; }

            internal HandleNameReader()
            {
                new Thread(Run) { IsBackground = true, Name = "PadForge removed-device handle reader" }.Start();
            }

            internal string Read(IntPtr handle, int timeoutMs)
            {
                _handle = handle;
                _name = null;
                _go.Set();
                if (_done.WaitOne(timeoutMs)) return _name;
                Stuck = true;
                return null;
            }

            internal void Quit()
            {
                _quit = true;
                _go.Set();
            }

            private void Run()
            {
                IntPtr buffer = Marshal.AllocHGlobal(NameBufferSize);
                try
                {
                    while (true)
                    {
                        _go.WaitOne();
                        if (_quit) return;
                        string name = null;
                        if (NtQueryObject(_handle, ObjectNameInformation, buffer, NameBufferSize, out _) == 0)
                        {
                            // UNICODE_STRING: Length, MaximumLength, then the
                            // pointer-aligned Buffer.
                            int length = (ushort)Marshal.ReadInt16(buffer);
                            IntPtr text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
                            if (length > 0 && text != IntPtr.Zero) name = Marshal.PtrToStringUni(text, length / 2);
                        }
                        CloseHandle(_handle);
                        _name = name;
                        _done.Set();
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                    _go.Dispose();
                    _done.Dispose();
                }
            }
        }

        /// <summary>Each service by its display name, any other program by
        /// its file name, in process order.</summary>
        private static IReadOnlyList<string> DescribeProcesses(IEnumerable<int> processIds)
        {
            Dictionary<int, List<string>> services = ServiceDisplayNamesByProcess();
            var names = new List<string>();
            foreach (int pid in processIds.OrderBy(p => p))
            {
                if (services.TryGetValue(pid, out List<string> hosted))
                {
                    names.AddRange(hosted);
                    continue;
                }
                try
                {
                    using var process = Process.GetProcessById(pid);
                    names.Add(process.ProcessName + ".exe");
                }
                catch (ArgumentException) { /* It has ended, and holds nothing now. */ }
                catch (InvalidOperationException) { }
            }
            return names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static Dictionary<int, List<string>> ServiceDisplayNamesByProcess()
        {
            var map = new Dictionary<int, List<string>>();
            IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT | SC_MANAGER_ENUMERATE_SERVICE);
            if (scm == IntPtr.Zero) return map;
            try
            {
                uint resume = 0;
                EnumServicesStatusExW(scm, SC_ENUM_PROCESS_INFO, SERVICE_WIN32, SERVICE_ACTIVE,
                    IntPtr.Zero, 0, out uint needed, out _, ref resume, null);
                if (needed == 0) return map;
                uint size = needed + 4096;
                IntPtr buffer = Marshal.AllocHGlobal((int)size);
                try
                {
                    resume = 0;
                    if (!EnumServicesStatusExW(scm, SC_ENUM_PROCESS_INFO, SERVICE_WIN32, SERVICE_ACTIVE,
                            buffer, size, out _, out uint count, ref resume, null)
                        && Marshal.GetLastWin32Error() != ERROR_MORE_DATA)
                        return map;
                    int stride = Marshal.SizeOf<ENUM_SERVICE_STATUS_PROCESS>();
                    for (int i = 0; i < count; i++)
                    {
                        var entry = Marshal.PtrToStructure<ENUM_SERVICE_STATUS_PROCESS>(IntPtr.Add(buffer, i * stride));
                        int pid = (int)entry.ServiceStatusProcess.dwProcessId;
                        string display = Marshal.PtrToStringUni(entry.lpDisplayName);
                        if (pid == 0 || string.IsNullOrEmpty(display)) continue;
                        if (!map.TryGetValue(pid, out List<string> list)) map[pid] = list = new List<string>();
                        list.Add(display);
                    }
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            finally { CloseServiceHandle(scm); }
            return map;
        }

        // ── Native ─────────────────────────────────────────────────────────

        [StructLayout(LayoutKind.Sequential)]
        private struct SERVICE_STATUS
        {
            public uint dwServiceType, dwCurrentState, dwControlsAccepted, dwWin32ExitCode,
                dwServiceSpecificExitCode, dwCheckPoint, dwWaitHint;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SERVICE_STATUS_PROCESS
        {
            public uint dwServiceType, dwCurrentState, dwControlsAccepted, dwWin32ExitCode,
                dwServiceSpecificExitCode, dwCheckPoint, dwWaitHint, dwProcessId, dwServiceFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ENUM_SERVICE_STATUS
        {
            public IntPtr lpServiceName, lpDisplayName;
            public SERVICE_STATUS ServiceStatus;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ENUM_SERVICE_STATUS_PROCESS
        {
            public IntPtr lpServiceName, lpDisplayName;
            public SERVICE_STATUS_PROCESS ServiceStatusProcess;
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool ControlService(IntPtr service, uint control, ref SERVICE_STATUS status);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool QueryServiceStatusEx(IntPtr service, int infoLevel, ref SERVICE_STATUS_PROCESS status,
            uint bufSize, out uint bytesNeeded);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool StartServiceW(IntPtr service, uint numArgs, IntPtr args);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool EnumDependentServicesW(IntPtr service, uint serviceState, IntPtr services,
            uint bufSize, out uint bytesNeeded, out uint servicesReturned);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool EnumServicesStatusExW(IntPtr scm, int infoLevel, uint serviceType, uint serviceState,
            IntPtr services, uint bufSize, out uint bytesNeeded, out uint servicesReturned, ref uint resumeHandle,
            string groupName);

        [DllImport("ntdll.dll")]
        private static extern uint NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returned);

        [DllImport("ntdll.dll")]
        private static extern uint NtQueryObject(IntPtr handle, int infoClass, IntPtr buffer, int length, out int returned);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DuplicateHandle(IntPtr sourceProcess, IntPtr sourceHandle, IntPtr targetProcess,
            out IntPtr targetHandle, uint access, bool inheritHandle, uint options);
    }
}
