using PadForge.Resources.Strings;
using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace PadForge.Services
{
    /// <summary>
    /// In-app Bluetooth pairing for the Sony DualShock 3 (SIXAXIS, VID 054C PID 0268),
    /// the DS3 counterpart to <see cref="WiiPairingService"/> (issue #116). The DS3
    /// cannot be paired through Windows' "Add a device" dialog: it connects device-
    /// initiated on the reserved L2CAP HID PSMs the inbox stack refuses, which is why
    /// the BthPS3 filter driver exists. So pairing is a guided USB ceremony:
    ///
    ///   1. The pad is docked over USB and its interface bound to inbox WinUSB (its
    ///      magic reports 0xF2/0xF5 are absent from the HID descriptor, so HidUsb can't
    ///      send them; WinUSB sends the raw control transfers the firmware answers).
    ///   2. Sixpair: the PC's Bluetooth radio address is written into the pad
    ///      (SET_REPORT FEATURE 0xF5) so it pages THIS radio on PS-press.
    ///   3. A Name record is written into the radio's device list (BthPS3 identifies the
    ///      pad by name), AND a synthetic link key is written under Keys\&lt;radiomac&gt;
    ///      so bthport treats the pad as a remembered device and serves that Name to
    ///      BthPS3 on every connect. The clone reports a BLANK name over the air, so
    ///      without the remembered anchor bthport's live name request overwrites the
    ///      seeded Name and the minimal record is pruned on radio re-enumeration.
    ///   4. The radio is cycled so BthPS3/BthPS3PSM pick the record up.
    ///
    /// Then the user unplugs the pad and presses PS; <see cref="Common.Input.Ds3DirectService"/>
    /// opens the resulting BthPS3 raw PDO and streams it through SDL. All steps run from
    /// the always-elevated app: Administrators have FullControl of the BTHPORT device
    /// list; the Keys subtree is SYSTEM-ACL'd, so the link-key write goes through
    /// REG_OPTION_BACKUP_RESTORE after enabling the token's backup/restore privileges.
    /// </summary>
    public sealed class Ds3PairingService
    {
        public const ushort DS3_VID = 0x054C;
        public const ushort DS3_PID = 0x0268;

        // PS Move family (#277). The BT PDO's category PIDs come from BthPS3.h
        // (BTHPS3_MOTION_PID 0x03D5, BTHPS3_NAVIGATION_PID 0x042F); the ZCM2
        // (PS4-era) Move enumerates on USB as 0x0C5E (psmove_private.h:58) but
        // is remembered under the MOTION category like the ZCM1.
        public const ushort MOVE_PID = 0x03D5;
        public const ushort MOVE_ZCM2_USB_PID = 0x0C5E;
        public const ushort NAV_PID = 0x042F;

        private readonly Action<string> _log;
        private readonly Action<string> _step;

        /// <summary>The narration, in English with its addresses, paths and
        /// error codes, goes to the diagnostics log and to
        /// <paramref name="log"/>. The steps a person watches go to
        /// <paramref name="step"/>, each a line of the string table, so the
        /// pairing dialog shows them in the UI's language.</summary>
        public Ds3PairingService(Action<string> log = null, Action<string> step = null)
        {
            _log = msg => { LogLine(msg); log?.Invoke(msg); };
            _step = line => { LogLine("step: " + line); step?.Invoke(line); };
        }

        /// <summary>The line the pairing dialog shows for an exception the
        /// ceremony threw, by its kind, with the exception's own text kept
        /// for the diagnostics log.</summary>
        internal static string FaultLine(Exception ex)
        {
            LogLine("ceremony threw " + ex.GetType().Name + ": " + ex.Message);
            var s = Strings.Instance;
            return ex switch
            {
                UnauthorizedAccessException or System.Security.SecurityException => s.Ds3Pair_FaultAccess,
                System.IO.IOException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException => s.Ds3Pair_FaultDevice,
                _ => s.Ds3Pair_FaultOther,
            };
        }

        /// <summary>The line for a Bluetooth enumerator Windows cannot load
        /// (Ds3DriverInstaller.EnumeratorHeld), with the programs that hold it
        /// when they were found. The pairing dialog and the message line show
        /// it.</summary>
        internal static string BluetoothHeldText(string heldBy) => string.IsNullOrEmpty(heldBy)
            ? Strings.Instance.Ds3Pair_BluetoothHeldUnnamed
            : string.Format(Strings.Instance.Ds3Pair_BluetoothHeld, heldBy);

        // Serialize pairing and unpairing sequences that cycle the radio.
        // This gate is part of the mitigation added after the July 9 crash.
        // The dump does not establish the allocation/free sequence.
        private static readonly object _radioGate = new();

        /// <summary>Pairing narration goes to the in-memory diagnostics
        /// ring (crash context) and to the dialog via the injected
        /// callback. PadForge writes no pairing log file.</summary>
        private static void LogLine(string message)
            => PadForge.Engine.SdlDiagLog.WriteLine("DS3PAIR " + message);

        /// <summary>True when at least one DualShock 3 is currently paired (a
        /// BTHPORT device record with the DS3 VID/PID that PadForge wrote at
        /// pair time). Read-only registry scan, no radio contact, safe to call
        /// from any thread. Mirrors <see cref="UnpairAllDs3"/>'s enumeration.
        /// The crash-safety policy uses this to decide whether BthPS3 PSM
        /// patching should be armed.</summary>
        public static bool AnyDs3Paired()
        {
            try
            {
                using var root = Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Services\BTHPORT\Parameters\Devices");
                if (root == null) return false;
                foreach (string mac in root.GetSubKeyNames())
                {
                    try
                    {
                        using var sub = root.OpenSubKey(mac);
                        if (sub?.GetValue("VID") is int vid && sub.GetValue("PID") is int pid
                            && vid == DS3_VID && pid == DS3_PID)
                            return true;
                    }
                    catch { /* skip records we can't read */ }
                }
            }
            catch { /* absent hive / access error => treat as none paired */ }
            return false;
        }

        /// <summary>True when any BthPS3-family device PadForge paired is on
        /// record: DS3, PS Move, or Navigation (#277). The whole family
        /// connects through BthPS3's patched PSMs, so the crash-safety policy
        /// must keep patching armed for any of them.</summary>
        public static bool AnyBthPs3FamilyPaired()
        {
            foreach (string mac in EnumeratePairedFamilyRecords(DS3_PID, MOVE_PID, NAV_PID))
                return true;
            return false;
        }

        /// <summary>BTHPORT device-record MACs whose VID is Sony and whose PID is
        /// in the given set (the records PadForge's ceremonies write).</summary>
        internal static System.Collections.Generic.IEnumerable<string> EnumeratePairedFamilyRecords(params int[] pids)
        {
            var macs = new System.Collections.Generic.List<string>();
            try
            {
                using var root = Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Services\BTHPORT\Parameters\Devices");
                if (root != null)
                {
                    foreach (string mac in root.GetSubKeyNames())
                    {
                        try
                        {
                            using var sub = root.OpenSubKey(mac);
                            if (sub?.GetValue("VID") is int vid && sub.GetValue("PID") is int pid
                                && vid == DS3_VID && Array.IndexOf(pids, pid) >= 0)
                                macs.Add(mac);
                        }
                        catch { /* skip records we can't read */ }
                    }
                }
            }
            catch { /* absent hive / access error => none */ }
            return macs;
        }

        /// <summary>The pure PSM-patch policy (issue #199 crash safety +
        /// the 2026-07-24 DsHidMini coexistence audit). Returns whether
        /// PadForge disables driver auto-arming (AutoEnableFilter=0)
        /// and whether the normal policy requests patching.
        ///
        /// <para>With DsHidMini installed, that stack IS the system's DS3
        /// story and its pads connect only while BthPS3 patching is armed.
        /// Its pads leave NO BTHPORT VID/PID record (nothing in the
        /// Nefarius ecosystem writes one; BthPS3 identifies by remote name,
        /// BusLogic.c), so the AnyDs3Paired probe reads false there and the
        /// old policy disarmed patching at PadForge startup, breaking the
        /// foreign setup persistently (AutoEnableFilter=0 outlived
        /// PadForge). Policy now: never own, always armed, and the caller
        /// repairs any earlier ownership grab.</para>
        ///
        /// <para>Without DsHidMini, PadForge owns arming for paired or known
        /// PS3-family devices. PSM-off reduces exposure to new connections but
        /// does not drain existing channels or callbacks. Issue #204 tracks
        /// the remaining disconnect investigation. Wii scan scopes temporarily
        /// defer this process's enable requests without changing this policy.</para>
        ///
        /// <para>The second argument is "does a DS3 live here", NOT "did
        /// PadForge pair one" (#265). Those differ, and the difference is a
        /// silent breakage: a pad paired outside our ceremony has no BTHPORT
        /// record, so the narrow reading disarms patching on a machine whose
        /// DS3 connects over BthPS3 daily. See Ds3DriverInstaller.MachineHasDs3.
        /// </para></summary>
        /// <remarks>The OR lives HERE, not at the call site. It was in the
        /// caller, where no test could reach it, and a mutation that narrowed
        /// it back to paired-only survived the suite untouched. A decision the
        /// tests cannot observe is a decision nothing is guarding.</remarks>
        internal static (bool TakeOwnership, bool Patching) PsmPatchPolicy(
            bool dsHidMiniInstalled, bool anyDs3Paired, bool machineHasDs3Node)
            => dsHidMiniInstalled ? (false, true) : (true, anyDs3Paired || machineHasDs3Node);

        /// <summary>Drives BthPS3 PSM patching to the policy state (see
        /// <see cref="PsmPatchPolicy"/>). No-op when BthPS3 isn't installed.
        /// Idempotent; the IOCTL toggle contacts no radio and needs no
        /// <see cref="_radioGate"/>. Returns false when the policy wanted
        /// patching armed and it is NOT (zero radios armed, or the reconcile
        /// threw): in that state the pad will be refused over Bluetooth, and
        /// the pairing ceremony must fail honestly rather than report a
        /// success that can only flash. Callers reconciling opportunistically
        /// may ignore the return; the ceremony's post-cycle arm must not.</summary>
        public static bool ReconcilePsmPatchForCrashSafety(string reason)
        {
            try
            {
                if (!Ds3DriverInstaller.IsBthPs3Installed()) return true;
                var (dshm, paired, hasNode) = ReadPsmPolicyInputs();
                var (takeOwnership, wantPatching) = PsmPatchPolicy(dshm, paired, hasNode);
                if (takeOwnership)
                    Ds3DriverInstaller.EnsurePadForgeOwnsPsmPatch();
                else
                    Ds3DriverInstaller.RestoreBthPs3AutoArm();
                LogLine($"PSM patch reconcile ({reason}): dshidmini={dshm} "
                        + $"paired={paired} node={hasNode} patching={wantPatching}.");
                // Wait for the filter when ARMING. This reconcile runs right
                // after the ceremony's radio cycle, and the control device is
                // absent while the filter re-attaches, so the arm used to
                // no-op and leave the pad to be refused on the very first
                // pairing of a clean machine. Disarming needs no wait: a
                // filter that is not attached is already not patching.
                var request = Ds3DriverInstaller.RequestPsmPatching(
                    wantPatching, LogLine, wantPatching ? 20000 : 0);
                // A radio paired or attached since the watch began is watched
                // from here on (#602).
                s_patchWatch?.Refresh();
                if (request.Deferred) return false;
                if (wantPatching && request.AppliedRadios == 0)
                {
                    LogLine("WARNING: PSM patching is not armed; the pad will be refused over Bluetooth.");
                    return false;
                }
                return true;
            }
            catch (Exception ex) { LogLine("PSM patch reconcile failed: " + ex.Message); return false; }
        }

        /// <summary>The policy's inputs, read now. "Is there a DS3 here" is
        /// NOT the same question as "did PadForge pair one" (#265). A pad
        /// paired outside our ceremony leaves no BTHPORT record at all,
        /// because BthPS3 identifies by remote name and the pairing lives
        /// inside the controller. Asking only AnyDs3Paired disarms patching on
        /// those machines and the pad silently stops connecting, so the
        /// durable devnode marker counts too.</summary>
        private static (bool DsHidMini, bool Paired, bool HasNode) ReadPsmPolicyInputs()
            => (Ds3DriverInstaller.IsDsHidMiniInstalled(),
                AnyBthPs3FamilyPaired(),
                Ds3DriverInstaller.MachineHasDs3() || Ds3DriverInstaller.MachineHasMoveFamily());

        // ── the grace after BthPS3 refuses a pad (#602) ─────────────────────
        // BthPS3 refuses an incoming HID connection from a pad outside the
        // PlayStation 3 family, a DualShock 4 or a DualSense, and turns
        // patching off on filter instance 0 so the pad's retry reaches
        // Windows' own HID stack (L2CAP.Connect.c:215-279). Its own timer
        // turns patching back on AutoEnableFilterDelay seconds later only
        // while AutoEnableFilter is set, and PadForge clears that value when
        // it owns the patch (EnsurePadForgeOwnsPsmPatch). So after a DualShock
        // 4 or a DualSense connected, a DualShock 3 was refused until PadForge
        // started again. BthPS3's documentation describes the timer as the
        // way the two coexist and says an owner that turns it off controls
        // the filter itself (Driver-Configuration-Utility-Explained.md).
        // PadForge does, with two differences from the driver's timer: the
        // refusal turns patching off on every filter instance, and the grace
        // lasts at least 15 s.

        private static PsmAutoDisableWatch s_patchWatch;
        private static System.Threading.Timer s_rearmTimer;
        private static readonly object s_rearmSync = new();

        /// <summary>Whether a radio's patching, found off, is a refusal
        /// PadForge answers with a grace and then turns back on: only when
        /// PadForge owns the patch, the policy wants it on, and no Wii scan
        /// holds it off. On a DsHidMini machine the driver turns it back on
        /// itself, since AutoEnableFilter is left set there, and a Wii scan's
        /// end reconciles the policy. PadForge's own disable, made because no
        /// PlayStation 3 family pad is here, is not turned back on.</summary>
        internal static bool ShouldRearmPsmPatch(bool patchOff, bool padForgeOwnsPatch,
            bool policyWantsPatching, bool wiiScanHoldsItOff)
            => patchOff && padForgeOwnsPatch && policyWantsPatching && !wiiScanHoldsItOff;

        /// <summary>The grace before patching is turned back on: the driver's
        /// own AutoEnableFilterDelay (Bluetooth.Context.c:298, 10 s by default,
        /// BthPS3.inf installs 10), never under 15 s and never over 60 s. A
        /// DualSense retried 2.6 s to 9.0 s after each of nine refusals on the
        /// owner's PC (System log, 2026-11-27 to 12-01), so 10 s left it one
        /// second, and BthPS3's documentation says to raise the delay when a
        /// pad has trouble connecting. A longer delay set in BthPS3's own tool
        /// is kept.</summary>
        internal static int PsmRearmDelayMs(object configured)
            => Math.Clamp(configured is int seconds ? seconds : 10, 15, 60) * 1000;

        /// <summary>Starts watching the radios' patch state, once, after the
        /// startup upgrade and reconcile. No-op without BthPS3.</summary>
        public static void StartPsmAutoDisableWatch()
        {
            if (!Ds3DriverInstaller.IsBthPs3Installed()) return;
            lock (s_rearmSync)
            {
                if (s_patchWatch != null) return;
                s_patchWatch = PsmAutoDisableWatch.StartForRadios(OnPsmPatchTurnedOff);
            }
        }

        /// <summary>Set when a re-arm failed with no radio present, so the
        /// next radio's arrival runs it again.</summary>
        private static bool s_rearmOwed;

        /// <summary>A Bluetooth radio arrived (#602). The watch reads the
        /// radio list again off the UI thread, so a radio plugged in after
        /// launch is watched for BthPS3's refusals, and a re-arm that failed
        /// with no radio present runs again after the grace. While Windows'
        /// Bluetooth enumerator is held it is checked again too, so once the
        /// program that held it is gone, plugging the adapter in again is
        /// enough.</summary>
        internal static void OnBluetoothRadioArrived()
        {
            if (Ds3DriverInstaller.EnumeratorHeld(out _))
            {
                long arrived = Environment.TickCount64;
                ThreadPool.QueueUserWorkItem(_ => CheckHeldEnumerator(arrived));
            }
            var watch = s_patchWatch;
            if (watch == null) return;
            ThreadPool.QueueUserWorkItem(_ => watch.Refresh());
            bool owed;
            lock (s_rearmSync)
            {
                owed = s_rearmOwed;
                s_rearmOwed = false;
                s_rearmTries = 0;
            }
            if (owed) ScheduleRearm();
        }

        /// <summary>Checks a held enumerator again after a radio arrived. The
        /// arrival can come from a restart of PadForge's own, which holds the
        /// radio gate and ends with a check. That check is not repeated.</summary>
        private static void CheckHeldEnumerator(long arrived)
        {
            lock (_radioGate)
                if (Ds3DriverInstaller.EnumeratorHeldSinceBefore(arrived))
                    Ds3DriverInstaller.CheckEnumeratorOnArrivedRadio(LogLine);
        }

        /// <summary>One re-arm: <paramref name="rearm"/> ends the grace and
        /// reconciles. When it arms no radio and <paramref name="stillOwed"/>
        /// says the refusal's answer is still owed, <paramref name="retry"/>
        /// tries again, so patching left off on every filter instance comes
        /// back on without a pairing ceremony or a restart. It runs on the
        /// timer's thread, so a check or retry that throws is logged and ends
        /// the retries.</summary>
        internal static void RearmPsmPatch(Func<bool> rearm, Func<bool> stillOwed, Action retry)
        {
            if (rearm())
            {
                lock (s_rearmSync) s_rearmTries = 0;
                return;
            }
            try
            {
                if (stillOwed()) retry();
            }
            catch (Exception ex) { LogLine("PSM patch re-arm retry failed: " + ex.Message); }
        }

        /// <summary>The refusal's answer is still owed while PadForge owns the
        /// patch, the policy wants it on and no Wii scan holds it off. Read
        /// only after a failed re-arm.</summary>
        private static bool PsmPatchStillOwed()
        {
            var (dshm, paired, hasNode) = ReadPsmPolicyInputs();
            var (takeOwnership, wantPatching) = PsmPatchPolicy(dshm, paired, hasNode);
            return ShouldRearmPsmPatch(true, takeOwnership, wantPatching, Ds3DriverInstaller.PsmEnablingSuspended);
        }

        /// <summary>How many times a failed re-arm is tried again on the
        /// timer before it waits for a radio's arrival. A reconcile that keeps
        /// failing with a radio present has a PSM control device that does not
        /// come back by itself, and a radio's arrival is what brings it.</summary>
        internal const int PsmRearmTimerRetries = 3;

        /// <summary>Timer retries made since the last re-arm that armed a
        /// radio, the last refusal's grace or the last radio arrival.</summary>
        private static int s_rearmTries;

        /// <summary>Tries the re-arm again after the grace while a radio is
        /// present, at most <see cref="PsmRearmTimerRetries"/> times. With no
        /// radio, or once those are spent, the next radio's arrival does, so
        /// a radio removed for good or a control device that never returns
        /// leaves no timer running. The check runs under the lock the arrival
        /// takes, so an arrival during it is not missed.</summary>
        private static void RetryPsmRearm()
            => RetryPsmRearm(() => Ds3DriverInstaller.PsmRadioKeyPaths().Count > 0, ScheduleRearm);

        internal static void RetryPsmRearm(Func<bool> radioPresent, Action schedule)
        {
            bool owed;
            lock (s_rearmSync)
            {
                owed = s_rearmOwed = s_rearmTries >= PsmRearmTimerRetries || !radioPresent();
                if (!owed) s_rearmTries++;
            }
            if (owed)
            {
                LogLine("PSM patching stays off until a Bluetooth radio arrives.");
                return;
            }
            LogLine("PSM patching did not come back on. Trying again after the grace.");
            schedule();
        }

        private static void ScheduleRearm()
        {
            int delay = PsmRearmDelayMs(ReadAutoEnableFilterDelay());
            lock (s_rearmSync)
            {
                s_rearmTimer ??= new System.Threading.Timer(_ => RearmPsmPatchNow());
                s_rearmTimer.Change(delay, System.Threading.Timeout.Infinite);
            }
        }

        private static void OnPsmPatchTurnedOff(string radioKey)
        {
            var (dshm, paired, hasNode) = ReadPsmPolicyInputs();
            var (takeOwnership, wantPatching) = PsmPatchPolicy(dshm, paired, hasNode);
            if (!ShouldRearmPsmPatch(true, takeOwnership, wantPatching, Ds3DriverInstaller.PsmEnablingSuspended))
                return;
            // Every filter instance off, at once, or the refused pad's retry
            // can meet an instance BthPS3 did not reach and be refused again,
            // endlessly (13 refusals in a row on 2026-12-01). A notice that
            // finds a grace already running is the grace's own disable.
            if (!Ds3DriverInstaller.BeginPsmRefusalGrace(LogLine))
                return;
            int delay = PsmRearmDelayMs(ReadAutoEnableFilterDelay());
            LogLine($"PSM patching turned off on {radioKey} by a request PadForge did not send, "
                    + $"as BthPS3 sends when it refuses a pad. Patching is off on every filter "
                    + $"instance and comes back on in {delay / 1000} s.");
            lock (s_rearmSync)
            {
                s_rearmTries = 0;
                s_rearmTimer ??= new System.Threading.Timer(_ => RearmPsmPatchNow());
                s_rearmTimer.Change(delay, System.Threading.Timeout.Infinite);
            }
        }

        private static void RearmPsmPatchNow()
            => RearmPsmPatch(() =>
            {
                lock (_radioGate)
                {
                    // Ended first: a refusal after the enable starts a grace.
                    Ds3DriverInstaller.EndPsmRefusalGrace();
                    return ReconcilePsmPatchForCrashSafety("auto-disabled");
                }
            }, PsmPatchStillOwed, RetryPsmRearm);

        private static object ReadAutoEnableFilterDelay()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Services\BthPS3\Parameters");
                return key?.GetValue("AutoEnableFilterDelay");
            }
            catch { return null; }
        }

        /// <summary>Launch: replaces an older BthPS3 install with the bundle
        /// while no PlayStation controller is connected over Bluetooth
        /// (<see cref="Ds3DriverInstaller.UpgradeAtStartupIfOlder"/>), under the
        /// radio gate the ceremonies' radio cycles take.</summary>
        public static void UpgradeDriversAtStartup()
        {
            lock (_radioGate) Ds3DriverInstaller.UpgradeAtStartupIfOlder(LogLine);
        }

        public sealed class PairResult
        {
            /// <summary>The pad's own BT MAC (from 0xF2), lowercase hex no separators.</summary>
            public string Ds3Mac { get; set; }
            /// <summary>The radio MAC written into the pad (human/big-endian order).</summary>
            public byte[] RadioMac { get; set; }
            public bool Success { get; set; }
            /// <summary>One of: no-radio, no-ds3-usb, winusb-bind-failed, sixpair-failed,
            /// sixpair-not-committed, identity-inject-failed, install-failed,
            /// driver-untrusted, package-refused, psm-filter-missing, psm-arm-failed,
            /// bluetooth-held, radio-not-restarted, canceled, ok.</summary>
            public string Error { get; set; }
            /// <summary>With bluetooth-held: the programs holding a removed
            /// Bluetooth device, by name, or null when none was found
            /// (Ds3DriverInstaller.ReloadEnumerator).</summary>
            public string HeldBy { get; set; }
        }

        // ── the six-step ceremony ───────────────────────────────────────────────

        /// <summary>
        /// Runs the full USB pairing ceremony. The DS3 must be connected over USB.
        /// Progress is reported through the constructor log callback.
        /// </summary>
        public PairResult RunPairing(CancellationToken ct = default)
        {
            var r = new PairResult();

            // 0. Ensure the driver stack is present (install once). Filled after grounding.
            _step(Strings.Instance.Ds3Pair_Step_Drivers);
            if (!EnumeratorLoaded(r)) return r;
            if (!EnsureBthPs3Installed())
            {
                _log("BthPS3 driver install failed.");
                if (!EnumeratorHeldAfterRestart(r)) r.Error = "install-failed";
                return r;
            }

            // Release the runtime reader for the whole ceremony: it may be streaming the
            // pad over USB (WinUSB) or BT, and pairing needs exclusive WinUSB access for
            // the 0xF2/0xF5 magic reports. AllowReconnect in the finally re-arms it.
            PadForge.Common.Input.Ds3DirectService.SuppressAndRelease();
            System.Threading.Thread.Sleep(300);   // let the reader release the WinUSB handle
            try
            {
                return RunPairingCore(r, ct);
            }
            finally
            {
                PadForge.Common.Input.Ds3DirectService.AllowReconnect();
                // Reconcile after every outcome using the current paired
                // records, durable PS3-family nodes, and DsHidMini policy.
                ReconcilePsmPatchForCrashSafety("ds3-pair-end");
            }
        }

        /// <summary>The pairing error for a failed WinUSB bind, from the
        /// installer's <see cref="Ds3DriverInstaller.LastWinUsbFailure"/>,
        /// or null when the pad was not found on the cable.</summary>
        internal static string DriverFailure(string why, bool packageRefused)
        {
            if (why != "sign-failed" && why != "driver-untrusted") return null;
            // A refused package sends the pad to Windows' own WinUSB, and the
            // installer reports that bind's failure as driver-untrusted too.
            // The certificate is trusted on such a PC: the refusal is its
            // Code Integrity policy.
            return why == "driver-untrusted" && packageRefused ? "package-refused" : "driver-untrusted";
        }

        private PairResult RunPairingCore(PairResult r, CancellationToken ct)
        {
            // 1. Read this PC's Bluetooth radio address (the pairing target).
            _step(Strings.Instance.Ds3Pair_Step_Radio);
            byte[] radio = ReadRadioMac();
            if (radio == null) { _log("No Bluetooth radio found."); r.Error = "no-radio"; return r; }
            r.RadioMac = radio;
            _log($"Bluetooth radio: {Hex(radio, ':')}");

            // 2. Ensure the docked DS3 is bound to WinUSB so we can send its magic reports.
            //    Distinguish "no pad plugged in" from "Windows will not accept
            //    our driver package": the second is not something plugging the
            //    cable in fixes, and telling the user to check the cable sent
            //    discussion #283 chasing the wrong thing.
            _step(Strings.Instance.Ds3Pair_Step_Usb);
            if (!EnsureWinUsbBound(ct))
            {
                // The installer reports WHICH step failed. Asking
                // IsWinUsbPackageTrusted here instead blamed the certificate
                // for a missing signing tool or a rejected INF just as
                // readily, and a wrong cause is what left #283 with nothing
                // to act on.
                string refused = DriverFailure(Ds3DriverInstaller.LastWinUsbFailure, Ds3DriverInstaller.PackageRefused);
                if (refused != null)
                {
                    _log("Windows will not install PadForge's USB driver for the DS3. "
                         + "The diagnostics log records which step failed.");
                    r.Error = refused;
                    return r;
                }
                _log("Could not bind the DS3 to WinUSB. Is it connected by USB cable?");
                r.Error = "winusb-bind-failed";
                return r;
            }

            // The dialog cancels its token when the user closes it mid-ceremony. Bail
            // before touching the pad or the radio so nothing runs headless after the
            // window is gone (the radio cycle in particular drops every BT device).
            if (ct.IsCancellationRequested) { r.Error = "canceled"; return r; }

            string path = FindWinUsbDs3();
            if (path == null) { _log("DS3 not found on USB."); r.Error = "no-ds3-usb"; return r; }
            _log($"DS3 WinUSB interface: {path}");

            // WinUsb_Initialize requires the device handle opened FILE_FLAG_OVERLAPPED
            // (WinUSB contract; proven prototype ds3winusb Program.cs:153).
            IntPtr dev = CreateFile(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_RW, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            if (dev == INVALID_HANDLE) { _log($"Opening the DS3 failed (err={Marshal.GetLastWin32Error()})."); r.Error = "no-ds3-usb"; return r; }
            try
            {
                if (!WinUsb_Initialize(dev, out IntPtr ifh))
                { _log($"WinUsb_Initialize failed (err={Marshal.GetLastWin32Error()})."); r.Error = "no-ds3-usb"; return r; }
                try
                {
                    // 3. Read the pad's own MAC (0xF2 bytes 4-9) - the registry key name.
                    byte[] f2 = new byte[17];
                    if (!GetFeature(ifh, 0xF2, f2))
                    {
                        string reportFault = LastTransferFault;
                        // Split the failure at the transfer layer before
                        // giving up: a standard descriptor read through the
                        // SAME handle separates "the pad refuses the class
                        // request" from "this handle reaches nothing". A
                        // stale interface path opens and initializes but
                        // dies exactly here with ERROR_GEN_FAILURE (#285).
                        var dd = new byte[18];
                        bool ddOk = WinUsb_GetDescriptor(ifh, 0x01, 0, 0, dd, (uint)dd.Length, out uint ddLen);
                        _log(ddOk && ddLen >= 12
                            ? $"GET_REPORT 0xF2 failed ({reportFault}); descriptor reads OK "
                              + $"(VID={dd[9]:X2}{dd[8]:X2} PID={dd[11]:X2}{dd[10]:X2}): the pad is refusing the request."
                            : $"GET_REPORT 0xF2 failed ({reportFault}) and the descriptor read failed too "
                              + $"(err={(ddOk ? 0 : Marshal.GetLastWin32Error())}): this WinUSB handle reaches no live pad.");
                        System.Threading.Thread.Sleep(300);
                        if (!GetFeature(ifh, 0xF2, f2))
                        { _log($"Reading the DS3 MAC failed ({LastTransferFault})."); r.Error = "sixpair-failed"; return r; }
                        _log("GET_REPORT 0xF2 succeeded on retry.");
                    }
                    byte[] ds3mac = new byte[6];
                    Array.Copy(f2, 4, ds3mac, 0, 6);
                    r.Ds3Mac = Hex(ds3mac, null).ToLowerInvariant();
                    _log($"DS3 address: {Hex(ds3mac, ':')}");
                    StampLinkAddress(DS3_VID, DS3_PID, r.Ds3Mac);

                    // 4. Sixpair: write the radio MAC into the pad (SET_REPORT FEATURE 0xF5).
                    _step(Strings.Instance.Ds3Pair_Step_Write);
                    //    Both proven references read 0xF5 before writing it (ds3winusb
                    //    Program.cs:182, DsHidMini reads HostAddress in device init), so
                    //    do the same read-before-write, then read back to confirm the
                    //    firmware actually committed the master (a returned-true control
                    //    transfer is not proof the pad stored it).
                    byte[] before = new byte[8];
                    bool f5Readable = GetFeature(ifh, 0xF5, before);
                    if (f5Readable)
                        _log($"Master before sixpair: {Hex(before[2..8], ':')}");

                    byte[] set = new byte[8];
                    set[0] = 0x01; set[1] = 0x00;
                    Array.Copy(radio, 0, set, 2, 6);
                    if (!SetFeature(ifh, 0xF5, set)) { _log($"Sixpair write failed ({LastTransferFault})."); r.Error = "sixpair-failed"; return r; }

                    byte[] after = new byte[8];
                    if (GetFeature(ifh, 0xF5, after))
                    {
                        byte[] got = after[2..8];
                        _log($"Master after sixpair: {Hex(got, ':')}");
                        if (!got.AsSpan().SequenceEqual(radio))
                        {
                            _log($"WARNING: pad did not store the radio address (wanted {Hex(radio, ':')}).");
                            r.Error = "sixpair-not-committed"; return r;
                        }
                        _log("Sixpair written and confirmed.");
                    }
                    else if (f5Readable)
                    {
                        // The pad answered this exact read moments ago, so a
                        // failure now means it left the bus mid-ceremony, not
                        // that it refuses the report. The write's completion
                        // alone is not commit proof (the read-back exists
                        // because of that premise), so registering the pairing
                        // and reporting success here would hand the user a pad
                        // that may still target its old master.
                        _log($"Sixpair read-back failed after the write ({LastTransferFault}): "
                             + "the pad was disconnected during pairing. Plug it back in and pair again.");
                        r.Error = "sixpair-not-committed"; return r;
                    }
                    else
                    {
                        // This pad never answered a 0xF5 read (some clones
                        // refuse the GET while accepting the SET). Keep the
                        // long-standing tolerant behavior, but say what was
                        // actually proven.
                        _log("Sixpair written (this pad does not answer the 0xF5 read-back).");
                    }
                }
                finally { WinUsb_Free(ifh); }
            }
            finally { CloseHandle(dev); }

            // 5. Write the full REMEMBERED-device record: Name into Devices\<mac>, owner
            // set to SYSTEM (else bthport prunes the record on radio re-enumeration), and
            // a synthetic link key under Keys\<radio> so the pad is flagged
            // remembered+authenticated and its stored Name is served to BthPS3 on every
            // connect instead of the clone's blank over-air name. Hardware-confirmed
            // 2026-07-09 (rem=16, identified as SIXAXIS, survives cycles, no security block).
            if (ct.IsCancellationRequested) { r.Error = "canceled"; return r; }

            // Steps 5-6 touch the radio: serialize against any concurrent unpair so
            // two cycles can't overlap. The pad is on USB here (no live BthPS3 link),
            // so the cycle disconnects nothing.
            _step(Strings.Instance.Ds3Pair_Step_Register);
            bool restarted;
            lock (_radioGate)
            {
                if (!Ds3DriverInstaller.WriteRememberedDeviceRecord(radio, r.Ds3Mac, _log))
                { _log("Registering the pad failed."); r.Error = "identity-inject-failed"; return r; }
                _log("Pad registered with the Bluetooth stack.");

                // 6. Cycle the radio so the drivers pick up the new record.
                _step(Strings.Instance.Ds3Pair_Step_Restart);
                restarted = CycleRadio();
            }
            if (EnumeratorHeldAfterRestart(r)) return r;
            if (RestartRefused(r, restarted)) return r;

            // 7. The cycle just detached the filter. Do not tell the user to
            // press PS until it is back AND patching is armed on it, because
            // in that window nothing rewrites the pad's reserved PSM and the
            // inbox HID stack refuses the connection: the pad then flashes
            // forever and the only recovery the user finds is deleting the
            // record and running the whole ceremony again.
            //
            // CycleRadio now sits out the fast-cycle teardown horizon before
            // returning, so this wait probes the POST-cycle filter instance,
            // never the dying one it used to pass against (bench 2026-08-07:
            // that false positive armed a corpse and the pad flashed after a
            // "successful" ceremony).
            if (!Ds3DriverInstaller.WaitForPsmControlDevice(20000))
            {
                // Post-horizon absence means the filter genuinely did not
                // re-attach to the recycled radio (the arcade MediaTek
                // showed this state). The pairing itself is already written,
                // so a radio toggle or a retry finishes the job; failing
                // honestly beats reporting success into a pad that can only
                // flash. NOTE the probe layer: this check runs elevated
                // (the app always is). An UNELEVATED open of this control
                // device returns FILE_NOT_FOUND, not ACCESS_DENIED, and
                // that lie once built a whole false reboot-required theory
                // on the bench (2026-08-07).
                _log("The Bluetooth PSM filter did not return after the radio "
                     + "cycle. Toggle Bluetooth off and on (or click Pair again); "
                     + "the pairing itself is already written.");
                ReconcilePsmPatchForCrashSafety("ds3-pair-filter-missing");
                r.Error = "psm-filter-missing";
                return r;
            }
            if (!ReconcilePsmPatchForCrashSafety("ds3-pair-armed"))
            {
                // The filter's control device is back (the wait above proved
                // that) but arming the patch on it failed, which is the same
                // user-visible outcome as the filter never returning: the pad's
                // connection is refused and it can only flash. Same honest exit
                // and same recovery as the sibling branch; the pairing itself
                // is already written.
                _log("The Bluetooth PSM filter came back but could not be "
                     + "armed. Toggle Bluetooth off and on (or click Pair "
                     + "again); the pairing itself is already written.");
                r.Error = "psm-arm-failed";
                return r;
            }

            _log("Bluetooth radio cycled. Unplug the DS3 and press the PS button.");

            // Baseline the BthPS3 child state at the moment the ceremony
            // hands off. Every step above reports success and the pad can
            // still flash forever afterwards (#285), and nothing we log
            // distinguishes "the connection never reached BthPS3" from
            // "BthPS3 built a child PnP could not start". Comparing this
            // line against the same probe after a connection attempt is
            // what separates them.
            //
            // DIAG ring ONLY (LogLine), never the dialog narration: at
            // this instant the pad has not attempted a connection yet, so
            // "NONE present" is the EXPECTED baseline, and surfacing it in
            // the Pair dialog read as an error to the user (owner report
            // 2026-08-08, screenshot).
            Ds3DriverInstaller.LogBthPs3ChildState(LogLine);

            // The binding probe, because the install gate cannot see this: a
            // present service node with no driver bound means BthPS3's L2CAP
            // server never registered and the radio will drop every page the
            // pad sends. That state passed every earlier check for nine days
            // (#285) and only a reinstall that rebound the node ended it.
            int binding = Ds3DriverInstaller.ProbeBthPs3ServiceBinding(out string bindDetail);
            LogLine(binding == 1
                ? $"BthPS3 service binding: BOUND ({bindDetail})."
                : binding == 0
                ? $"BthPS3 service binding: NOT BOUND ({bindDetail}). Incoming connections "
                  + "cannot reach BthPS3 in this state. Reinstalling the DS3 Bluetooth "
                  + "support (or BthPS3 itself) rebinds it."
                // -1 is an UNMEASURED state, not an unbound one: the radio
                // cycle just above re-enumerates BTHENUM, and a transiently
                // absent node (or a failed probe) must not prescribe a
                // reinstall it has not earned. The 90 s watch re-probes.
                : $"BthPS3 service binding: UNKNOWN ({bindDetail}). The probe could not "
                  + "see the service node just now; the 90 s watch re-checks before any "
                  + "verdict leans on it.");

            // The comparison probe the baseline above promises. Without it the
            // DIAG ring goes silent at the exact moment the answer lives: the
            // 2026-08-10 report (#285, r3102) shows a fully green ceremony,
            // then the user unplugs, presses PS, the pad flashes for a minute,
            // and the log records nothing at all. This watcher gives that
            // window a voice. Child appears: log when and in what state.
            // Ninety seconds of nothing: log THAT, which is itself the
            // verdict (the connection never reached BthPS3, so with sixpair
            // confirmed and the PSM filter armed, the radio is the suspect).
            StartBthPs3ChildWatch(r.Ds3Mac);

            r.Success = true;
            r.Error = "ok";
            return r;
        }

        private static System.Threading.CancellationTokenSource _childWatchCts;

        /// <summary>Watches for a BthPS3 bus child for 90 s after a pairing
        /// ceremony, DIAG-ring only. A re-pair restarts the window. Polls the
        /// silent probe every 3 s and logs transitions, never the polls.</summary>
        private static void StartBthPs3ChildWatch(string ds3Mac)
        {
            var next = new System.Threading.CancellationTokenSource();
            var prev = System.Threading.Interlocked.Exchange(ref _childWatchCts, next);
            try { prev?.Cancel(); prev?.Dispose(); } catch { }

            var token = next.Token;
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                // The funnel has four stations, and the old watcher saw only
                // the last, so "nothing arrived" could not say WHERE it
                // stopped (#285: BthPS3 worked on the same MediaTek radio
                // under DsHidMini, so blaming the radio was premature). Each
                // poll now reads the whole funnel and logs transitions:
                //   1. filter armed?      (GET ioctl, live state)
                //   2. radio saw the pad? (bthport device record for its MAC)
                //   3. inbox HID stole it? (BTHENUM DS3 child = disarmed filter)
                //   4. BthPS3 child?      (the success signal)
                bool recordAtStart = Ds3DriverInstaller.BthportDeviceRecordExists(ds3Mac);
                bool loggedRecord = false, loggedInbox = false, loggedDisarm = false;
                try
                {
                    while (sw.ElapsedMilliseconds < 90_000)
                    {
                        try { await System.Threading.Tasks.Task.Delay(3000, token); }
                        catch (System.Threading.Tasks.TaskCanceledException) { return; }
                        if (token.IsCancellationRequested) return;

                        // Station 1: the filter's LIVE armed state. If it lost
                        // arming since the ceremony (radio re-enumeration under
                        // AutoEnableFilter=0 is the known mechanism), say so
                        // and re-arm on the spot.
                        if (!loggedDisarm
                            && Ds3DriverInstaller.TryGetPsmPatchState(out int radios, out int armed)
                            && radios > 0 && armed == 0)
                        {
                            var request = Ds3DriverInstaller.RequestPsmPatching(true, LogLine, 5000);
                            if (!request.Deferred)
                            {
                                loggedDisarm = request.AppliedRadios > 0;
                                LogLine($"PSM filter was disarmed {sw.Elapsed.TotalSeconds:0}s after the ceremony "
                                    + $"({radios} radio(s), 0 armed). Enable requests accepted by "
                                    + $"{request.AppliedRadios} radio(s).");
                            }
                        }

                        // Station 2: did the pad's page reach the radio at all?
                        if (!loggedRecord && !recordAtStart
                            && Ds3DriverInstaller.BthportDeviceRecordExists(ds3Mac))
                        {
                            loggedRecord = true;
                            LogLine($"BTHPORT device record for the pad appeared {sw.Elapsed.TotalSeconds:0}s "
                                + "after the ceremony: the radio ACCEPTED the pad's connection at the "
                                + "HCI level. Whatever fails is past the radio.");
                        }

                        // Station 3: the inbox HID stack claiming the pad means
                        // the connection arrived UNPATCHED.
                        if (!loggedInbox
                            && Ds3DriverInstaller.TryProbeInboxDs3HidChild(out string inboxId) && inboxId != null)
                        {
                            loggedInbox = true;
                            LogLine($"INBOX Bluetooth HID child for the DS3 appeared {sw.Elapsed.TotalSeconds:0}s "
                                + $"after the ceremony [{inboxId}]. The connection ARRIVED but the PSM "
                                + "filter did not patch it, so the inbox stack claimed the pad. This is "
                                + "a filter-arming failure, not a radio refusal.");
                        }

                        // Station 4: success.
                        if (!Ds3DriverInstaller.TryProbeBthPs3Children(out int children, out bool activeIface, out string detail))
                            continue; // probe hiccup; the next poll answers

                        if (children > 0)
                        {
                            // No raw interface has two readings, split by who owns
                            // DS3s on this machine. With DsHidMini installed it
                            // BINDS the child as its function driver, so the raw
                            // interface never appears and that is the SUCCESS
                            // state of the deferral policy, not a PnP failure
                            // (#285: a fresh DsHidMini install reported problem=21
                            // here mid-bind and the old text called it broken).
                            string caught;
                            if (activeIface)
                                caught = $"BthPS3 child appeared {sw.Elapsed.TotalSeconds:0}s after the ceremony, raw interface ACTIVE. The Bluetooth connection reached BthPS3 and the pad is readable.";
                            else if (Ds3DriverInstaller.IsDsHidMiniInstalled())
                                caught = $"BthPS3 child appeared {sw.Elapsed.TotalSeconds:0}s after the ceremony and the DsHidMini package is installed, so DsHidMini is expected to own the pad from here (the child state in the bracket is the ground truth) [{detail}]. "
                                    + "The connection reached BthPS3. PadForge consumes the pad through DsHidMini only in its SXS (SixaxisCompatible) HID mode; a fresh DsHidMini install defaults to XInput mode.";
                            else
                                caught = $"BthPS3 child appeared {sw.Elapsed.TotalSeconds:0}s after the ceremony but the raw interface is NOT active [{detail}]. BthPS3 accepted the connection and PnP could not start the child (19 = stale registry config, 28 = no matching INF).";
                            LogLine(caught);
                            if (!activeIface)
                            {
                                // Self-heal the stale-devnode case (#285): after a
                                // DsHidMini uninstall the child keeps the removed
                                // driver's configuration and can never start raw.
                                // Remove it; the pad's next page re-creates it
                                // fresh, and fresh means raw.
                                int removedStale = Ds3DriverInstaller.RemoveStaleBthPs3Children(LogLine);
                                if (removedStale > 0)
                                    LogLine("Stale BthPS3 child removed. Press the PS button again: the "
                                        + "re-created child comes up raw and PadForge can open it.");
                            }
                            return;
                        }
                    }

                    // The 90-second verdict, now stated from evidence instead
                    // of assumption.
                    // Existence and ARRIVAL are different facts and the verdict must
                    // not conflate them. The ceremony writes the BTHPORT record
                    // itself, before this watcher starts, so recordAtStart is
                    // normally true and mere existence proves nothing about whether
                    // the pad ever connected. Only a record that APPEARED during the
                    // window is evidence of an accepted page.
                    //
                    // The gate below was already right about that. The wording was
                    // not: it reported "no BTHPORT record" when the record plainly
                    // existed, which is the same defect as the child probe that
                    // stated a verdict it had not earned (Ds3DriverInstaller, fixed
                    // in 4b65c4a9). Say what was measured.
                    bool recordExistsNow = Ds3DriverInstaller.BthportDeviceRecordExists(ds3Mac);
                    bool recordArrived = loggedRecord || (!recordAtStart && recordExistsNow);
                    string verdict;
                    if (loggedInbox)
                        verdict = "VERDICT: the connection arrived but went to the inbox HID stack "
                            + "(PSM filter not patching at connect time).";
                    else if (recordArrived)
                        verdict = "VERDICT: the radio accepted the pad's connection (BTHPORT record "
                            + "updated) but no BthPS3 child followed. The failure is between bthport "
                            + "and BthPS3: either the PSM patch missed the connection or BthPS3 "
                            + "denied it during identification (remote-name read).";
                    else
                    {
                        // Before blaming the radio, re-check the one state that
                        // mimics a deaf radio exactly: BthPS3 not bound to the
                        // live service node, so its L2CAP server never registered
                        // and every page was dropped ON this machine. That is the
                        // state #285 sat in for nine days while the old verdict
                        // pointed at the radio.
                        int bind = Ds3DriverInstaller.ProbeBthPs3ServiceBinding(out string bindNow);
                        string tail = bind == 1
                            ? "BthPS3 IS bound to the live service node, so the drop is upstream "
                              + "of it. Radio-level: driver, legacy-connection support, or the pad "
                              + "is paging a different address."
                            : bind == 0
                            ? $"AND BthPS3 is NOT bound to the live service node ({bindNow}). That "
                              + "alone produces exactly this silence, so fix the binding before "
                              + "suspecting the radio. Reinstalling the DS3 Bluetooth support "
                              + "rebinds it."
                            // A probe that could not answer must not ship a
                            // NOT-BOUND verdict; that unearned certainty is
                            // the exact defect this arc fixed twice already.
                            : $"and the binding probe could not answer ({bindNow}), so the binding "
                              + "is UNMEASURED here: re-run pairing to re-probe before blaming "
                              + "either the binding or the radio.";
                        verdict = "VERDICT: nothing arrived. "
                            + (recordExistsNow
                                ? "The BTHPORT record exists (the ceremony writes it; this "
                                  + "existence-only probe cannot see whether any incoming page "
                                  + "touched it since)"
                                : "There is no BTHPORT record")
                            + ", no inbox child, and no BthPS3 child. " + tail;
                    }
                    LogLine("No BthPS3 child within 90 s of the ceremony. " + verdict);
                }
                catch { /* watcher is best-effort by design */ }
            }, token);
        }

        /// <summary>
        /// Clears the Bluetooth pairing for every DS3 record PadForge wrote, so a pad
        /// "forgotten" from the device list won't silently reconnect. Used from the
        /// device-list Remove action, where only the pad's VID/PID is known (the SDL
        /// virtual joystick carries no serial/MAC). Enumerates BTHPORT's device list for
        /// records with the DS3 VID/PID and drops each one's record + link-key anchor,
        /// then cycles the radio once to disconnect a still-connected pad.
        /// A machine with two DS3s clears both; that is acceptable
        /// for a "forget" action and is logged.
        /// </summary>
        public int UnpairAllDs3()
        {
          // Suppression contract: the CALLER holds one SuppressAndRelease
          // claim when this method starts (DevicesPage sets it before the
          // Task.Run so the live pad detaches synchronously with the row
          // removal), and this method ADOPTS that claim and releases it,
          // exactly once, whatever happens. It does not acquire a second
          // claim of its own. Suppression became refcounted in the round-41
          // audit (two overlapping flows could un-suppress each other), and
          // the previous shape here, acquire again + release once, was
          // written for the old boolean: under a refcount it leaked one
          // claim per unpair and the monitor never re-grabbed a pad until
          // the app restarted (owner repro 2026-08-08: delete the
          // controller and USB never reconnects).
          //
          // The try covers the WHOLE body, ReadRadioMac and the registry
          // sweep included. The old placement started it after the sweep,
          // so a throw in that stretch stranded the claim forever, the
          // exact latch the release exists to prevent.
          try
          {
          lock (_radioGate)
          {
            byte[] radio = ReadRadioMac();
            var macs = new System.Collections.Generic.List<string>();
            try
            {
                using var root = Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Services\BTHPORT\Parameters\Devices");
                if (root != null)
                {
                    foreach (string mac in root.GetSubKeyNames())
                    {
                        try
                        {
                            using var sub = root.OpenSubKey(mac);
                            if (sub?.GetValue("VID") is int vid && sub.GetValue("PID") is int pid
                                && vid == DS3_VID && pid == DS3_PID)
                                macs.Add(mac);
                        }
                        catch { /* skip records we can't read */ }
                    }
                }
            }
            catch (Exception ex) { _log("Enumerating DS3 records failed: " + ex.Message); }

            if (macs.Count == 0) return 0;
            if (radio != null)
                foreach (string mac in macs)
                    Ds3DriverInstaller.DeleteRememberedDeviceRecord(radio, mac, _log);
            // Leave PDO teardown to the driver's disconnect path. Avoid the
            // extra forced-removal operation from the July crash investigation.
            if (!CycleRadio()) _log(StaysConnected);
            _log($"Unpaired {macs.Count} DualShock 3 controller(s).");
            // Reconcile the remaining records, durable nodes, and DsHidMini policy.
            ReconcilePsmPatchForCrashSafety("ds3-unpair-all");
            return macs.Count;
          }
          }
          finally { PadForge.Common.Input.Ds3DirectService.AllowReconnect(); }
        }

        // ── PS Move / Navigation USB pairing ceremony (#277) ────────────────────
        //
        // The Move family pairs over plain inbox HID, the transport psmoveapi
        // itself uses on Windows (hidapi -> HidD_*), so no WinUSB bind is
        // needed. The Move's host-address reports are feature 0x04 (get) and
        // 0x05 (set) with LITTLE-endian address bytes (psmove.c:944-963,
        // 1104-1130); the Navigation speaks the DS3's own sixpair, feature
        // 0xF2/0xF5 with big-endian bytes (sixad/sixpair.c:136 treats the Nav
        // PID identically). On Windows the Move enumerates as three HID
        // collections and only col02 answers the address reports
        // (psmove.c psmove_connect_internal's _WIN32 quirk note).

        /// <summary>Callback that persists a Move's USB calibration blob, keyed
        /// by the pad MAC (lowercase hex, no separators). Wired by the App
        /// layer into settings; the BT lane's CalibrationProvider reads it
        /// back. psmoveapi's own architecture: the blob is only readable over
        /// USB and is cached for Bluetooth sessions (psmove_calibration.c).</summary>
        public static Action<string, byte[]> CalibrationStore;

        /// <summary>Pure auto-pair decision (#277): a docked Move auto-pairs,
        /// exactly like plugging it into a PS3, when this host has no PadForge
        /// record for it or the pad's stored host is not this radio. A pad
        /// already paired both ways is left alone, so routine charging never
        /// cycles the radio.</summary>
        internal static bool ShouldAutoPairMove(bool recordExists, byte[] padStoredHost, byte[] radioMac)
        {
            if (!recordExists) return true;
            if (padStoredHost == null || radioMac == null) return false;   // paired + unverifiable: leave alone
            return !padStoredHost.AsSpan().SequenceEqual(radioMac);
        }

        private static int _autoPairInFlight;
        private bool _lastCeremonyWasNav;

        /// <summary>Dock-triggered auto-pair (#277). Decides via
        /// <see cref="ShouldAutoPairMove"/> and runs the full ceremony when the
        /// pad needs it. One at a time; re-entry while a ceremony runs is
        /// dropped. Called from the App layer's DockObserved wiring.</summary>
        public void AutoPairMoveIfNeeded(string macHex, byte[] padStoredHostBigEndian)
        {
            if (string.IsNullOrEmpty(macHex))
            {
                _log("Move dock: the pad's address could not be read, so auto-pair is skipped. "
                    + "Use Devices > Pair Device to pair it manually.");
                return;
            }
            if (System.Threading.Interlocked.CompareExchange(ref _autoPairInFlight, 1, 0) != 0) return;
            try
            {
                bool recordExists = false;
                foreach (string mac in EnumeratePairedFamilyRecords(MOVE_PID))
                    if (string.Equals(mac, macHex, StringComparison.OrdinalIgnoreCase)) { recordExists = true; break; }
                byte[] radio = ReadRadioMac();

                // A device record ALONE is not a pairing. The link key is what
                // makes the address remembered and authenticated, and without
                // it Windows lists no Bluetooth device and the pad cannot
                // connect. A ceremony that wrote the name and then failed
                // leaves exactly that debris, and treating it as "already
                // paired" refused the repair forever (owner-reported: a
                // Navigation controller with a record and no Bluetooth entry).
                if (recordExists && !Ds3DriverInstaller.HasLinkKeyAnchor(radio, macHex))
                {
                    _log($"Move dock: {macHex} has a device record but no pairing key; re-pairing.");
                    recordExists = false;
                }
                if (!ShouldAutoPairMove(recordExists, padStoredHostBigEndian, radio))
                {
                    _log($"Move dock: {macHex} is already paired to this PC; charging only.");
                    // The pairing exists but the Devices list may not show it
                    // (the row is minted at pair time, and a row that never
                    // got saved is gone next session). Re-mint on sight.
                    if (!PadForge.Common.Input.PsMoveDirectService.DeviceRowExists())
                        PadForge.Common.Input.PsMoveDirectService.MintIdentityRow(_log);
                    // A paired pad can still be refused by BthPS3's category
                    // gate (IsMOTIONSupported ships 0). Heal it here too, with
                    // the cycle the reload needs, so a pad paired before this
                    // fix starts connecting without a re-pair.
                    if (Ds3DriverInstaller.EnsureMoveFamilySupportEnabled(_log))
                    {
                        bool restarted;
                        lock (_radioGate)
                        {
                            restarted = CycleRadio();
                            ReconcilePsmPatchForCrashSafety("move-gate-heal");
                        }
                        _log(restarted
                            ? "Bluetooth restarted to load Move support. Unplug the pad and press its PS button."
                            : "Bluetooth was not restarted, so Move support loads at the next Bluetooth restart.");
                    }
                    return;
                }
                _log($"Move dock: {macHex} is not paired to this PC - pairing now (this briefly restarts Bluetooth).");
                var result = RunMovePairing(default, macHex);
                _log(result.Success
                    ? "Move dock: paired. Unplug the pad and press its PS button to connect."
                    : $"Move dock: auto-pair did not complete ({result.Error}). Use Devices > Pair Device to retry.");
            }
            catch (Exception ex) { _log("Move dock auto-pair failed: " + ex.Message); }
            finally { System.Threading.Interlocked.Exchange(ref _autoPairInFlight, 0); }
        }

        /// <summary>Runs the full USB pairing ceremony for a PS Move or
        /// Navigation controller docked over USB. Mirrors <see cref="RunPairing"/>'s
        /// shape: sixpair analogue, remembered-device record, radio cycle, PSM
        /// arm, child watch.</summary>
        /// <param name="expectedMacHex">The address the DOCK named, when the
        /// caller has one. The enumeration below finds a family, not a pad, so
        /// without this a second docked pad of the family got the ceremony. Null
        /// keeps the manual dialog's first-available behavior.</param>
        public PairResult RunMovePairing(CancellationToken ct = default, string expectedMacHex = null)
        {
            var r = new PairResult();

            _step(Strings.Instance.Ds3Pair_Step_Drivers);
            if (!EnumeratorLoaded(r)) return r;
            if (!EnsureBthPs3Installed())
            {
                _log("BthPS3 driver install failed.");
                if (!EnumeratorHeldAfterRestart(r)) r.Error = "install-failed";
                return r;
            }

            // Release the runtime readers for the ceremony window; the finally
            // re-arms them and reconciles PSM patching to the new reality.
            PadForge.Common.Input.PsMoveDirectService.SuppressAndRelease();
            PadForge.Common.Input.Ds3DirectService.SuppressAndRelease();
            System.Threading.Thread.Sleep(300);
            bool nav = false;
            try
            {
                var result = RunMovePairingCore(r, ct, expectedMacHex);
                nav = _lastCeremonyWasNav;
                return result;
            }
            finally
            {
                PadForge.Common.Input.PsMoveDirectService.AllowReconnect();
                PadForge.Common.Input.Ds3DirectService.AllowReconnect();
                ReconcilePsmPatchForCrashSafety("move-pair-end");
                MintRowAfterMovePairing(r, nav);
            }
        }

        /// <summary>Records a BthPS3 pad's own Bluetooth address on its
        /// device row, which is what the idle disconnect targets.
        ///
        /// <para>SerialNumber is where every other Bluetooth pad already
        /// keeps its address: SDL reports it and UserDevice stores it, and
        /// TryDisconnect reads it straight back. These three pads are the
        /// only ones without it, because they reach SDL as virtual joysticks
        /// and SDL_VirtualJoystickDesc has no serial field to fill. The
        /// address is therefore stamped from the one place it is read
        /// first-hand: the pad's own 0xF2 (DualShock 3, Navigation) or 0x04
        /// (Move) reply over the USB dock.</para>
        ///
        /// <para>Stamped only onto a row that has none, and only when
        /// exactly one such row exists for that VID and PID. Two docked pads
        /// of the same model cannot be told apart from here, and a wrong
        /// address would disconnect the wrong pad, so the ambiguous case is
        /// left alone: no worse than before, when no pad had one.</para></summary>
        internal static void StampLinkAddress(
            ushort vid, ushort pid, string macHex, bool authoritative = false)
        {
            if (string.IsNullOrEmpty(macHex)) return;
            var devices = PadForge.Common.Input.SettingsManager.UserDevices;
            if (devices == null) return;
            try
            {
                Engine.Data.UserDevice only = null;
                lock (devices.SyncRoot)
                {
                    foreach (var d in devices.Items)
                    {
                        if (d == null || d.VendorId != vid || d.ProdId != pid) continue;

                        // A row that already carries THIS address is done, and a
                        // row carrying a different one is only correctable by an
                        // authoritative caller. An earlier version returned here
                        // on any non-empty serial, which aborted the whole stamp
                        // the moment a stale sibling row for the same model came
                        // first in the collection, so the live row was never
                        // reached and the address never arrived.
                        if (string.Equals(d.SerialNumber, macHex, StringComparison.OrdinalIgnoreCase))
                            return;
                        if (!string.IsNullOrEmpty(d.SerialNumber) && !authoritative)
                            continue;

                        if (only != null) return;                            // ambiguous
                        only = d;
                    }
                    if (only == null) return;
                    only.SerialNumber = macHex;
                }
            }
            catch { /* the stamp is a convenience; never break a ceremony */ }
        }

        /// <summary>Reads a BthPS3 pad's Bluetooth address from its own
        /// device node and records it on the matching row.
        ///
        /// <para>The best of the three sources and the one that needs
        /// nothing to have happened first. BthPS3 publishes
        /// DEVPKEY_Bluetooth_DeviceAddress on every PDO it creates, so the
        /// address belongs to THAT pad's node: no dock, no pairing record,
        /// and no ambiguity when two of the same model are connected,
        /// because each has its own node.</para>
        ///
        /// <para>The DualShock 3 is why this exists. It reaches the host
        /// through BthPS3 with no BTHENUM node and, when it was paired
        /// outside PadForge, no BTHPORT record either (BthPS3 identifies by
        /// remote name, so nothing in that ecosystem writes one), which left
        /// both other sources blind to a pad sitting connected on the
        /// desk.</para></summary>
        internal static void StampLinkAddressFromDeviceNode(
            ushort vid, ushort pid, string transportPath)
        {
            string mac = ReadDeviceNodeAddress(transportPath);
            if (mac != null)
                // Authoritative: this address came off the very node this
                // connection is riding, so it may correct a row that
                // adopted a different unit of the same model. Identity here
                // follows connection order by design (Step 1's drawer
                // case), so the stored address can legitimately belong to
                // the other unit and must be replaced rather than kept.
                StampLinkAddress(vid, pid, mac, authoritative: true);
        }

        /// <summary>The address BthPS3 publishes on the node behind
        /// <paramref name="transportPath"/>, lowercase, or null. A gyro
        /// calibration also names a DualShock 3 by it, since every one on
        /// this path shares one device row (#474).</summary>
        internal static string ReadDeviceNodeAddress(string transportPath)
        {
            string instanceId = InstanceIdFromInterfacePath(transportPath);
            if (instanceId == null) return null;
            try
            {
                var dev = Nefarius.Utilities.DeviceManagement.PnP.PnPDevice
                    .GetDeviceByInstanceId(instanceId,
                        Nefarius.Utilities.DeviceManagement.PnP.DeviceLocationFlags.Normal);
                // {2BD67D8B-8BEB-48D5-87E0-6CDA3428040A},1 is
                // DEVPKEY_Bluetooth_DeviceAddress, twelve hex digits with no
                // separators ("00005E005343"), which is the exact shape
                // TryDisconnect parses.
                var key = Nefarius.Utilities.DeviceManagement.PnP.CustomDeviceProperty
                    .CreateCustomDeviceProperty(
                        new Guid("2BD67D8B-8BEB-48D5-87E0-6CDA3428040A"), 1, typeof(string));
                string mac = dev.GetProperty<string>(key);
                return string.IsNullOrWhiteSpace(mac) ? null : mac.Trim().ToLowerInvariant();
            }
            catch { return null; /* a convenience; never break a connect */ }
        }

        /// <summary>The devnode instance id behind an interface path.
        /// <c>\\?\bthps3bus#{guid}&amp;dev&amp;vid_054c&amp;pid_0268#a&amp;1&amp;bthps3_device_01#{iface}</c>
        /// becomes <c>bthps3bus\{guid}&amp;dev&amp;vid_054c&amp;pid_0268\a&amp;1&amp;bthps3_device_01</c>:
        /// drop the prefix and the trailing interface GUID, then the
        /// remaining hashes are separators. Exact per pad, which is what
        /// makes two of the same model unambiguous.</summary>
        internal static string InstanceIdFromInterfacePath(string interfacePath)
        {
            if (string.IsNullOrEmpty(interfacePath)) return null;
            string p = interfacePath;
            if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) p = p.Substring(4);
            else if (p.StartsWith(@"\\.\", StringComparison.Ordinal)) p = p.Substring(4);
            int lastHash = p.LastIndexOf('#');
            if (lastHash > 0 && p.IndexOf('{', lastHash) == lastHash + 1)
                p = p.Substring(0, lastHash);
            if (p.IndexOf('#') < 0) return null;
            return p.Replace('#', '\\');
        }

        /// <summary>Recovers a BthPS3 pad's address from its pairing record
        /// when the pad is connected over Bluetooth and has never been
        /// docked on this build.
        ///
        /// <para><see cref="StampLinkAddress"/> reads the address from the
        /// pad itself, which only happens on the USB dock. A pad that was
        /// paired long ago and is used wirelessly would otherwise never gain
        /// an address, and so never offer idle disconnect, until someone
        /// plugged it in for unrelated reasons.</para>
        ///
        /// <para>The pairing record is the same address PadForge wrote from
        /// that pad's own dock, so it is first-hand data, one step removed.
        /// Taken only when EXACTLY ONE record exists for that VID and PID,
        /// the same bar the row-side stamp uses: with two of the same model
        /// paired, the record set cannot say which one is on the air, and a
        /// wrong address would disconnect the wrong pad.</para></summary>
        internal static void StampLinkAddressFromPairingRecord(ushort vid, ushort pid)
        {
            try
            {
                string only = null;
                foreach (string mac in EnumeratePairedFamilyRecords(pid))
                {
                    if (only != null) return;   // ambiguous: leave it alone
                    only = mac;
                }
                if (only != null) StampLinkAddress(vid, pid, only.ToLowerInvariant());
            }
            catch { /* a convenience; never break a connect */ }
        }

        /// <summary>Dock-triggered auto-pair for the NAVIGATION controller,
        /// the Move's <see cref="AutoPairMoveIfNeeded"/> for the other
        /// Move-family pad.
        ///
        /// <para>Without this the Navigation controller never became a
        /// Bluetooth device. It has no dock hook of its own, and unlike the
        /// DualShock 3 nothing else drove it to the ceremony, so plugging it
        /// in opened a USB stream and wrote no remembered-device record: the
        /// pad worked on the cable and simply did not exist to Windows
        /// Bluetooth (owner-reported). The decision, the record and the radio
        /// cycle are all the Move's, reached through the same
        /// RunMovePairing.</para></summary>
        public void AutoPairNavIfNeeded(string macHex, byte[] padStoredHostBigEndian)
        {
            if (string.IsNullOrEmpty(macHex))
            {
                _log("Navigation dock: the pad's address could not be read, so auto-pair is skipped. "
                    + "Use Devices > Pair Device to pair it manually.");
                return;
            }
            if (System.Threading.Interlocked.CompareExchange(ref _autoPairInFlight, 1, 0) != 0) return;
            try
            {
                bool recordExists = false;
                foreach (string mac in EnumeratePairedFamilyRecords(NAV_PID))
                    if (string.Equals(mac, macHex, StringComparison.OrdinalIgnoreCase)) { recordExists = true; break; }
                byte[] radio = ReadRadioMac();

                // A device record ALONE is not a pairing. The link key is what
                // makes the address remembered and authenticated, and without
                // it Windows lists no Bluetooth device and the pad cannot
                // connect. A ceremony that wrote the name and then failed
                // leaves exactly that debris, and treating it as "already
                // paired" refused the repair forever (owner-reported: a
                // Navigation controller with a record and no Bluetooth entry).
                if (recordExists && !Ds3DriverInstaller.HasLinkKeyAnchor(radio, macHex))
                {
                    _log($"Navigation dock: {macHex} has a device record but no pairing key; re-pairing.");
                    recordExists = false;
                }
                if (!ShouldAutoPairMove(recordExists, padStoredHostBigEndian, radio))
                {
                    _log($"Navigation dock: {macHex} is already paired to this PC; charging only.");
                    // Same heal the Move gets: a pad paired before the category
                    // gate was opened is remembered but refused on connect.
                    if (Ds3DriverInstaller.EnsureMoveFamilySupportEnabled(_log))
                    {
                        bool restarted;
                        lock (_radioGate)
                        {
                            restarted = CycleRadio();
                            ReconcilePsmPatchForCrashSafety("nav-gate-heal");
                        }
                        _log(restarted
                            ? "Bluetooth restarted to load Navigation support. Unplug the pad and press its PS button."
                            : "Bluetooth was not restarted, so Navigation support loads at the next Bluetooth restart.");
                    }
                    return;
                }
                _log($"Navigation dock: {macHex} is not paired to this PC - pairing now (this briefly restarts Bluetooth).");
                var result = RunMovePairing(default, macHex);
                _log(result.Success
                    ? "Navigation dock: paired. Unplug the pad and press its PS button to connect."
                    : $"Navigation dock: auto-pair did not complete ({result.Error}). Use Devices > Pair Device to retry.");
            }
            catch (Exception ex) { _log("Navigation dock auto-pair failed: " + ex.Message); }
            finally { System.Threading.Interlocked.Exchange(ref _autoPairInFlight, 0); }
        }

        /// <summary>Success tail of the Move ceremony, outside the suppression
        /// window: mint the Devices-list row so the freshly paired pad is
        /// visible and removable before its first Bluetooth connection.</summary>
        private void MintRowAfterMovePairing(PairResult r, bool isNav)
        {
            if (!r.Success || isNav) return;
            PadForge.Common.Input.PsMoveDirectService.MintIdentityRow(_log);
        }

        private PairResult RunMovePairingCore(PairResult r, CancellationToken ct, string expectedMacHex = null)
        {
            _step(Strings.Instance.Ds3Pair_Step_Radio);
            byte[] radio = ReadRadioMac();
            if (radio == null) { _log("No Bluetooth radio found."); r.Error = "no-radio"; return r; }
            r.RadioMac = radio;
            _log($"Bluetooth radio: {Hex(radio, ':')}");

            if (ct.IsCancellationRequested) { r.Error = "canceled"; return r; }

            // The Move is found through HID because its ceremony runs there.
            // The Navigation controller cannot be: binding it to WinUSB for
            // its own ceremony REMOVES its HID interface, so a HID search
            // finds it the first time and never again, and every retry
            // reported "No PS Move or Navigation controller found on USB"
            // for a pad sitting on the cable. Its USB node is present on
            // either driver, so that is what decides.
            _step(Strings.Instance.Ds3Pair_Step_Usb);
            var dev = FindMoveFamilyHid();
            bool navOnUsb = Ds3DriverInstaller.IsSonyPadOnUsb(Ds3DriverInstaller.NavPidToken);
            if (dev == null && !navOnUsb)
            {
                _log("No PlayStation Move or Navigation controller found on USB.");
                r.Error = "no-move-usb";
                return r;
            }

            // A Navigation controller wins over a HID hit only when the HID
            // hit IS the Navigation controller or there is none at all: a
            // docked Move must still pair as a Move.
            bool isNav = dev == null || dev.Value.Pid == NAV_PID;
            _lastCeremonyWasNav = isNav;
            bool zcm2 = dev != null && dev.Value.Pid == MOVE_ZCM2_USB_PID;
            _log(isNav
                ? $"Navigation controller on USB{(dev == null ? " (WinUSB)" : ": " + dev.Value.DataPath)}"
                : $"{(zcm2 ? "PlayStation Move (ZCM2)" : "PlayStation Move (ZCM1)")} on USB: {dev.Value.DataPath}");

            string macHex;
            if (isNav)
            {
                // The Navigation pad needs WinUSB for the same reason the DS3
                // does: its HID descriptor does not carry 0xF2 or 0xF5. The
                // Move does not, because the reports its ceremony uses are in
                // its descriptor, which is why only this branch binds.
                if (!Ds3DriverInstaller.EnsureWinUsbBound(_log, ct,
                        Ds3DriverInstaller.NavPidToken, "Navigation controller"))
                {
                    string refused = DriverFailure(Ds3DriverInstaller.LastWinUsbFailure, Ds3DriverInstaller.PackageRefused);
                    if (refused != null)
                    {
                        _log("Windows will not install PadForge's USB driver for the Navigation controller. "
                             + "The diagnostics log records which step failed.");
                        r.Error = refused; return r;
                    }
                    _log("Could not bind the Navigation controller to WinUSB. Is it connected by USB cable?");
                    // The Move-family code, not the DS3 one: the dialog maps
                    // winusb-bind-failed to "No DualShock 3 found on USB",
                    // which is the wrong pad to name when the user is holding
                    // a Navigation controller.
                    r.Error = "no-move-usb"; return r;
                }
                if (ct.IsCancellationRequested) { r.Error = "canceled"; return r; }

                if (!NavSixpair(radio, out macHex, out string navErr, expectedMacHex))
                { r.Error = navErr; return r; }
            }
            else
            {
                if (!MoveSixpair(dev.Value.AddrPath ?? dev.Value.DataPath, radio, out macHex, out string moveErr,
                        expectedMacHex))
                { r.Error = moveErr; return r; }

                // Calibration capture rides the same dock (psmoveapi reads it
                // over USB only). Failure is logged, never fatal: the pairing
                // itself is complete, and the BT lane mutes motion with its
                // own actionable log line until a later dock succeeds.
                TryCaptureCalibration(dev.Value.DataPath, macHex, zcm2);
            }
            r.Ds3Mac = macHex;
            StampLinkAddress(DS3_VID, (ushort)(isNav ? NAV_PID : MOVE_PID), macHex);

            if (ct.IsCancellationRequested) { r.Error = "canceled"; return r; }

            string remoteName = isNav ? "Navigation Controller" : "Motion Controller";
            int recordPid = isNav ? NAV_PID : MOVE_PID;
            bool restarted;
            lock (_radioGate)
            {
                // BthPS3 refuses Motion connections while its category gate is
                // closed (IsMOTIONSupported ships 0); the cycle below reloads it.
                _step(Strings.Instance.Ds3Pair_Step_Register);
                Ds3DriverInstaller.EnsureMoveFamilySupportEnabled(_log);
                if (!Ds3DriverInstaller.WriteRememberedDeviceRecord(radio, macHex, remoteName, recordPid, _log))
                { _log("Registering the controller failed."); r.Error = "identity-inject-failed"; return r; }
                _log("Controller registered with the Bluetooth stack.");
                _step(Strings.Instance.Ds3Pair_Step_Restart);
                restarted = CycleRadio();
            }
            if (EnumeratorHeldAfterRestart(r)) return r;
            if (RestartRefused(r, restarted)) return r;

            if (!Ds3DriverInstaller.WaitForPsmControlDevice(20000))
            {
                _log("The Bluetooth PSM filter did not return after the radio "
                     + "cycle. Toggle Bluetooth off and on (or click Pair again); "
                     + "the pairing itself is already written.");
                ReconcilePsmPatchForCrashSafety("move-pair-filter-missing");
                r.Error = "psm-filter-missing";
                return r;
            }
            if (!ReconcilePsmPatchForCrashSafety("move-pair-armed"))
            {
                _log("The Bluetooth PSM filter came back but could not be "
                     + "armed. Toggle Bluetooth off and on (or click Pair "
                     + "again); the pairing itself is already written.");
                r.Error = "psm-arm-failed";
                return r;
            }

            // Measure the record's survival: the 08-18 bench saw it written,
            // confirmed, and then pruned by the cycle's re-enumeration.
            if (!Ds3DriverInstaller.VerifyRememberedDeviceRecord(macHex, _log))
            {
                r.Error = "record-pruned";
                return r;
            }

            _log($"Bluetooth radio cycled. Unplug the {(isNav ? "Navigation controller" : "PlayStation Move")} and press its PS button.");

            Ds3DriverInstaller.LogBthPs3ChildState(LogLine);
            int binding = Ds3DriverInstaller.ProbeBthPs3ServiceBinding(out string bindDetail);
            LogLine(binding == 1
                ? $"BthPS3 service binding: BOUND ({bindDetail})."
                : binding == 0
                ? $"BthPS3 service binding: NOT BOUND ({bindDetail})."
                : $"BthPS3 service binding: UNKNOWN ({bindDetail}).");
            StartBthPs3ChildWatch(macHex);

            r.Success = true;
            r.Error = "ok";
            return r;
        }

        /// <summary>The Move's sixpair analogue over the col02 HID collection:
        /// feature 0x04 carries the controller address at bytes 1-6 and the
        /// current host at 10-15, both LITTLE-endian (psmove.c:953-964); feature
        /// 0x05 writes the new host at bytes 1-6, little-endian, in a 23-byte
        /// report (psmove.c:64-69, 1104-1130). Read-before-write and read-back
        /// mirror the DS3 ceremony's commit discipline.</summary>
        private bool MoveSixpair(string path, byte[] radioBigEndian, out string macHex, out string error,
            string expectedMacHex = null)
        {
            macHex = null; error = null;
            IntPtr h = OpenHidPath(path);
            if (h == INVALID_HANDLE) { _log($"Opening the Move failed (err={Marshal.GetLastWin32Error()})."); error = "no-move-usb"; return false; }
            try
            {
                byte[] btg = new byte[16];
                btg[0] = 0x04;
                if (!HidD_GetFeature(h, btg, btg.Length))
                {
                    _log($"Reading the Move address failed (err={Marshal.GetLastWin32Error()}).");
                    error = "sixpair-failed"; return false;
                }
                byte[] macBe = new byte[6];
                for (int i = 0; i < 6; i++) macBe[i] = btg[6 - i];   // reverse LE -> big-endian
                macHex = Hex(macBe, null).ToLowerInvariant();
                _log($"Move address: {Hex(macBe, ':')}");
                byte[] hostBefore = new byte[6];
                for (int i = 0; i < 6; i++) hostBefore[i] = btg[15 - i];
                _log($"Master before pairing: {Hex(hostBefore, ':')}");

                // The dock knows WHICH pad raised the event; the enumeration
                // above only knows a family. With two family pads on the cable
                // the two disagree, and the write below would move the wrong
                // pad's host address. Check before writing, never after: a
                // manual pairing passes no expectation and keeps its
                // first-available behavior.
                if (expectedMacHex != null
                    && !string.Equals(macHex, expectedMacHex, StringComparison.OrdinalIgnoreCase))
                {
                    _log($"The docked pad reports {macHex}, not {expectedMacHex}; "
                         + "not pairing it. Dock one pad at a time, or pair it from the Devices page.");
                    error = "wrong-pad"; return false;
                }

                byte[] bts = new byte[23];
                bts[0] = 0x05;
                for (int i = 0; i < 6; i++) bts[1 + i] = radioBigEndian[5 - i];   // little-endian on the wire
                if (!HidD_SetFeature(h, bts, bts.Length))
                {
                    _log($"Writing the host address failed (err={Marshal.GetLastWin32Error()}).");
                    error = "sixpair-failed"; return false;
                }

                byte[] back = new byte[16];
                back[0] = 0x04;
                if (HidD_GetFeature(h, back, back.Length))
                {
                    byte[] hostAfter = new byte[6];
                    for (int i = 0; i < 6; i++) hostAfter[i] = back[15 - i];
                    _log($"Master after pairing: {Hex(hostAfter, ':')}");
                    if (!hostAfter.AsSpan().SequenceEqual(radioBigEndian))
                    {
                        _log($"WARNING: the Move did not store the radio address (wanted {Hex(radioBigEndian, ':')}).");
                        error = "sixpair-not-committed"; return false;
                    }
                    _log("Host address written and confirmed.");
                }
                else
                {
                    // The DualShock 3's rule, and the Move has no exception to
                    // it: the pad answered this exact read at the top of the
                    // ceremony, which is where its address came from, so a
                    // failure now is a mid-ceremony disconnect rather than a
                    // clone refusing the read. A write that returned true is not
                    // commit proof, so reporting success here would register a
                    // pairing for a pad that may still hold its old host.
                    _log("Host address read-back failed after the write: the pad was "
                         + "disconnected during pairing. Plug it back in and pair again.");
                    error = "sixpair-not-committed"; return false;
                }
                return true;
            }
            finally { CloseHandle(h); }
        }

        /// <summary>The Navigation controller's sixpair, over WinUSB.
        ///
        /// <para>An earlier version ran this over inbox HID, on the theory
        /// that the Navigation pad is a Move-family device and the Move's
        /// ceremony is a HID one. It cannot work, and this file's own header
        /// says why: the 0xF2 and 0xF5 magic reports are absent from the HID
        /// descriptor, so HidUsb refuses them. Measured on hardware, the
        /// Navigation controller's HID collection accepts feature report ids
        /// 0x01, 0x02, 0xEE and 0xEF and nothing else, with a
        /// FeatureReportByteLength of 49, and HidD_GetFeature(0xF2) returns
        /// ERROR_INVALID_PARAMETER at every buffer length including the
        /// correct one.</para>
        ///
        /// <para>The Navigation pad is a DualShock 3 in a smaller shell, so
        /// it takes the DS3 ceremony verbatim: WinUSB control transfers,
        /// GET_REPORT(FEATURE 0xF2) for the pad's own address at bytes 4-9,
        /// and SET_REPORT(FEATURE 0xF5) carrying the radio address at bytes
        /// 2-7 behind the 0x01 0x00 prefix. No report-id byte sits in the
        /// buffer here: the id rides in the setup packet's wValue, which is
        /// what made the old HID framing argue with itself about whether the
        /// address began at offset 3, 4 or 5.</para>
        /// </summary>
        private bool NavSixpair(byte[] radioBigEndian, out string macHex, out string error,
            string expectedMacHex = null)
        {
            macHex = null; error = null;

            string path = FindWinUsbPad("pid_042f");
            if (path == null)
            {
                _log("The Navigation controller was not found on WinUSB.");
                error = "no-move-usb"; return false;
            }
            _log($"Navigation WinUSB interface: {path}");

            IntPtr dev = CreateFile(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_RW,
                IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            if (dev == INVALID_HANDLE)
            {
                _log($"Opening the Navigation controller failed (err={Marshal.GetLastWin32Error()}).");
                error = "no-move-usb"; return false;
            }
            try
            {
                if (!WinUsb_Initialize(dev, out IntPtr ifh))
                {
                    _log($"WinUsb_Initialize failed (err={Marshal.GetLastWin32Error()}).");
                    error = "no-move-usb"; return false;
                }
                try
                {
                    byte[] f2 = new byte[17];
                    if (!GetFeature(ifh, 0xF2, f2))
                    {
                        // One retry, the same allowance the DS3 gets: the pad
                        // can refuse the first class request while it is still
                        // settling on the freshly bound driver.
                        _log($"Reading the Navigation controller address failed ({LastTransferFault}).");
                        System.Threading.Thread.Sleep(300);
                        if (!GetFeature(ifh, 0xF2, f2))
                        { error = "sixpair-failed"; return false; }
                        _log("GET_REPORT 0xF2 succeeded on retry.");
                    }
                    byte[] mac = new byte[6];
                    Array.Copy(f2, 4, mac, 0, 6);

                    // Offset 4 is the DS3's, and the Navigation pad is a DS3.
                    // The marker-anchored reader stays as a cross-check on
                    // that assumption rather than as the primary: every
                    // reference agrees the address follows an FF FF 00
                    // marker, so a disagreement here means the reply is not
                    // shaped like a DS3's and the log needs to say so on the
                    // first hardware contact rather than after a wrong
                    // address is written into the Bluetooth stack.
                    _log($"Navigation 0xF2 raw: {Hex(f2[..12], ' ')}");
                    byte[] anchored = ExtractNavMacFromF2(f2);
                    if (anchored != null && !anchored.AsSpan().SequenceEqual(mac))
                    {
                        _log($"WARNING: the 0xF2 reply is not shaped like a DS3's. "
                             + $"Offset 4 reads {Hex(mac, ':')}, the FF FF 00 marker reads {Hex(anchored, ':')}. "
                             + "Using the marker.");
                        mac = anchored;
                    }

                    macHex = Hex(mac, null).ToLowerInvariant();
                    _log($"Navigation address: {Hex(mac, ':')}");

                    // Same identity check the Move branch makes, before the
                    // write: the dock names one pad, the enumeration finds a
                    // family, and a mismatch means the ceremony is about to
                    // repoint a pad nobody asked about.
                    if (expectedMacHex != null
                        && !string.Equals(macHex, expectedMacHex, StringComparison.OrdinalIgnoreCase))
                    {
                        _log($"The docked pad reports {macHex}, not {expectedMacHex}; "
                             + "not pairing it. Dock one pad at a time, or pair it from the Devices page.");
                        error = "wrong-pad"; return false;
                    }

                    byte[] before = new byte[8];
                    // Keep the answer, not just the log line: it is what tells a
                    // mid-ceremony disconnect apart from a clone that never
                    // answers the read, which is the DualShock 3 ceremony's own
                    // split.
                    bool f5Readable = GetFeature(ifh, 0xF5, before);
                    if (f5Readable)
                        _log($"Master before sixpair: {Hex(before[2..8], ':')}");

                    byte[] set = new byte[8];
                    set[0] = 0x01; set[1] = 0x00;
                    Array.Copy(radioBigEndian, 0, set, 2, 6);
                    if (!SetFeature(ifh, 0xF5, set))
                    {
                        _log($"Sixpair write failed ({LastTransferFault}).");
                        error = "sixpair-failed"; return false;
                    }

                    // A returned-true control transfer is not proof the
                    // firmware stored anything, which is why the DS3 reads
                    // back and this does too.
                    byte[] after = new byte[8];
                    if (GetFeature(ifh, 0xF5, after))
                    {
                        byte[] got = after[2..8];
                        _log($"Master after sixpair: {Hex(got, ':')}");
                        if (!got.AsSpan().SequenceEqual(radioBigEndian))
                        {
                            _log($"WARNING: the Navigation controller did not store the radio address (wanted {Hex(radioBigEndian, ':')}).");
                            error = "sixpair-not-committed"; return false;
                        }
                        _log("Sixpair written and confirmed.");
                    }
                    else if (f5Readable)
                    {
                        // Answered the same read moments ago, so this is the pad
                        // leaving the bus rather than a refusal. The DualShock 3
                        // sibling treats it as an unconfirmed commit and so does
                        // this: a control transfer that returned true is not
                        // proof the firmware stored the master.
                        _log("Sixpair read-back failed after the write: the pad was "
                             + "disconnected during pairing. Plug it back in and pair again.");
                        error = "sixpair-not-committed"; return false;
                    }
                    else
                    {
                        // Never answered the read at all (clones refuse it while
                        // accepting the write). Keep the tolerant behavior, and
                        // say what was actually proven.
                        _log("Sixpair written (this pad does not answer the read-back).");
                    }
                    return true;
                }
                finally { WinUsb_Free(ifh); }
            }
            finally { CloseHandle(dev); }
        }

        /// <summary>Finds the Navigation controller's MAC in its 0xF2 feature
        /// report by the FF FF 00 marker that every reference shows directly
        /// before the address (moveonpc "HID reports" Nav section; sixad
        /// sixpair.c's msg layout; hid-sony.c:2046-2066 for the sixaxis
        /// sibling). Scanning the first bytes absorbs the one-byte framing
        /// differences between raw control transfers and HidD buffers. Returns
        /// null when no marker is present or the address is degenerate. Pure.</summary>
        internal static byte[] ExtractNavMacFromF2(byte[] f2)
        {
            if (f2 == null || f2.Length < 10) return null;
            for (int o = 0; o + 9 <= f2.Length && o <= 5; o++)
            {
                if (f2[o] != 0xFF || f2[o + 1] != 0xFF || f2[o + 2] != 0x00) continue;
                var mac = new byte[6];
                Array.Copy(f2, o + 3, mac, 0, 6);
                bool allZero = true, allFf = true;
                foreach (byte b in mac) { if (b != 0x00) allZero = false; if (b != 0xFF) allFf = false; }
                return (allZero || allFf) ? null : mac;
            }
            return null;
        }

        /// <summary>Reads the Move's calibration blob over USB (feature 0x10,
        /// 49-byte parts: three for ZCM1 stitched at block ids 0x00/0x01/0x82,
        /// two for ZCM2 at 0x00/0x81, psmove.c:973-1077) and hands it to
        /// <see cref="CalibrationStore"/>. Best-effort by design.</summary>
        private void TryCaptureCalibration(string dataPath, string macHex, bool zcm2)
        {
            try
            {
                var sink = CalibrationStore;
                if (sink == null) return;
                IntPtr h = OpenHidPath(dataPath);
                if (h == INVALID_HANDLE) { _log("Calibration read: open failed."); return; }
                try
                {
                    int parts = zcm2 ? 2 : 3;
                    int blobSize = zcm2 ? 96 : 143;   // 49*2-2 / 49*3-4 (psmove_private.h:87-93)
                    byte[] blob = new byte[blobSize];
                    var seen = new System.Collections.Generic.HashSet<int>();
                    for (int attempt = 0; attempt < parts * 3 && seen.Count < parts; attempt++)
                    {
                        byte[] cal = new byte[49];
                        cal[0] = 0x10;
                        if (!HidD_GetFeature(h, cal, cal.Length)) { _log("Calibration read: feature 0x10 failed."); return; }
                        int destOffset, srcOffset;
                        switch (cal[1])
                        {
                            case 0x00: destOffset = 0; srcOffset = 0; break;
                            case 0x01 when !zcm2: destOffset = 49; srcOffset = 2; break;
                            case 0x82 when !zcm2: destOffset = 2 * 49 - 2; srcOffset = 2; break;
                            case 0x81 when zcm2: destOffset = 49; srcOffset = 2; break;
                            default: continue;
                        }
                        Array.Copy(cal, srcOffset, blob, destOffset, 49 - srcOffset);
                        seen.Add(cal[1]);
                    }
                    if (seen.Count < parts) { _log($"Calibration read: only {seen.Count}/{parts} blocks answered."); return; }
                    sink(macHex, blob);
                    _log($"Calibration captured ({blob.Length} bytes) and stored for {macHex}.");
                }
                finally { CloseHandle(h); }
            }
            catch (Exception ex) { _log("Calibration read failed: " + ex.Message); }
        }

        /// <summary>Finds a docked Move-family controller on the inbox HID bus.
        /// Returns the data path (col01 on multi-collection devices) plus the
        /// col02 address path when present (the Windows quirk psmove.c
        /// documents: only col02 answers the address feature reports).</summary>
        private (string DataPath, string AddrPath, ushort Pid)? FindMoveFamilyHid()
        {
            HidD_GetHidGuid(out Guid hidGuid);
            string dataPath = null, addrPath = null; ushort foundPid = 0;
            IntPtr set = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set == INVALID_HANDLE) return null;
            var did = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            try
            {
                for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, i, ref did); i++)
                {
                    int req = 0;
                    SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, ref req, IntPtr.Zero);
                    IntPtr det = Marshal.AllocHGlobal(req);
                    try
                    {
                        Marshal.WriteInt32(det, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetail(set, ref did, det, req, ref req, IntPtr.Zero)) continue;
                        string path = Marshal.PtrToStringUni(det + 4);
                        if (path == null) continue;
                        // Cheap pre-filter on the path before opening anything.
                        if (path.IndexOf("vid_054c", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        ushort pid =
                            path.IndexOf("pid_03d5", StringComparison.OrdinalIgnoreCase) >= 0 ? MOVE_PID :
                            path.IndexOf("pid_0c5e", StringComparison.OrdinalIgnoreCase) >= 0 ? MOVE_ZCM2_USB_PID :
                            path.IndexOf("pid_042f", StringComparison.OrdinalIgnoreCase) >= 0 ? NAV_PID : (ushort)0;
                        if (pid == 0) continue;
                        // Bluetooth HID instances of the same VID/PID must not be
                        // grabbed; the ceremony wants the USB dock.
                        if (path.IndexOf("bthenum", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        if (foundPid != 0 && pid != foundPid) continue;
                        foundPid = pid;
                        if (path.IndexOf("col02", StringComparison.OrdinalIgnoreCase) >= 0) addrPath = path;
                        else if (path.IndexOf("col01", StringComparison.OrdinalIgnoreCase) >= 0) dataPath = path;
                        else dataPath ??= path;
                    }
                    finally { Marshal.FreeHGlobal(det); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return foundPid == 0 ? null : (dataPath ?? addrPath, addrPath, foundPid);
        }

        private static IntPtr OpenHidPath(string path)
            => CreateFile(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_RW, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);

        /// <summary>Clears the Bluetooth pairing for every Move-family record
        /// PadForge wrote (Move + Navigation), the family sibling of
        /// <see cref="UnpairAllDs3"/> with the same adopt-the-caller's-claim
        /// suppression contract, but holding BOTH services' gates.</summary>
        public int UnpairAllMoveFamily()
        {
            try
            {
                lock (_radioGate)
                {
                    byte[] radio = ReadRadioMac();
                    var macs = new System.Collections.Generic.List<string>(
                        EnumeratePairedFamilyRecords(MOVE_PID, NAV_PID));
                    if (macs.Count == 0) return 0;
                    if (radio != null)
                        foreach (string mac in macs)
                            Ds3DriverInstaller.DeleteRememberedDeviceRecord(radio, mac, _log);
                    if (!CycleRadio()) _log(StaysConnected);
                    _log($"Unpaired {macs.Count} PlayStation Move family controller(s).");
                    ReconcilePsmPatchForCrashSafety("move-unpair-all");
                    return macs.Count;
                }
            }
            finally
            {
                PadForge.Common.Input.PsMoveDirectService.AllowReconnect();
                PadForge.Common.Input.Ds3DirectService.AllowReconnect();
            }
        }

        // ── local Bluetooth radio address (human/big-endian order per DsHidMini) ─

        /// <summary>The local radio's MAC in the byte order the DS3 expects (human /
        /// big-endian, i.e. rgBytes reversed - DsHidMini Ds3.c:364-368).
        ///
        /// <para>Reads the local radio's address. Waits for the radio
        /// first: this is step 1 of the ceremony and it runs immediately after
        /// the driver install, whose last act is a radio re-enumeration. A
        /// straight read there returned null 300 ms after the install reported
        /// success, so the FIRST Pair click failed with "No Bluetooth radio
        /// found" and only a second click, seconds later, got through
        /// (arcade-PC log, 00:09:11.807 then 00:09:24.294).</para></summary>
        public byte[] ReadRadioMac()
        {
            Ds3DriverInstaller.WaitForBluetoothRadio(20000);
            var fp = new BLUETOOTH_FIND_RADIO_PARAMS { dwSize = (uint)Marshal.SizeOf<BLUETOOTH_FIND_RADIO_PARAMS>() };
            IntPtr hFind = BluetoothFindFirstRadio(ref fp, out IntPtr hRadio);
            if (hFind == IntPtr.Zero) return null;
            try
            {
                var info = new BLUETOOTH_RADIO_INFO { dwSize = (uint)Marshal.SizeOf<BLUETOOTH_RADIO_INFO>() };
                if (BluetoothGetRadioInfo(hRadio, ref info) != 0) return null;
                byte[] be = new byte[6];
                for (int i = 0; i < 6; i++) be[i] = (byte)((info.address.ullLong >> (8 * (5 - i))) & 0xFF);
                return be;
            }
            finally { CloseHandle(hRadio); BluetoothFindRadioClose(hFind); }
        }

        // ── WinUSB DS3 discovery + magic reports (proven prototype path) ─────────

        // Interface GUID from the shipped ds3_winusb.inf.
        private static readonly Guid DS3_WINUSB_IF = new Guid("B35924D6-3E16-4A9E-9782-5524A4B79BAC");

        /// <summary>The WinUSB interface of ONE pad.
        ///
        /// <para>The package covers the DS3 and the Navigation controller
        /// and gives them the same interface GUID, so the GUID no longer
        /// identifies a pad. Unfiltered, a ceremony for one could open the
        /// other and write this PC's radio address into the wrong
        /// controller.</para></summary>
        private static string FindWinUsbPad(string pidPathToken)
            => FindInterfacePath(DS3_WINUSB_IF, pidPathToken);

        private static string FindWinUsbDs3() => FindWinUsbPad("pid_0268");

        /// <summary>Why the last GetFeature/SetFeature returned false. Both
        /// return false for TWO different reasons, and only one of them
        /// leaves a meaningful last-error: a SHORT transfer returns false
        /// with the underlying call having SUCCEEDED, so
        /// Marshal.GetLastWin32Error() there is a stale value from some
        /// unrelated earlier call. Printing it handed a bug reporter a
        /// fictitious error code on the one path this arc depends on for
        /// field diagnosis. Callers print this instead.</summary>
        private static string _lastTransferFault = "";

        /// <summary>Human-readable cause of the last failed transfer: the
        /// real Win32 error when the call failed, or the short-read length
        /// when it succeeded without moving the whole buffer.</summary>
        private static string LastTransferFault => _lastTransferFault;

        /// <summary>GET_REPORT(FEATURE). A control-IN transfer may SHORT
        /// COMPLETE: WinUsb_ControlTransfer returns TRUE having moved fewer
        /// bytes than asked. Ignoring the transferred count let a truncated
        /// 0xF2 reply leave the zero-filled buffer's MAC bytes untouched,
        /// so the ceremony read the pad's address as 00:00:00:00:00:00,
        /// wrote the remembered-device record and the link key under that
        /// name, and reported success. The whole buffer must arrive.</summary>
        private static bool GetFeature(IntPtr ifh, byte reportId, byte[] buf)
        {
            var s = new WINUSB_SETUP_PACKET
            {
                RequestType = 0xA1, Request = 0x01,
                Value = (ushort)((0x03 << 8) | reportId), Index = 0, Length = (ushort)buf.Length
            };
            if (!WinUsb_ControlTransfer(ifh, s, buf, (uint)buf.Length, out uint moved, IntPtr.Zero))
            {
                _lastTransferFault = "err=" + Marshal.GetLastWin32Error();
                return false;
            }
            if (moved != (uint)buf.Length)
            {
                _lastTransferFault = $"short read, {moved} of {buf.Length} bytes";
                return false;
            }
            _lastTransferFault = "";
            return true;
        }

        private static bool SetFeature(IntPtr ifh, byte reportId, byte[] buf)
        {
            var s = new WINUSB_SETUP_PACKET
            {
                RequestType = 0x21, Request = 0x09,
                Value = (ushort)((0x03 << 8) | reportId), Index = 0, Length = (ushort)buf.Length
            };
            if (!WinUsb_ControlTransfer(ifh, s, buf, (uint)buf.Length, out uint moved, IntPtr.Zero))
            {
                _lastTransferFault = "err=" + Marshal.GetLastWin32Error();
                return false;
            }
            if (moved != (uint)buf.Length)
            {
                _lastTransferFault = $"short write, {moved} of {buf.Length} bytes";
                return false;
            }
            _lastTransferFault = "";
            return true;
        }

        // ── driver install + radio cycle + node removal (filled from grounding) ──

        /// <summary>The install step upgrades an older stack and cycles the
        /// radio, so it takes the radio gate as the launch-time upgrade
        /// (<see cref="UpgradeDriversAtStartup"/>) and the ceremonies' own
        /// cycles do, and a pairing opened right after launch never runs the
        /// installer beside it.</summary>
        private bool EnsureBthPs3Installed()
        {
            lock (_radioGate) return Ds3DriverInstaller.EnsureInstalled(_log);
        }

        /// <summary>Loads Windows' Bluetooth enumerator again before the
        /// ceremony restarts anything, when an earlier radio restart left it
        /// stuck (Ds3DriverInstaller.EnsureEnumeratorLoaded). False, with
        /// the result filled in, when a program still holds it.</summary>
        private bool EnumeratorLoaded(PairResult r)
        {
            bool loaded;
            lock (_radioGate) loaded = Ds3DriverInstaller.EnsureEnumeratorLoaded(_log);
            if (loaded) return true;
            Ds3DriverInstaller.EnumeratorHeld(out string heldBy);
            r.Error = "bluetooth-held";
            r.HeldBy = heldBy;
            return false;
        }

        /// <summary>True, with the result filled in, when the last radio
        /// restart left Windows' Bluetooth enumerator held: no classic
        /// Bluetooth device can connect then, so telling the user to press
        /// PS would only leave the pad flashing.</summary>
        private static bool EnumeratorHeldAfterRestart(PairResult r)
        {
            if (!Ds3DriverInstaller.EnumeratorHeld(out string heldBy)) return false;
            r.Error = "bluetooth-held";
            r.HeldBy = heldBy;
            return true;
        }

        /// <summary>True, with the result filled in, when the ceremony's radio
        /// restart was not made. The running drivers have not read the new
        /// record then, so the pairing is not reported as finished. The next
        /// Pair click writes the record again and tries the restart
        /// again.</summary>
        internal static bool RestartRefused(PairResult r, bool restarted)
        {
            if (restarted) return false;
            r.Error = "radio-not-restarted";
            return true;
        }

        /// <summary>The log's line when a controller was forgotten and the
        /// radio was not restarted, which is what disconnects it.</summary>
        private const string StaysConnected =
            "Bluetooth was not restarted, so a controller that is connected now stays connected until it is turned off.";

        private bool EnsureWinUsbBound(CancellationToken ct) => Ds3DriverInstaller.EnsureWinUsbBound(_log, ct);
        private bool CycleRadio() => Ds3DriverInstaller.CycleBluetoothRadio(_log);

        // ── helpers ─────────────────────────────────────────────────────────────

        private static string Hex(byte[] b, char? sep)
        {
            var sb = new System.Text.StringBuilder(b.Length * 3);
            for (int i = 0; i < b.Length; i++)
            {
                if (i > 0 && sep.HasValue) sb.Append(sep.Value);
                sb.Append(b[i].ToString("X2"));
            }
            return sb.ToString();
        }

        private static string FindInterfacePath(Guid ifGuid, string pidPathToken)
        {
            IntPtr set = SetupDiGetClassDevs(ref ifGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set == INVALID_HANDLE) return null;
            var did = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            try
            {
                for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref ifGuid, i, ref did); i++)
                {
                    // ACTIVE only: a registration persists in the registry
                    // after the driver changes, and DIGCF_PRESENT filters by
                    // DEVICE presence, not by interface state. A stale
                    // registration on a pad now riding HidUsb enumerates
                    // here and hands back a path whose transfers die with
                    // ERROR_GEN_FAILURE (#285).
                    if ((did.Flags & SPINT_ACTIVE) == 0) continue;
                    int req = 0;
                    SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, ref req, IntPtr.Zero);
                    IntPtr det = Marshal.AllocHGlobal(req);
                    try
                    {
                        Marshal.WriteInt32(det, IntPtr.Size == 8 ? 8 : 6);
                        if (SetupDiGetDeviceInterfaceDetail(set, ref did, det, req, ref req, IntPtr.Zero))
                        {
                            string p = Marshal.PtrToStringUni(det + 4);
                            if (p != null && p.IndexOf(pidPathToken,
                                    StringComparison.OrdinalIgnoreCase) >= 0)
                                return p;
                        }
                    }
                    finally { Marshal.FreeHGlobal(det); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return null;
        }

        // ── P/Invoke ────────────────────────────────────────────────────────────

        private static readonly IntPtr INVALID_HANDLE = new IntPtr(-1);
        private const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000, FILE_SHARE_RW = 3, OPEN_EXISTING = 3, FILE_FLAG_OVERLAPPED = 0x40000000;
        private const int DIGCF_PRESENT = 0x2, DIGCF_DEVICEINTERFACE = 0x10, SPINT_ACTIVE = 0x1;

        [StructLayout(LayoutKind.Sequential)] private struct BLUETOOTH_FIND_RADIO_PARAMS { public uint dwSize; }
        [StructLayout(LayoutKind.Sequential)] private struct BLUETOOTH_ADDRESS { public ulong ullLong; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct BLUETOOTH_RADIO_INFO
        {
            public uint dwSize; public BLUETOOTH_ADDRESS address;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string szName;
            public uint ulClassofDevice; public ushort lmpSubversion; public ushort manufacturer;
        }
        [DllImport("bthprops.cpl", SetLastError = true)] private static extern IntPtr BluetoothFindFirstRadio(ref BLUETOOTH_FIND_RADIO_PARAMS p, out IntPtr phRadio);
        [DllImport("bthprops.cpl", SetLastError = true)] private static extern bool BluetoothFindRadioClose(IntPtr hFind);
        [DllImport("bthprops.cpl")] private static extern uint BluetoothGetRadioInfo(IntPtr hRadio, ref BLUETOOTH_RADIO_INFO info);

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct WINUSB_SETUP_PACKET { public byte RequestType; public byte Request; public ushort Value; public ushort Index; public ushort Length; }
        [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
        [DllImport("hid.dll", SetLastError = true)] private static extern bool HidD_GetFeature(IntPtr h, byte[] buf, int len);
        [DllImport("hid.dll", SetLastError = true)] private static extern bool HidD_SetFeature(IntPtr h, byte[] buf, int len);

        [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_Initialize(IntPtr dev, out IntPtr ifh);
        [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_Free(IntPtr ifh);
        [DllImport("winusb.dll", SetLastError = true)]
        private static extern bool WinUsb_ControlTransfer(IntPtr ifh, WINUSB_SETUP_PACKET setup, byte[] buf, uint len, out uint moved, IntPtr ov);
        [DllImport("winusb.dll", SetLastError = true)]
        private static extern bool WinUsb_GetDescriptor(IntPtr ifh, byte type, byte index, ushort langId, byte[] buf, uint len, out uint transferred);

        [StructLayout(LayoutKind.Sequential)] private struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr w, int f);
        [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int i, ref SP_DEVICE_INTERFACE_DATA data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr s, ref SP_DEVICE_INTERFACE_DATA d, IntPtr det, int ds, ref int req, IntPtr di);
        [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")] private static extern IntPtr CreateFileNative(string n, uint a, uint s, IntPtr sa, uint d, uint f, IntPtr t);

        /// <summary>The one way the ceremony opens a controller: a DualShock
        /// 3 or Navigation controller's WinUSB interface, a PS Move's HID
        /// collection. Its writes store a host address in the pad. The test
        /// host opens none (Ds3DriverInstaller.OffLimitsForTest) and is
        /// answered a failed open.</summary>
        private static IntPtr CreateFile(string n, uint a, uint s, IntPtr sa, uint d, uint f, IntPtr t)
            => Ds3DriverInstaller.OffLimitsForTest ? INVALID_HANDLE : CreateFileNative(n, a, s, sa, d, f, t);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr h);
    }
}
