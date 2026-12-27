using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Resources.Strings;
using SDL3;
using static SDL3.SDL;

namespace PadForge.Common.Input
{
    public partial class InputManager
    {
        // ─────────────────────────────────────────────
        //  Step 1: UpdateDevices
        //  Enumerates SDL joystick, keyboard, and mouse devices,
        //  opens newly connected devices, marks disconnected devices as offline.
        //
        //  All controllers (including Xbox/XInput) are handled via SDL3.
        //  PadForge's own virtual controllers (HIDMaestro in v3, plus any
        //  v2 ViGEm residue) are detected and filtered out.
        // ─────────────────────────────────────────────

        /// <summary>
        /// SDL instance IDs that we have already opened (joysticks), each with
        /// the wrapper opened for it. Used to detect new vs. already-known
        /// devices. The wrapper reference lets the disconnect sweep dispose an
        /// orphan whose UserDevice no longer points at it (UI Remove, or a
        /// replug rebind that swapped ud.Device to a fresh wrapper) instead of
        /// leaving its SDL handles to the GC finalizer racing the poll loop.
        /// SDL3: instance IDs are uint (0 = invalid).
        /// </summary>
        private readonly Dictionary<uint, SdlDeviceWrapper> _openedSdlInstanceIds = new Dictionary<uint, SdlDeviceWrapper>();

        // SDL instance IDs identified as OUR OWN HM virtuals and rejected
        // by the self-readback guard. Kept so each enumeration pass skips
        // them instead of re-opening and re-probing every 2 s. SDL instance
        // IDs are unique per connection so a REAL device never inherits a
        // suppressed id. An id rejected on its place under the emulated host
        // controller alone is opened again once no persona of its ids is in
        // scope, while its device is still in the device tree
        // (SelfVirtualSuppressions.ReleaseLapsed).
        private readonly SelfVirtualSuppressions _suppressedSelfVirtualIds = new();

        /// <summary>
        /// First-observed tick (UTC) per SDL instance ID for which the
        /// device has either vanished from SDL_GetJoysticks or reported
        /// IsAttached=false. Used by Phase 2 to debounce transient drops.
        /// The xinputhid slot-assignment pass during virtual creation can
        /// briefly make a physical controller look disconnected on one
        /// poll cycle. Calling MarkDeviceOffline on that first cycle nulls
        /// out ud.Device and freezes the Devices-page preview (S2 violation).
        /// We only mark offline after the device has been missing for the
        /// full debounce window.
        /// </summary>
        private readonly Dictionary<uint, DateTime> _sdlDisconnectCandidateSince = new();

        /// <summary>Debounce window in ms before a transient SDL drop is treated
        /// as a real disconnect. Chosen to be longer than the worst-case
        /// xinputhid reshuffle that a HIDMaestro virtual creation can induce
        /// on a coexisting physical Xbox (observed up to a few hundred ms on
        /// a BT-paired Series controller), short enough that a real unplug
        /// / pair-disconnect still surfaces to the UI quickly.</summary>
        private const int SdlDisconnectDebounceMs = 2000;

        /// <summary>The device pass's workers, one per place this file hands
        /// work to the thread pool.</summary>
        internal enum SweepSite
        {
            RawInput, FlydigiWatch, FlydigiArrival, Midi, MidiRestart, Mic, VoiceStart, Headset, Handheld, Analog,
        }

        /// <summary>Whether the PADFORGE_DIAG bench variable is set. Only
        /// then are the workers counted and the count written. Tests set
        /// it.</summary>
        internal static bool CountSweeps =
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PADFORGE_DIAG"));

        private readonly int[] _sweepStarts = new int[Enum.GetValues<SweepSite>().Length];
        private long _sweepCountSince = -1;

        /// <summary>A worker of <paramref name="site"/> is handed to the pool.
        /// One test of a static field with the bench variable unset.</summary>
        internal void CountSweep(SweepSite site)
        {
            if (CountSweeps) Interlocked.Increment(ref _sweepStarts[(int)site]);
        }

        /// <summary>The workers handed to the pool since the last line, one
        /// line each 10 s or more, from the device pass, under PADFORGE_DIAG
        /// alone. The line written, or null.</summary>
        internal string WriteSweepCounts(long now)
        {
            if (!CountSweeps) return null;
            if (_sweepCountSince < 0) { _sweepCountSince = now; return null; }
            if (now - _sweepCountSince < 10_000) return null;
            var line = new System.Text.StringBuilder("SWEEPS in ");
            line.Append(now - _sweepCountSince).Append(" ms:");
            foreach (SweepSite site in Enum.GetValues<SweepSite>())
                line.Append(' ').Append(site).Append('=').Append(Interlocked.Exchange(ref _sweepStarts[(int)site], 0));
            _sweepCountSince = now;
            string text = line.ToString();
            Engine.SdlDiagLog.WriteLine(text);
            return text;
        }

        // Keyboard/mouse tracking moved to _openedKeyboardHandles / _openedMouseHandles
        // (Raw Input IntPtr handles instead of SDL uint IDs).

        // ── Async Raw Input enumeration ──
        // Raw Input keyboard/mouse enumeration is expensive (CreateFile +
        // HidD_GetAttributes + registry per device). Running it off the
        // polling thread eliminates the ~2-5ms spike every 2 seconds.
        private volatile bool _rawInputEnumPending;
        private volatile bool _rawInputEnumRunning;
        private RawInputListener.DeviceInfo[] _cachedKeyboards;
        private RawInputListener.DeviceInfo[] _cachedMice;
        private RawInputListener.DeviceInfo[] _cachedConsumerControls;
        private readonly object _rawInputCacheLock = new object();

        /// <summary>A rescan time for a gate that walks only after a device
        /// change: the time since its last walk never reaches it.</summary>
        internal const long OnlyOnDeviceChanges = long.MaxValue;

        /// <summary>The list opens every keyboard, mouse and Consumer Control
        /// collection and reads each one's name and ids. A device comes and
        /// goes as a device change the main window counts, so the list is read
        /// on the first pass, on every pass for the gate's settle window after
        /// a change, and on the next pass after a list that failed. With
        /// nothing changed only Raw Input's handles are read, on the old
        /// 15 s timer (<see cref="_rawInputTimed"/>), and the lists only when
        /// those moved. The passes between reconcile the last lists again, as
        /// a fresh list of the same devices did.</summary>
        private readonly DeviceScanGate _rawInputScan = new(OnlyOnDeviceChanges);
        /// <summary>The gate's ask, made once, so a device pass allocates
        /// nothing for it.</summary>
        private Func<bool> _rawInputGateAsk;
        private volatile bool _rawInputListAgain;

        /// <summary>The 15 s timer the lists were read on before, asked on
        /// the same passes the gate is, so its looks fall where the old reads
        /// did. Such a look reads only Raw Input's handles
        /// (<see cref="RawInputListener.ReadHandles"/>), and reads the lists
        /// in full when they differ from the last full read's, or a listed
        /// device's path or name did not read. A Raw Input entry that settles after
        /// every device change's settle window is found when it was before.</summary>
        private readonly DeviceScanGate _rawInputTimed = new(15000);
        private Func<bool> _rawInputTimedAsk;

        /// <summary>The handles of the last full read, the worker's.</summary>
        private readonly List<(long Handle, uint Type, bool Claimed)> _rawInputHandles = new();
        private bool _rawInputHandlesKnown;

        /// <summary>Test seam: reads the handles in place of Raw Input.</summary>
        internal Func<List<(long Handle, uint Type, bool Claimed)>, bool> RawInputHandlesSeam;

        /// <summary>Test seam: the full read in place of
        /// <see cref="ListRawInput"/>, true when every kind was listed.</summary>
        internal Func<bool> RawInputListSeam;

        /// <summary>What a pass does with the Raw Input lists.</summary>
        internal enum RawInputLook
        {
            /// <summary>Reconcile the last lists again.</summary>
            None,
            /// <summary>Read the handles, and the lists when they moved.</summary>
            Handles,
            /// <summary>Read the lists.</summary>
            List,
        }

        /// <summary>What this pass does with the Raw Input lists. Neither
        /// gate is asked while a failed list asks for a read, as the old
        /// timer was not, since a yes counts as the walk. Otherwise both are
        /// asked, so the timer walks as it did.</summary>
        internal static RawInputLook RawInputLookDue(bool again, Func<bool> changed, Func<bool> timed)
        {
            if (again) return RawInputLook.List;
            bool c = changed();
            bool t = timed();
            return c ? RawInputLook.List : t ? RawInputLook.Handles : RawInputLook.None;
        }

        /// <summary>Whether a timed look reads the lists in full: the handles
        /// could not be read, no full read recorded any, they moved since,
        /// or a listed device's path or name did not read.</summary>
        internal static bool RawInputListMoved(bool read, bool known,
            List<(long Handle, uint Type, bool Claimed)> now, List<(long Handle, uint Type, bool Claimed)> last, bool entryUnread)
        {
            if (!read || !known || entryUnread || now.Count != last.Count) return true;
            for (int i = 0; i < now.Count; i++)
                if (now[i] != last[i]) return true;
            return false;
        }

        /// <summary>A worker's look at Raw Input: the handles first, then
        /// the full lists unless a timed look found nothing moved, in which
        /// case the last lists are reconciled again, as a full read of the
        /// same devices did.</summary>
        internal void LookAtRawInput(bool timed)
        {
            var now = new List<(long Handle, uint Type, bool Claimed)>();
            bool read = (RawInputHandlesSeam ?? RawInputListener.ReadHandles)(now);
            if (timed && !RawInputListMoved(read, _rawInputHandlesKnown, now, _rawInputHandles, RawInputEntryUnread()))
            {
                lock (_rawInputCacheLock) _rawInputEnumPending = true;
                return;
            }
            bool whole = RawInputListSeam?.Invoke() ?? ListRawInput();
            _rawInputHandles.Clear();
            if (read) _rawInputHandles.AddRange(now);
            _rawInputHandlesKnown = read && whole;
        }

        /// <summary>Whether a listed device came with no path read, or with
        /// the generic name the name read falls back to, which the full read
        /// that the 15 s timer made before read again.</summary>
        private bool RawInputEntryUnread()
        {
            lock (_rawInputCacheLock)
            {
                foreach (var list in new[] { _cachedKeyboards, _cachedMice, _cachedConsumerControls })
                {
                    if (list == null) return true;
                    for (int i = 1; i < list.Length; i++)
                        if (string.IsNullOrEmpty(list[i].DevicePath) || list[i].NameIsFallback) return true;
                }
            }
            return false;
        }

        // Whether the cached keyboards and mice came from a list Raw Input
        // handed over whole.
        private bool _keyboardsListed, _miceListed;

        /// <summary>One enumeration of the Raw Input keyboards, mice and
        /// Consumer Control collections into the cache, which Step 1 takes
        /// on its next cycle. A worker's. A list call that failed (a device
        /// arriving between the count and the fill fails the fill) leaves
        /// that kind's last list in place: the aggregate alone would take
        /// every device of the kind as unplugged.</summary>
        internal bool ListRawInput()
        {
            var kb = RawInputListener.EnumerateKeyboards(out bool kbListed);
            var ms = RawInputListener.EnumerateMice(out bool msListed);
            var cc = RawInputListener.EnumerateConsumerControls(out bool ccListed);
            if (!kbListed || !msListed || !ccListed) _rawInputListAgain = true;
            if (!kbListed && !msListed && !ccListed) return false;
            lock (_rawInputCacheLock)
            {
                if (kbListed) { _cachedKeyboards = kb; _keyboardsListed = true; }
                if (msListed) { _cachedMice = ms; _miceListed = true; }
                if (ccListed) _cachedConsumerControls = cc;
                _rawInputEnumPending = true;
            }
            return kbListed && msListed && ccListed;
        }

        /// <summary>The keyboards and mice of the engine's last Raw Input
        /// list, read after each device change (<see cref="_rawInputScan"/>),
        /// or null before a list of both was read whole.</summary>
        internal (RawInputListener.DeviceInfo[] Keyboards, RawInputListener.DeviceInfo[] Mice)? RawInputLists
        {
            get
            {
                lock (_rawInputCacheLock)
                    return _keyboardsListed && _miceListed && _cachedKeyboards != null && _cachedMice != null
                        ? (_cachedKeyboards, _cachedMice) : null;
            }
        }

        /// <summary>Test seam: the lists as a read of Raw Input left them.</summary>
        internal void SetRawInputListsForTest(RawInputListener.DeviceInfo[] keyboards, RawInputListener.DeviceInfo[] mice)
        {
            lock (_rawInputCacheLock)
            {
                _cachedKeyboards = keyboards;
                _cachedMice = mice;
                _cachedConsumerControls = Array.Empty<RawInputListener.DeviceInfo>();
                _keyboardsListed = _miceListed = true;
            }
        }

        /// <summary>Reads again the objects of each open joystick whose
        /// relative values Raw Input's pump had not read when it opened
        /// (SdlDeviceWrapper.RelativeAxesUnread), once the pump has. True
        /// when one changed.</summary>
        private bool ReadRelativeAxesAgain()
        {
            var devices = SettingsManager.UserDevices;
            if (devices == null) return false;
            List<UserDevice> ready = null;
            lock (devices.SyncRoot)
            {
                foreach (var ud in devices.Items)
                    if (ud != null && ud.IsOnline && ud.Device is SdlDeviceWrapper wrapper && wrapper.RelativeAxesUnread
                        && PadForge.Engine.Common.RelativeHidAxes.IsKnown(wrapper.SdlDevicePath))
                        (ready ??= new List<UserDevice>()).Add(ud);
            }
            if (ready == null) return false;
            foreach (var ud in ready)
            {
                try
                {
                    if (ud.Device is SdlDeviceWrapper wrapper) ud.LoadFromSdlDevice(wrapper);
                }
                catch (Exception ex)
                {
                    RaiseDeviceError("Error reading a controller's relative axes again", ex);
                }
            }
            return true;
        }

        /// <summary>A joystick that arrives for a row still online under
        /// another wrapper takes the row over with no offline edge, so the
        /// row's click debounce and swipe travel are dropped here as on one
        /// (#622). The click held under the old joystick plays no press or
        /// release click under the new one.</summary>
        internal void ForgetHapticsOfARowTakenOver(UserDevice ud, ISdlInputDevice wrapper)
        {
            if (ud.IsOnline && ud.Device != null && !ReferenceEquals(ud.Device, wrapper))
                ForgetTouchpadHaptics(ud.InstanceGuid);
        }

        /// <summary>
        /// Step 1: Enumerate all connected SDL joystick devices.
        ///
        /// SDL3 change: uses SDL_GetJoysticks() returning an array of instance IDs
        /// instead of SDL_NumJoysticks() + device-index-based enumeration.
        ///
        /// For each device found by SDL:
        ///   - If not yet opened: open it, create/update a UserDevice record, mark online
        ///   - If already opened: verify it's still attached
        ///
        /// For each previously opened device not found in current enumeration:
        ///   - Mark offline, close SDL handle
        ///
        /// Fires <see cref="DevicesUpdated"/> if the device list changed.
        /// </summary>
        private void UpdateDevices()
        {
            if (!_sdlInitialized)
                return;

            // No wait for App.OrphanSweepTask. The SDL3 fork filters
            // HIDMaestro HIDs out of enumeration whether or not the prior
            // session's kernel cleanup has finished, so we can enumerate
            // immediately. Blocking the polling thread on the sweep was
            // what pinned startup at 90+ seconds when stale virtuals
            // lingered from a force-killed previous session.

            bool changed = false;
            long enumerationBegan = Environment.TickCount64;
            WriteSweepCounts(enumerationBegan);

            // SDL3: Get array of instance IDs for all connected joysticks.
            uint[] joystickIds = SDL_GetJoysticks();

            // Build a set of instance IDs currently visible to SDL.
            var currentInstanceIds = new HashSet<uint>(joystickIds);

            // A device passed over on its USB/IP ancestry alone is opened
            // again below once no persona of its ids is in scope and it is
            // still in the device tree: a real pad attached that way while
            // one was live is read from then on. A device SDL reads under a
            // HID interface path is passed over that way, and so is an
            // XInput#N joystick, walked from the interface behind its
            // number. Under the emulated host controller the forks let
            // either reach Step 1 only where HIDMaestro has not stamped
            // it. The guard's header in InputManager.Step1.UsbipVhciGuard.cs
            // says what SDL lists under a stamped one, and by which
            // backends.
            var probeAgain = _suppressedSelfVirtualIds.ReleaseLapsed(currentInstanceIds, Environment.TickCount64);
            if (probeAgain != null)
            {
                foreach (uint released in probeAgain)
                    Engine.SdlDiagLog.WriteLine($"DEV self-virtual released SDL#{released}: no persona of its ids in scope");
            }

            // --- Phase 1: Open newly connected devices ---
            foreach (uint instanceId in joystickIds)
            {
                try
                {
                    // Skip devices we already have open (by SDL instance ID).
                    // This is more reliable than GUID matching because serial-based
                    // GUIDs aren't available until after the device is opened.
                    if (_openedSdlInstanceIds.ContainsKey(instanceId))
                        continue;

                    // Previously rejected self-virtual: don't reopen it on
                    // every enumeration pass.
                    if (_suppressedSelfVirtualIds.Contains(instanceId))
                        continue;

                    // A controller database row for a controller nothing
                    // else reads as a gamepad goes to SDL before the open,
                    // which asks SDL whether the joystick is one (#600).
                    // A row used for the first time is marked once the
                    // device is kept, below.
                    string databaseRowFirstUsed = OfferControllerDatabaseRow(instanceId);

                    // Open the device by instance ID. The SDL3 fork already
                    // dropped HIDMaestro HIDs from hid_enumerate, and the
                    // OpenXInput fork's xinput1_4.dll never gives a HIDMaestro
                    // XUSB interface an XInput slot, so an instance ID that
                    // reaches here should be a real device. The self-readback
                    // guard below catches the ones that slip past both.
                    var wrapper = new SdlDeviceWrapper();
                    if (!wrapper.Open(instanceId))
                    {
                        wrapper.Dispose();
                        continue;
                    }

                    // Self-readback guard (2026-07-20): PadForge must NEVER
                    // open its own HM virtuals. The fork-side enumeration
                    // filter and the cloak both exist, but a driver upgrade
                    // recreates the virtual devnodes with fresh instance
                    // paths and can slip past both (observed live: the SDL
                    // switch driver then FIGHTS the virtual Switch Pro's
                    // protocol responder, cyclically resetting its inputs
                    // and interleaving rumble). The serial and the path
                    // miss most of them: SDL's HIDAPI drivers overwrite the
                    // hid-level "HM-CTL-<n>" serial with the fabricated MAC
                    // during their identity handshake, a profile can give
                    // a real pad's serial instead (HIDMaestro 2.4.4), and
                    // non-Xbox virtuals' interface paths carry no
                    // HIDMAESTRO marker (the fork filter reads DEVPKEY
                    // hardware IDs for that reason). So the guard reads
                    // those too: a HIDMaestro
                    // hardware id on the device's own node or on one above
                    // it, other than the usbip host controller's stamp,
                    // marks a controller on HIDMaestro's own driver
                    // whatever its serial and its path. The fork
                    // enumeration filter remains the primary defense. A
                    // joystick of the XInput backend has no serial and a
                    // path that names no device node, so its walk starts at
                    // the interface OpenXInput says serves its number.
                    // PassOver makes the test, those three markers and the
                    // composite personas' ancestry walk, which also reads a
                    // persona's own USB serial, and records the id it
                    // rejects. A joystick whose number OpenXInput was busy
                    // with is closed unrecorded, for the next sweep to ask
                    // about again.
                    if (_suppressedSelfVirtualIds.PassOver(instanceId, wrapper.SerialNumber,
                            wrapper.DevicePath, wrapper.VendorId, wrapper.ProductId))
                    {
                        wrapper.Dispose();
                        continue;
                    }

                    Debug.WriteLine($"[Step1] Accepted device: SDL#{instanceId} VID={wrapper.VendorId:X4} PID={wrapper.ProductId:X4} path={wrapper.DevicePath} name={wrapper.Name}");
                    Engine.SdlDiagLog.WriteLine($"DEV + SDL#{instanceId} {wrapper.VendorId:X4}:{wrapper.ProductId:X4} {wrapper.Name} backend={wrapper.Backend} type={wrapper.JoystickType} path={wrapper.DevicePath}");
                    // A Logitech wheel with several modes that arrives in its
                    // Driving Force mode, or a G923 in its PlayStation mode,
                    // is told to switch to its native mode, as new-lg4ff does
                    // when it probes one. It then comes back as its own model.
                    if (LogitechRawHidWriter.SwitchToNativeMode(wrapper.DevicePath, wrapper.VendorId,
                            wrapper.ProductId, wrapper.ProductVersion))
                        Engine.SdlDiagLog.WriteLine($"DEV LOGITECH {wrapper.ProductId:X4} bcdDevice {wrapper.ProductVersion:X4}: sent the switch to its native mode");
                    if (FlydigiServiceWatch.IsFlydigiDevice(wrapper.VendorId, wrapper.ProductId))
                    {
                        // #395: the one party PadForge cannot see is Flydigi's
                        // service, so every arrival records whether it runs and
                        // whether it can reach this pad (hiding inactive, or
                        // whitelisted), beside SDL's own driver-outcome line.
                        RecordFlydigiArrival(wrapper.VendorId, wrapper.ProductId, instanceId, wrapper.Backend, wrapper.DevicePath,
                            HidHideController.DescribeReach("SpaceStationService.exe", "GameControllerService.exe"));
                    }

                    UserDevice ud = FindOrCreateUserDevice(wrapper.InstanceGuid, wrapper.ProductGuid,
                        currentInstanceIds, wrapper.SerialNumber, wrapper.PathInstanceGuid);

                    // Same-serial twin (owner-approved 2026-07-25): the
                    // resolver bound this connection to a row whose
                    // identity differs from the wrapper's serial-derived
                    // GUID (an adopted or rebound twin row keeping its
                    // persisted identity, or a first-ever minted one).
                    // The wrapper must carry that identity BEFORE
                    // LoadFromSdlDevice, which stamps the row's
                    // InstanceGuid from the wrapper.
                    if (ud.InstanceGuid != wrapper.InstanceGuid)
                        wrapper.OverrideInstanceGuid(ud.InstanceGuid);

                    ForgetHapticsOfARowTakenOver(ud, wrapper);

                    // Populate from the SDL device.
                    ud.LoadFromSdlDevice(wrapper);
                    ud.IsOnline = true;
                    // A DualShock 3's gyro calibration names the pad (#474).
                    Ds3UnitIdentity.Prime(ud);

                    // Track the SDL instance ID with its wrapper.
                    _openedSdlInstanceIds[wrapper.SdlInstanceId] = wrapper;
                    MarkControllerDatabaseRowInUse(databaseRowFirstUsed);
                    // A row of the user's this device owes a remap for (#600).
                    NoteUserRowOpened(ud, wrapper);

                    MarkChanged(ref changed);
                }
                catch (Exception ex)
                {
                    RaiseDeviceError($"Error opening device (instance {instanceId})", ex);
                }
            }

            // A joystick opened before Raw Input's pump had read it lists no
            // relative value DirectInput left out (#600). Once the pump has
            // read it, its objects are read again, here on the sweep, which
            // lists no device to do it.
            changed |= ReadRelativeAxesAgain();

            // --- Phase 1b/1c: Consume cached keyboard/mouse results ---
            // Raw Input enumeration runs on a background thread to avoid
            // blocking the polling loop with expensive CreateFile/HID I/O.
            // On the first cycle, run synchronously so devices are available
            // immediately at startup.
            if (_cachedKeyboards == null)
            {
                // First call runs synchronous so devices are ready before Step 2.
                // A list that failed here holds only the aggregates, which
                // takes no device as unplugged: none is open yet.
                lock (_rawInputCacheLock)
                {
                    _cachedKeyboards = RawInputListener.EnumerateKeyboards(out _keyboardsListed);
                    _cachedMice = RawInputListener.EnumerateMice(out _miceListed);
                    _cachedConsumerControls = RawInputListener.EnumerateConsumerControls(out _);
                }
                _rawInputEnumPending = true;
            }

            if (_rawInputEnumPending)
            {
                RawInputListener.DeviceInfo[] keyboards, mice, consumers;
                lock (_rawInputCacheLock)
                {
                    keyboards = _cachedKeyboards;
                    mice = _cachedMice;
                    consumers = _cachedConsumerControls;
                    _rawInputEnumPending = false;
                }

                changed |= EnumerateKeyboards(keyboards);
                changed |= EnumerateMice(mice);
                changed |= EnumerateConsumerControls(consumers);
                changed |= DetectDisconnectedHandles(_openedKeyboardHandles, keyboards);
                changed |= DetectDisconnectedHandles(_openedMouseHandles, mice);
                changed |= DetectDisconnectedHandles(_openedConsumerHandles, consumers);
            }

            // Kick off the next async enumeration, when one is due, so
            // results are ready by the next 2-second UpdateDevices cycle.
            if (!_rawInputEnumRunning)
            {
                var look = RawInputLookDue(_rawInputListAgain, _rawInputGateAsk ??= () => _rawInputScan.Due(Environment.TickCount64),
                    _rawInputTimedAsk ??= () => _rawInputTimed.Due(Environment.TickCount64));
                if (look != RawInputLook.None)
                {
                    _rawInputListAgain = false;
                    _rawInputEnumRunning = true;
                    bool timedLook = look == RawInputLook.Handles;
                    CountSweep(SweepSite.RawInput);
                    Task.Run(() =>
                    {
                        try { LookAtRawInput(timedLook); }
                        catch { _rawInputListAgain = true; /* best effort: the next cycle retries */ }
                        finally { _rawInputEnumRunning = false; }
                    });
                }
                else
                {
                    // The last lists again: a row removed from the Devices
                    // page comes back on the next pass, as before.
                    _rawInputEnumPending = true;
                }
            }

            UpdateTabletDevices(ref changed);

            // --- Phase 1d: Precision Touchpads (per-hardware device) ---
            if (_ptpReader != null && _ptpReader.IsAvailable)
            {
                var ptpDevices = _ptpReader.GetDevices();
                var currentPtpHandles = new HashSet<IntPtr>();

                foreach (var (handle, name, path, vid, pid) in ptpDevices)
                {
                    currentPtpHandles.Add(handle);
                    var guid = SdlDeviceWrapper.BuildInstanceGuid(path, vid, pid, 0);

                    // If the user removed this device from the Devices page,
                    // the handle is still tracked but the UserDevice is gone.
                    // Reset tracking so it gets recreated.
                    if (_openedPtpHandles.Contains(handle) &&
                        FindFirstDeviceByInstanceGuid(guid) == null)
                    {
                        _openedPtpHandles.Remove(handle);
                    }

                    if (!_openedPtpHandles.Contains(handle))
                    {
                        UserDevice ud = FindOrCreateUserDevice(guid);
                        ud.LoadInstance(guid, name, guid, name);
                        ud.LoadCapabilities(0, 0, 0, InputDeviceType.Touchpad);
                        ud.DevicePath = path;
                        ud.VendorId = vid;
                        ud.ProdId = pid;
                        ud.IsOnline = true;
                        ud.HasTouchpad = true;
                        _openedPtpHandles.Add(handle);
                        _ptpHandleToGuid[handle] = guid;
                        MarkChanged(ref changed, "ptp", $"+ {name} {vid:X4}:{pid:X4}");
                    }
                }

                // Detect disconnected PTP devices. A touchpad PadForge
                // starts or stops reading alone changes its handle and keeps
                // its ID (TouchpadCapture), so a handle that left takes its
                // row offline only when no current handle serves that row.
                var currentPtpGuids = new HashSet<Guid>();
                foreach (var h in currentPtpHandles)
                    if (_ptpHandleToGuid.TryGetValue(h, out var servedGuid)) currentPtpGuids.Add(servedGuid);
                var disconnected = new List<IntPtr>();
                foreach (var h in _openedPtpHandles)
                {
                    if (!currentPtpHandles.Contains(h))
                    {
                        if (_ptpHandleToGuid.TryGetValue(h, out var guid))
                        {
                            var ud = currentPtpGuids.Contains(guid) ? null : FindFirstDeviceByInstanceGuid(guid);
                            if (ud != null)
                            {
                                ud.IsOnline = false;
                                // Same neutralize the MIDI and NFC removal
                                // paths perform. A click-bar press or a mapped
                                // contact asserted when the touchpad vanished
                                // stayed stamped on the slot's combined output,
                                // because Step 3 keeps the last OutputState for
                                // an offline device.
                                NeutralizeMappedOutputsFor(ud);
                            }
                            _ptpHandleToGuid.Remove(h);
                        }
                        disconnected.Add(h);
                        MarkChanged(ref changed, "ptp", $"- handle=0x{h.ToInt64():X}");
                    }
                }
                foreach (var h in disconnected)
                    _openedPtpHandles.Remove(h);

                // "All Touchpads (Merged)" aggregate device. Always present when PTP is available.
                // Reset flag if the user removed the merged device from the Devices page.
                if (_ptpMergedCreated && FindFirstDeviceByInstanceGuid(PtpMergedGuid) == null)
                    _ptpMergedCreated = false;

                if (!_ptpMergedCreated)
                {
                    UserDevice mergedUd = FindOrCreateUserDevice(PtpMergedGuid);
                    mergedUd.LoadInstance(PtpMergedGuid,
                        Strings.Instance.Devices_AllTouchpadsMerged,
                        PtpMergedGuid,
                        Strings.Instance.Devices_AllTouchpadsMerged);
                    mergedUd.LoadCapabilities(0, 0, 0, InputDeviceType.Touchpad);
                    mergedUd.DevicePath = "aggregate://touchpads";
                    mergedUd.IsOnline = true;
                    mergedUd.HasTouchpad = true;
                    _ptpMergedCreated = true;
                    MarkChanged(ref changed, "ptp", "+ merged touchpads");
                }
                // PTP claims the digitizer collection, which causes Windows to
                // send synthetic mouse WM_INPUT with hDevice=0 instead of the
                // original per-device handle. Redirect all mouse wrappers that
                // share hardware with a PTP device to IntPtr.Zero.
                // Only redirect mice that share hardware with a PTP device
                // (same VID/PID = same physical chip, different HID collection).
                // Retry each cycle until at least one redirect succeeds, since
                // PTP device VID/PID isn't known until first touchpad contact.
                if (!_ptpMouseRedirected && ptpDevices.Length > 0)
                {
                    var ptpVidPids = new HashSet<(ushort, ushort)>();
                    foreach (var (_, _, _, vid, pid) in ptpDevices)
                    {
                        if (vid != 0 || pid != 0)
                            ptpVidPids.Add((vid, pid));
                    }

                    if (ptpVidPids.Count > 0)
                    {
                        var devices = SettingsManager.UserDevices;
                        if (devices != null)
                        {
                            lock (devices.SyncRoot)
                            {
                                foreach (var ud in devices.Items)
                                {
                                    if (ud.IsOnline && ud.Device is SdlMouseWrapper mw &&
                                        mw.RawInputHandle != IntPtr.Zero &&
                                        mw.RawInputHandle != RawInputListener.AggregateMouseHandle &&
                                        ptpVidPids.Contains((ud.VendorId, ud.ProdId)))
                                    {
                                        mw.UpdateHandle(IntPtr.Zero);
                                        _ptpMouseRedirected = true;
                                    }
                                }
                            }
                        }
                    }
                }
            }
            else if (_ptpMergedCreated)
            {
                var mergedUd = FindFirstDeviceByInstanceGuid(PtpMergedGuid);
                if (mergedUd != null)
                {
                    mergedUd.IsOnline = false;
                    // This one fires on a live config change (merging turned
                    // off), not just at shutdown, so a held input on the merged
                    // surface would latch on the slot exactly as above.
                    NeutralizeMappedOutputsFor(mergedUd);
                }
                _ptpMergedCreated = false;
                MarkChanged(ref changed, "ptp", "- merged touchpads");
            }

            // --- Phase 1d2: the mouse rows of touchpads PadForge reads alone ---
            UpdateTouchpadMouseRows(ref changed);

            // --- Phase 1e: MIDI input endpoints (issue #128) ---
            changed |= UpdateMidiInputDevices();

            // --- Phase 1f: NFC PC/SC readers (issue #150) ---
            changed |= UpdateNfcReaderDevices();

            // --- Phase 1f2: standalone microphones as input devices (issue #317) ---
            changed |= UpdateMicrophoneDevices();

            // --- Phase 1g: Sony headset head trackers (issue #188) ---
            changed |= UpdateHeadsetMotionDevices();

            // --- Phase 1h: handheld PC hidden buttons + system motion (issue #343) ---
            changed |= UpdateHandheldDevices();

            // --- Phase 1i: head tracker, OpenTrack UDP + FreeTrack (issue #355) ---
            changed |= UpdateHeadTrackerDevice();
            // --- Phase 1i2: game telemetry, UDP + Assetto Corsa's shared memory (issue #531) ---
            changed |= UpdateGameTelemetryDevice();
            // --- Phase 1i3: a Twitch channel's chat (issue #555) ---
            changed |= UpdateTwitchChatDevice();
            changed |= UpdateLogitechGKeysDevice();
            // --- Phase 1j2: the keyboard screens, a row each (issue #519) ---
            changed |= UpdateKeyboardScreenDevices();
            // --- Phase 1j3: Novint Falcons through Force Dimension's library (issue #521) ---
            changed |= UpdateFalconDevices();

            // --- Phase 1m: vendor rows and unit rows for peripheral outputs (issue #494) ---
            changed |= UpdatePeripheralRows();

            // --- Phase 1n: TouchSense mice bound to WinUSB (issue #494) ---
            UpdateTouchSenseMice(ref changed);

            // --- Phase 1o: keyboards bound to WinUSB (issue #549) ---
            UpdateWinUsbKeyboards(ref changed);

            // --- Phase 1k: analog keyboards (issue #468) ---
            changed |= UpdateAnalogKeyboardDevices();

            // --- Phase 1l: Bliss-Box ports beside their SDL rows (issue #469) ---
            changed |= UpdateBlissBoxPorts();

            // --- Phase 2: Detect disconnected SDL devices (debounced) ---
            //
            // Signals that indicate the device might be gone:
            //   (a) The SdlDeviceWrapper handle is null.
            //   (b) ud.Device.IsAttached returns false.
            //   (c) sdlId is no longer in SDL_GetJoysticks().
            //
            // (c) is the belt-and-suspenders for "SDL keeps a stale
            // JoystickID after the kernel device is gone" (HIDMaestro#11).
            //
            // S2 debounce: any one of these signals starts a countdown
            // (SdlDisconnectDebounceMs). The device is only marked offline
            // if the condition persists for the full window. This rides out
            // the xinputhid transients that occur during a HIDMaestro
            // virtual's kernel creation — those typically resolve within
            // tens to low hundreds of ms, far under the debounce window —
            // so a coexisting physical Xbox's SDL handle is preserved and
            // its Devices-page preview keeps moving. A real disconnect
            // (unplug, BT pair-drop) stays missing past the window and
            // surfaces as an offline event with only the debounce latency
            // of delay.
            var disconnectedIds = new List<uint>();
            var nowUtc = DateTime.UtcNow;

            foreach (uint sdlId in _openedSdlInstanceIds.Keys)
            {
                UserDevice ud = FindOnlineDeviceBySdlInstanceId(sdlId);
                if (ud == null)
                {
                    // Not found ONLINE. Two cases:
                    //  - Step 2 already flipped the device offline (its
                    //    GetCurrentState returned null when SDL reported the
                    //    handle detached). The UserDevice still holds the dead
                    //    SDL handle and none of the disconnect cleanup has run.
                    //    Without this, MarkDeviceOffline became unreachable for
                    //    real SDL unplugs the moment the detached-read guard
                    //    shipped: the handle leaked, the wheel-replug writer
                    //    resets never ran, and the per-slot output
                    //    neutralization never happened. Finish the disconnect
                    //    here. Detachment is permanent for a handle, so no
                    //    debounce applies.
                    //  - The UserDevice itself is gone. Nothing to clean.
                    var offlineUd = FindDeviceBySdlInstanceIdAnyState(sdlId);
                    if (offlineUd != null && offlineUd.Device != null)
                    {
                        MarkDeviceOffline(offlineUd);
                        MarkChanged(ref changed);
                    }
                    // Orphaned wrapper: no UserDevice references it anymore
                    // (UI Remove dropped the record, or a replug rebind
                    // swapped ud.Device to a fresh wrapper). Dispose it here
                    // on the poll thread, the same thread as MarkDeviceOffline's
                    // dispose. Dispose is idempotent, so the handled case above
                    // is safe to skip by reference.
                    //
                    // EXCEPT when the same physical device is live under a
                    // rebound wrapper: HIDAPI drivers keep ONE context per
                    // device, and closing a stale instance runs the driver's
                    // CloseJoystick against it (the fork's Wii CloseJoystick
                    // nulls ctx->joystick), clobbering the live instance's
                    // registration. Disposing here after a Wii re-identify
                    // put the driver into a 10 s re-identify churn (observed
                    // 2026-07-11, diag.log). For the rebind case the stale
                    // handle is deliberately left to the finalizer, the
                    // long-standing behavior before the 2026-07-11 audit.
                    if (_openedSdlInstanceIds.TryGetValue(sdlId, out var orphan)
                        && orphan != null && !ReferenceEquals(orphan, offlineUd?.Device)
                        && !DeviceLiveUnderNewWrapper(orphan))
                    {
                        try { orphan.Dispose(); } catch { }
                    }
                    disconnectedIds.Add(sdlId);
                    _sdlDisconnectCandidateSince.Remove(sdlId);
                    continue;
                }

                bool inCurrentEnum = currentInstanceIds.Contains(sdlId);
                bool looksDisconnected =
                    ud.Device == null
                    || !ud.Device.IsAttached
                    || !inCurrentEnum;

                if (!looksDisconnected)
                {
                    // Healthy. Clear any pending debounce for this SDL ID.
                    _sdlDisconnectCandidateSince.Remove(sdlId);
                    continue;
                }

                // Start / continue the debounce window.
                if (!_sdlDisconnectCandidateSince.TryGetValue(sdlId, out var firstSeen))
                {
                    _sdlDisconnectCandidateSince[sdlId] = nowUtc;
                    continue;
                }

                if ((nowUtc - firstSeen).TotalMilliseconds < SdlDisconnectDebounceMs)
                {
                    continue;
                }

                // Debounce window elapsed. Real disconnect.
                MarkDeviceOffline(ud);
                disconnectedIds.Add(sdlId);
                _sdlDisconnectCandidateSince.Remove(sdlId);
                MarkChanged(ref changed);
            }

            // Clean up tracking for disconnected devices.
            foreach (uint sdlId in disconnectedIds)
            {
                _openedSdlInstanceIds.Remove(sdlId);
            }

            // #395: keep the Flydigi Space Station notice on the Devices page
            // current while the service starts and stops between arrivals.
            // A start or stop of the service with no device change must still
            // reach the rows, and DevicesUpdated is what re-populates them.
            if (FlydigiWatchTick(Environment.TickCount64, out string flydigiRunning))
                MarkChanged(ref changed, "flydigi", $"service running=[{flydigiRunning}]");


            // The rows now say what is connected (DevicesEnumerated). Noted
            // before the event, so the apply it queues reads it. When this
            // enumeration began goes first (DevicesEnumeratedSince).
            NoteEnumerationBegan(t_runStamp, enumerationBegan);
            NoteDevicesEnumerated(t_runStamp);

            // --- Notify if anything changed ---
            if (changed)
            {
                DevicesUpdated?.Invoke(this, EventArgs.Empty);
            }
        }

        private long _flydigiWatchTick;
        private volatile bool _flydigiWatchRunning;
        private string _flydigiRunningSeen = string.Empty;

        /// <summary>The least time between two Flydigi service scans. Tests
        /// set 0.</summary>
        internal int FlydigiWatchIntervalMs = 10_000;

        /// <summary>The scan a worker runs. Tests replace it.</summary>
        internal Action FlydigiWatchScan = () => FlydigiServiceWatch.Refresh();

        /// <summary>Whether the Devices list holds a Flydigi device, online or
        /// not. Tests replace it.</summary>
        internal Func<bool> FlydigiListed = AnyFlydigiListed;

        private bool _flydigiListedBefore;
        private long _flydigiUnlistedAt = long.MinValue;

        private static bool AnyFlydigiListed()
        {
            var devices = SettingsManager.UserDevices;
            if (devices == null) return false;
            lock (devices.SyncRoot)
                foreach (var ud in devices.Items)
                    if (ud != null && FlydigiServiceWatch.IsFlydigiDevice(ud.VendorId, ud.ProdId)) return true;
            return false;
        }

        /// <summary>Starts the Flydigi service scan on a worker when none is
        /// running, a Flydigi device is listed and the interval has passed, as
        /// the handheld sweep starts its worker half, and reports a change of
        /// <see cref="FlydigiServiceWatch.Running"/> the rows have not had yet.
        /// A scan an arrival started counts too, since it sets the same value.
        /// Only a Flydigi row and the Flydigi screen dialog read the answer,
        /// so with no Flydigi device listed no scan runs. A Flydigi device
        /// listed again is scanned for at once when no scan has run since the
        /// list last held none. Polling thread only.
        ///
        /// <para>The scan reads the running processes through
        /// <see cref="RunningProcessList"/>: the id list, then one limited
        /// query per process, 7 ms on a PC with about 400 processes. An
        /// earlier scan took the kernel's whole process query, 230 to 290 ms
        /// on a PC with about 480 processes, and run here it stopped the
        /// 1000 Hz loop for that long every 10 s, so the scan stays on a
        /// worker.</para></summary>
        internal bool FlydigiWatchTick(long now, out string running)
        {
            bool listed = FlydigiListed();
            bool relisted = listed && !_flydigiListedBefore && _flydigiWatchTick < _flydigiUnlistedAt;
            if (!listed) _flydigiUnlistedAt = now;
            _flydigiListedBefore = listed;
            if (listed && !_flydigiWatchRunning && (relisted || now - _flydigiWatchTick >= FlydigiWatchIntervalMs))
            {
                _flydigiWatchTick = now;
                _flydigiWatchRunning = true;
                var scan = FlydigiWatchScan;
                CountSweep(SweepSite.FlydigiWatch);
                Task.Run(() =>
                {
                    try { scan(); }
                    catch { }
                    finally { _flydigiWatchRunning = false; }
                });
            }
            running = FlydigiServiceWatch.Running;
            if (string.Equals(running, _flydigiRunningSeen, StringComparison.Ordinal)) return false;
            _flydigiRunningSeen = running;
            return true;
        }

        /// <summary>Writes the FLYDIGI arrival record from a worker, after a
        /// scan of its own, so the record names what runs as the pad arrives
        /// and the polling thread never waits on the scan
        /// (<see cref="FlydigiWatchTick"/> says what it costs). The HidHide
        /// reach is read by the caller, on the polling thread, where it always
        /// was. Polling thread only.</summary>
        internal void RecordFlydigiArrival(ushort vendorId, ushort productId, uint sdlInstanceId,
            string backend, string devicePath, string hidHideReach)
        {
            _flydigiWatchTick = Environment.TickCount64;
            var scan = FlydigiWatchScan;
            CountSweep(SweepSite.FlydigiArrival);
            Task.Run(() =>
            {
                try
                {
                    scan();
                    Engine.SdlDiagLog.WriteLine(FlydigiServiceWatch.DescribeArrival(
                        vendorId, productId, sdlInstanceId, backend, devicePath,
                        FlydigiServiceWatch.Detail, hidHideReach));
                }
                catch { }
            });
        }

        private readonly FlydigiReprobePolicy _flydigiReprobe = new FlydigiReprobePolicy();

        private long _flydigiObserveTick;
        private long _flydigiHidRetryDue;
        private long _flydigiConfirmDue;
        private uint _flydigiChangeCount;
        private bool _flydigiChangeCountKnown;
        private readonly System.Collections.Generic.HashSet<uint> _flydigiLastOrdinaryIds = new System.Collections.Generic.HashSet<uint>();

        /// <summary>#395: a Flydigi pad whose vendor interface SDL did not claim
        /// at arrival (the reporter's logs show two of three) has no enhanced
        /// view, and a slot bound to that view stays offline. Ask SDL to probe
        /// again, a bounded number of times, by changing the Flydigi hint's
        /// string without changing its meaning. Runs every poll cycle on the
        /// polling thread, after the enumeration gate, so the delay is the
        /// policy's and not the 2 s or 5 s enumeration cadence. Only while the
        /// switch is on: off means the user does not want the view, and the
        /// write itself is refused under the switch's lock.
        ///
        /// <para>Which interface is unclaimed is observed, not guessed: SDL's
        /// raw HID enumeration lists the vendor's 0xFFA0 interfaces by path,
        /// and an attached enhanced wrapper carries the path of the interface
        /// it claimed. That enumeration opens every HID interface on the
        /// system to read its attributes, so it runs only when SDL's HID
        /// device-change counter has moved since the last observation, or on
        /// the policy's delay cadence while an unclaimed interface is being
        /// retried. A healthy pad costs one enumeration at its arrival and
        /// none after. A pad PadForge opened no joystick view of is still
        /// found, since its arrival moves the counter. The counter decides
        /// only WHEN to look: it moves for any device and on a timer when
        /// notifications are unavailable, so the policy never resets state on
        /// it. A change in the set of attached ordinary Flydigi wrappers also
        /// opens the gate, so a replacement wrapper reaches the policy without
        /// a counter move, and one confirmation pass follows every counter-move
        /// observation a delay later, so a single enumeration that missed a
        /// present device does not end discovery. Only the confirmation itself
        /// or a new counter move touches that deadline: an observation the
        /// wrapper set or the cadence opened leaves it pending. A healthy pad costs the
        /// enumerations its own arrival and confirmation take, plus whatever
        /// other device changes on the system trigger. A failed enumeration
        /// is not an observation. The wrapper snapshot is taken AFTER the
        /// enumeration, so a wrapper that detached during it is not read as a
        /// claim. A detached Flydigi wrapper awaiting cleanup means the pad is
        /// in flux, and the policy defers every deadline. The enumeration's
        /// cost lands on the polling thread and is logged past 25 ms, the
        /// same bar as the other stall lines.</para></summary>
        private void FlydigiReprobeTick()
        {
            if (!FlydigiEnhancedProtocolDesired) return;
            FlydigiReprobeTick(null, null, null, null);
        }

        internal void FlydigiReprobeTick(Func<long> clock, Func<uint?> readCount,
            Func<System.Collections.Generic.List<string>> readPaths,
            Func<(bool written, string value)> nudge)
        {
            // SDL can retry HID initialization in the counter read itself.
            // A failed read changes only this retry deadline.
            long now = clock == null ? Environment.TickCount64 : clock();
            if (now < _flydigiHidRetryDue) return;
            uint? count = readCount == null ? Engine.SdlHidEnumeration.DeviceChangeCount() : readCount();
            // SDL skips zero on counter wrap. Zero means HIDAPI is unavailable.
            if (count == null || count.Value == 0)
            {
                _flydigiHidRetryDue = (clock == null ? Environment.TickCount64 : clock()) + FlydigiReprobePolicy.DelayMs;
                return;
            }
            _flydigiHidRetryDue = 0;
            now = clock == null ? Environment.TickCount64 : clock();
            bool changed = !_flydigiChangeCountKnown || count.Value != _flydigiChangeCount;
            bool confirm = _flydigiConfirmDue != 0 && now >= _flydigiConfirmDue;
            bool wrappersChanged = FlydigiOrdinaryWrappersChanged();
            if (!changed && !confirm && !wrappersChanged && !_flydigiReprobe.Armed) return;
            if (!changed && !confirm && !wrappersChanged && now - _flydigiObserveTick < FlydigiReprobePolicy.DelayMs) return;

            long tsEnum = Stopwatch.GetTimestamp();
            var present = readPaths == null ? Engine.SdlHidEnumeration.Paths(0x37D7, 0xFFA0) : readPaths();
            long enumMs = (Stopwatch.GetTimestamp() - tsEnum) * 1000 / Stopwatch.Frequency;
            if (enumMs >= 25) Engine.SdlDiagLog.WriteLine($"STALL flydigi hid-enumerate={enumMs}ms");
            if (present == null)
            {
                _flydigiHidRetryDue = (clock == null ? Environment.TickCount64 : clock()) + FlydigiReprobePolicy.DelayMs;
                return;
            }

            bool inFlux = false;
            var claimed = new System.Collections.Generic.List<string>();
            var ordinary = new System.Collections.Generic.List<uint>();
            foreach (var w in _openedSdlInstanceIds.Values)
            {
                if (w == null || w.VendorId != 0x37D7) continue;
                if (!w.IsAttached) { inFlux = true; continue; }
                if (w.Backend == "hidapi") { if (!string.IsNullOrEmpty(w.DevicePath)) claimed.Add(w.DevicePath); }
                else ordinary.Add(w.SdlInstanceId);
            }
            _flydigiLastOrdinaryIds.Clear();
            foreach (var id in ordinary) _flydigiLastOrdinaryIds.Add(id);
            _flydigiObserveTick = now;
            _flydigiChangeCount = count.Value;
            _flydigiChangeCountKnown = true;
            if (changed) _flydigiConfirmDue = now + FlydigiReprobePolicy.DelayMs;
            else if (confirm) _flydigiConfirmDue = 0;
            var due = _flydigiReprobe.Observe(now, present, claimed, ordinary, inFlux, absencesAreReal: changed);
            if (due.Count == 0) return;
            var (written, value) = nudge == null ? TryFlydigiReprobeNudge() : nudge();
            Engine.SdlDiagLog.WriteLine(
                $"FLYDIGI reprobe attempt={_flydigiReprobe.LastAttempt}/{FlydigiReprobePolicy.MaxAttempts} unclaimed={due.Count} present={present.Count} claimed={claimed.Count} flux={inFlux} changed={changed} confirm={confirm} wrappers={wrappersChanged} hint={value ?? "-"} written={written} first={due[0]}");
        }

        /// <summary>Whether the set of attached, non-enhanced Flydigi wrappers
        /// differs from the one the last observation saw. Cheap enough for
        /// every tick: a handful of wrappers at most.</summary>
        private bool FlydigiOrdinaryWrappersChanged()
        {
            int seen = 0;
            foreach (var w in _openedSdlInstanceIds.Values)
            {
                if (w == null || w.VendorId != 0x37D7 || !w.IsAttached || w.Backend == "hidapi") continue;
                seen++;
                if (!_flydigiLastOrdinaryIds.Contains(w.SdlInstanceId)) return true;
            }
            return seen != _flydigiLastOrdinaryIds.Count;
        }

        // ─────────────────────────────────────────────
        //  UserDevice lookup helpers
        // ─────────────────────────────────────────────

        /// <summary>Capped memo for config Guid strings parsed on the
        /// per-pass path (motion-source resolution). Same policy as the
        /// tuning parse memos.</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Guid>
            s_guidParseCache = new(System.StringComparer.Ordinal);

        internal static bool TryParseGuidCached(string text, out Guid guid)
        {
            if (string.IsNullOrEmpty(text)) { guid = Guid.Empty; return false; }
            if (s_guidParseCache.TryGetValue(text, out guid)) return guid != Guid.Empty;
            bool ok = Guid.TryParse(text, out guid);
            if (s_guidParseCache.Count < 4096)
                s_guidParseCache[text] = ok ? guid : Guid.Empty;
            return ok;
        }

        /// <summary>
        /// Finds the first UserDevice with this instance GUID, online or
        /// not, or null when no record has it. Callers that need an online
        /// row test IsOnline themselves.
        /// Uses a manual loop to avoid LINQ closure allocations in the hot path.
        /// </summary>
        private UserDevice FindFirstDeviceByInstanceGuid(Guid instanceGuid)
        {
            var devices = SettingsManager.UserDevices?.Items;
            if (devices == null) return null;

            lock (SettingsManager.UserDevices.SyncRoot)
            {
                for (int i = 0; i < devices.Count; i++)
                {
                    if (devices[i].InstanceGuid == instanceGuid)
                        return devices[i];
                }
                return null;
            }
        }

        /// <summary>
        /// Finds an online UserDevice by its SDL instance ID.
        /// Uses a manual loop to avoid LINQ closure allocations.
        /// </summary>
        private UserDevice FindOnlineDeviceBySdlInstanceId(uint sdlInstanceId)
        {
            var devices = SettingsManager.UserDevices?.Items;
            if (devices == null) return null;

            lock (SettingsManager.UserDevices.SyncRoot)
            {
                for (int i = 0; i < devices.Count; i++)
                {
                    var d = devices[i];
                    if (d.IsOnline && d.Device != null && d.Device.SdlInstanceId == sdlInstanceId)
                        return d;
                }
                return null;
            }
        }

        /// <summary>
        /// Like <see cref="FindOnlineDeviceBySdlInstanceId"/> but without the
        /// IsOnline filter. Used by the disconnect sweep to finish cleanup for
        /// a device Step 2 already flipped offline (detached-handle read): the
        /// UserDevice still holds the dead SDL wrapper that MarkDeviceOffline
        /// must dispose.
        /// </summary>
        private UserDevice FindDeviceBySdlInstanceIdAnyState(uint sdlInstanceId)
        {
            var devices = SettingsManager.UserDevices?.Items;
            if (devices == null) return null;

            lock (SettingsManager.UserDevices.SyncRoot)
            {
                for (int i = 0; i < devices.Count; i++)
                {
                    var d = devices[i];
                    if (d.Device != null && d.Device.SdlInstanceId == sdlInstanceId)
                        return d;
                }
                return null;
            }
        }

        /// <summary>
        /// Finds an existing UserDevice by instance GUID, with fallback matching
        /// by ProductGuid for devices whose InstanceGuid changed (e.g. Bluetooth
        /// controllers that get a different device path after reboot).
        /// When a fallback match is found, migrates the old device and its
        /// UserSetting to the new InstanceGuid.
        /// </summary>
        // Internal so the same-model adoption path is testable end to end.
        // Pinning only the serial predicate left the CALL SITE unguarded:
        // deleting the gate from the loop kept every predicate test green.
        //
        // livePresentSdlIds (same-serial twin gate, owner-approved
        // 2026-07-25): the SDL sweep passes the instance IDs SDL reports
        // present RIGHT NOW. Serial outranks device path in
        // BuildInstanceGuid, so two units reporting the identical serial
        // string (a real clone-pad shape) build the SAME InstanceGuid, and
        // without this gate the second unit stole the first one's row and
        // disposed its live wrapper, violating the process-time
        // distinctness rule. An exact-GUID row is treated as a LIVE TWIN's
        // row only when its claiming wrapper's SDL instance is still in
        // the present set: a same-unit reconnect always arrives under a
        // NEW instance id while the old one has left the set (one physical
        // device cannot be two present instances), so the rebind flow the
        // disconnect debounce relies on is untouched. Every non-SDL caller
        // passes null and keeps today's semantics exactly.
        internal UserDevice FindOrCreateUserDevice(Guid instanceGuid, Guid productGuid = default,
            HashSet<uint> livePresentSdlIds = null, string serialNumber = null, Guid pathGuid = default)
        {

            var devices = SettingsManager.UserDevices;
            if (devices == null) return new UserDevice { InstanceGuid = instanceGuid };

            lock (devices.SyncRoot)
            {
                // 1. Exact match by InstanceGuid.
                UserDevice exact = null;
                for (int i = 0; i < devices.Items.Count; i++)
                {
                    if (devices.Items[i].InstanceGuid == instanceGuid)
                    { exact = devices.Items[i]; break; }
                }
                // The flapped-unit rebind, HOISTED above every other
                // resolution (round eight, R11). A same-product,
                // SAME-SERIAL row still marked online while its claiming
                // wrapper's SDL instance has LEFT the present set is this
                // same physical unit re-identifying inside the disconnect
                // debounce: its old connection is gone, and one physical
                // device is never two present instances. It outranks the
                // exact-match return in BOTH directions: (1) when the
                // exact row is a live sibling (the twin collision), the
                // flapped twin must get its own row back; (2) when the
                // exact row is OFFLINE, adopting it would move a LIVE
                // unit onto different assignments mid-session, breaking
                // in-process identity stability. The serial constraint is
                // load-bearing (round eight): without it, a THIRD
                // same-model unit sitting inside its own disconnect
                // debounce was hijacked and the two units swapped
                // identities. Rows with no serial (path/sdlguid derived
                // identities) compare as empty == empty, which stays
                // inside the drawer policy for indistinguishable shells.
                //
                // Dispose truth (round eight, R12, correcting round
                // seven's claim): returning this row means
                // LoadFromSdlDevice swaps the wrapper IN PLACE and
                // disposes the stale one right there
                // (UserDevice.LoadFromDevice), the same flow every
                // exact-guid rebind has used since 54b572b9.
                // DeviceLiveUnderNewWrapper does NOT shield that dispose.
                // It is consulted only in the orphan sweep, which this
                // precedes. The two 2026-07-11 commits embody opposing
                // policies (dispose-at-rebind to keep handles off the
                // finalizer thread vs leave-to-finalizer to protect
                // shared fork HIDAPI contexts). Dispose-at-rebind is the
                // long-established behavior, including the
                // hardware-validated Wii re-identify, so it stands.
                // WATCHED RESIDUAL: if fork-driver re-identify churn ever
                // recurs, the in-place dispose at rebind time is the
                // first suspect.
                // The scan runs ANCHOR-FREE (round nine, R7): it used to
                // require an exact-GUID row to read the incoming serial
                // from, so deleting a twin's offline sibling row (the
                // Devices page allows it, with no online gate) left a
                // flapped LIVE twin with no anchor, no zombie match, and
                // a freshly minted row that orphaned its own. The
                // wrapper's serial is the quantity the constraint always
                // meant, and exact.SerialNumber was only ever a proxy for it.
                // Empty serials still compare equal to each other, which
                // keeps path-derived identities inside the drawer policy
                // for indistinguishable shells.
                string incomingSerial = serialNumber ?? exact?.SerialNumber ?? "";
                // A NON-EMPTY serial is required when there is no anchor
                // (round ten). Empty == empty carries zero identity
                // information, so anchor-free it matched ANY online
                // same-product row whose claimant had lapsed: a
                // genuinely new serialless pad, enumerated in the same
                // sweep as a momentarily-absent sibling, adopted that
                // sibling's row, mappings and calibration, and the two
                // pads swapped when the first returned. Round nine's
                // deleted-sibling fix is untouched by this: a twin
                // COLLISION only exists when the serial is non-empty,
                // because BuildInstanceGuid falls through to the
                // per-unit device path when it is empty, so two
                // serialless units never derive the same identity.
                // OPEN (round 37): the "exact != null" disjunct admits this
                // scan for SERIALLESS units, where the row test below
                // degenerates to "" == "". That is load-bearing for the case
                // FlappedTwin_InsideTheDebounce_RebindsToItsOwnRow pins (one
                // unit re-identifying inside the debounce must find its OWN
                // row, not mint a new one), and it is also what lets two
                // same-model serialless pads cross-bind when one is inside its
                // debounce while the other enumerates. Removing the disjunct
                // fixes the second and breaks the first, so the two cases need
                // separating on whether `exact` is a live-twin collision
                // rather than on the serial. Owner call, not a mechanical fix.
                // Is the row we would otherwise return already CLAIMED by a
                // live, present device? Computed here rather than after the
                // scan because the scan needs it: it is what separates the two
                // serialless cases, which the serial cannot.
                bool liveTwinCollision = exact != null
                    && livePresentSdlIds != null
                    && exact.IsOnline
                    && exact.Device != null
                    && livePresentSdlIds.Contains(exact.Device.SdlInstanceId);

                // With an EMPTY serial the row test below degenerates to
                // "" == "", so admitting this scan on "exact != null" alone let
                // any online same-product row whose SDL instance had lapsed
                // match. Two same-model serialless pads, one inside its 2 s
                // disconnect debounce while the other re-identified, cross-bound:
                // the returning unit was stamped with the absent unit's identity
                // and inherited its slot, mappings and calibration.
                //
                // The serial cannot separate that from the case round seven
                // pins (ONE unit re-identifying inside its own debounce must
                // find its own row), because both arrive with an empty serial.
                // liveTwinCollision can. Re-identifying, the exact row is held
                // by the live sibling, so returning it is impossible and the
                // scan is the only way home. Cross-binding, the exact row is
                // the arriving pad's OWN row with nobody on it, so there is
                // nothing to search for and the scan can only do harm.
                if (livePresentSdlIds != null && productGuid != Guid.Empty
                    && (liveTwinCollision || !string.IsNullOrEmpty(incomingSerial)))
                {
                    for (int i = 0; i < devices.Items.Count; i++)
                    {
                        var d = devices.Items[i];
                        if (d.IsOnline && d.ProductGuid == productGuid
                            && d.InstanceGuid != Guid.Empty
                            && d.InstanceGuid != instanceGuid
                            && d.Device != null
                            && !livePresentSdlIds.Contains(d.Device.SdlInstanceId)
                            && string.Equals(d.SerialNumber ?? "", incomingSerial,
                                StringComparison.Ordinal))
                            return d;
                    }
                }

                if (exact != null && !liveTwinCollision)
                    return exact;

                if (liveTwinCollision)
                {
                    // TWIN RESOLUTION (round seven R4/R5, zombie rebind
                    // hoisted above in round eight).
                    if (productGuid != Guid.Empty)
                    {
                        // (b) The drawer adoption, KEEPING the row's own
                        // identity (round seven, R5). The incoming
                        // serial-derived GUID is unusable here (it collides
                        // with the live sibling), and minting a fresh one
                        // per resolve re-keyed the twin EVERY LAUNCH: its
                        // per-device slot configs (lighting, triggers,
                        // audio) could never persist and grew a dead saved
                        // entry per launch, device-pinned mapping rows died
                        // on every reconnect, and Remote Link's
                        // PeerLocalDeviceId broke its documented stability
                        // contract. The adopted row's existing GUID is what
                        // its UserSettings and every other GUID-keyed store
                        // already reference, so identity is NOT restamped
                        // and nothing is migrated. The caller pushes the
                        // row's GUID onto the wrapper instead. Ordinary
                        // non-collision adoption keeps restamping, because
                        // there the incoming GUID is the device's true
                        // stable identity. The asymmetry is deliberate.
                        for (int i = 0; i < devices.Items.Count; i++)
                        {
                            var d = devices.Items[i];
                            // Empty-guid rows (corrupt persisted data) are
                            // never adopted as a twin identity (round
                            // eight, R11): the caller's wrapper override
                            // no-ops on Guid.Empty and the row would then
                            // be restamped with the COLLIDING serial GUID.
                            if (!d.IsOnline && d.ProductGuid == productGuid
                                && d.InstanceGuid != Guid.Empty)
                                return d;
                        }
                    }

                    // (c) First-ever twin: a session-minted identity,
                    // stable from the next launch on via (b). Same-serial
                    // hardware with NO usable product identity (VID/PID
                    // 0000) cannot take (a)/(b), because an Empty-product
                    // scan would match across device classes, so it
                    // re-mints per launch. Accepted degenerate-hardware
                    // limitation. WATCHED RESIDUAL: if SDL ever listed a
                    // re-identifying device's old and new instance ids in
                    // ONE snapshot, the collision predicate above would
                    // read it as a live sibling and (a) would not match.
                    // No evidence SDL produces that shape. If
                    // single-device duplicate rows ever appear, this gate
                    // is the first suspect.
                    // ProductGuid stamped at creation (round eight, R11):
                    // LoadFromSdlDevice normally stamps it right after,
                    // but a failed load used to leave the row
                    // product-less and therefore invisible to every
                    // adoption scan forever.
                    // A unit PadForge has not met before, like the one made
                    // at step 3 below: Home owes it its offer (#574). A twin
                    // with no product identity is minted again at every
                    // launch (the note above), so it owes none: an offer
                    // that is asked once cannot be remembered for it.
                    var twin = new UserDevice
                    {
                        InstanceGuid = Guid.NewGuid(), ProductGuid = productGuid,
                        HomeOfferPending = productGuid != Guid.Empty,
                    };
                    TakeForeignAssignment(devices, productGuid, twin.InstanceGuid);
                    devices.Items.Add(twin);
                    return twin;
                }

                // 1c. The entry this device was saved under before it reported
                //    a serial (#562). A Wii Remote on a Mayflash DolphinBar had
                //    none until fork 491d46db5d gave it one from its
                //    calibration, so its entry is keyed by the bar slot's path.
                //    The first time a remote arrives with a serial it takes the
                //    offline entry of the slot it sits in, with that slot's
                //    assignments, where the fallback below would hand it the
                //    first offline entry of its model, another slot's or another
                //    remote's. From then on its serial finds it in any slot.
                //    A device on the same path that is still online whose
                //    joystick has left SDL's list is this device, connected
                //    again under a new SDL id, as a first-generation Flydigi
                //    pad is once its serial arrives
                //    (SDL_hidapi_flydigi.c:1137-1140 at 7bd9f13988). It takes
                //    its entry back as it is, as the flapped-unit rebind above
                //    does, and its next arrival with the serial renames the
                //    entry once offline.
                if (pathGuid != Guid.Empty && pathGuid != instanceGuid)
                {
                    for (int i = 0; i < devices.Items.Count; i++)
                    {
                        var d = devices.Items[i];
                        if (d.InstanceGuid != pathGuid) continue;
                        if (d.IsOnline)
                        {
                            if (d.Device != null && livePresentSdlIds != null
                                && !livePresentSdlIds.Contains(d.Device.SdlInstanceId))
                                return d;
                            continue;
                        }
                        d.InstanceGuid = instanceGuid;
                        MigrateUserSettingGuid(pathGuid, instanceGuid);
                        lock (PendingDeviceGuidMigrationsLock)
                            PendingDeviceGuidMigrations.Add((pathGuid, instanceGuid));
                        // The row and its settings are renamed in place,
                        // which neither a quiet slot's key nor the read
                        // pause's key sees.
                        NoteConfigurationEdited();
                        NoteNamesMoved();
                        return d;
                    }
                }

                // 2. Fallback: find an offline device with the same ProductGuid.
                //    This handles BT controllers that reconnect with a new device path.
                //    ProductGuid is VID+PID only, so it cannot tell two units of
                //    the same model apart, and that is DELIBERATE (owner decision,
                //    2026-07-25). Identical controllers are physically
                //    indistinguishable to their owner: you cannot tell which unit
                //    you pulled out of the drawer without labeling the shell. So
                //    identity here follows CONNECTION ORDER, not hardware. The
                //    first unit powered on claims the stored entry and its
                //    mappings, whichever unit it happens to be.
                //    A serial gate was tried here and REVERTED: it blocked the
                //    adoption when the serials differed, which is exactly the
                //    drawer case, and the second controller came up blank instead
                //    of inheriting the config the user had already built.
                //    Serial-pinned identity is right only where the user has a
                //    mental model of a specific pairing (DualShock 3, Wii), which
                //    is a separate, per-device-class decision and is NOT this
                //    generic path.
                //    A device that has a place already takes no other one. A
                //    profile can give it one before this PC meets it, since a
                //    device with a serial has the same identity on every PC.
                bool hasPlace = SettingsManager.GetAssignedSlots(instanceGuid).Count > 0;
                if (productGuid != Guid.Empty && !hasPlace)
                {
                    // No Guid.Empty exclusion here, unlike the twin lane
                    // above: on this ordinary path the row is RESTAMPED
                    // with the incoming identity, so adopting a corrupt
                    // empty-guid row repairs it instead of creating the
                    // duplicate the twin lane must avoid (where the
                    // wrapper override no-ops on Empty). The asymmetry is
                    // deliberate.
                    UserDevice fallback = null;
                    for (int i = 0; i < devices.Items.Count; i++)
                    {
                        var d = devices.Items[i];
                        if (!d.IsOnline && d.ProductGuid == productGuid)
                        {
                            fallback = d;
                            break;
                        }
                    }

                    if (fallback != null)
                    {
                        // Migrate the device to its new InstanceGuid.
                        Guid oldGuid = fallback.InstanceGuid;
                        fallback.InstanceGuid = instanceGuid;

                        // Also migrate the linked UserSettings so slot
                        // assignments and PadSettings are preserved.
                        MigrateUserSettingGuid(oldGuid, instanceGuid);

                        // Device-PINNED references (mapping-row sources,
                        // activator legs, menu entries, per-pad slot
                        // configs) live in UI-owned structures this poll
                        // thread must not touch, so the re-key is queued
                        // and UpdatePadDeviceInfo drains it on the UI
                        // thread through the same remap helper
                        // ApplyProfile's rebind lane uses (round eight,
                        // R13: without this, a re-keyed device's pinned
                        // rows produced no output and its lighting reset).
                        lock (PendingDeviceGuidMigrationsLock)
                            PendingDeviceGuidMigrations.Add((oldGuid, instanceGuid));
                        // The device row and its settings changed in place,
                        // which neither a quiet slot's key nor the read
                        // pause's key sees.
                        NoteConfigurationEdited();
                        NoteNamesMoved();

                        return fallback;
                    }
                }

                // 3. No match: create a new device. PadForge meets it for the
                //    first time, so Home owes it its offer (#574). The flag
                //    is set here and at the twin above and nowhere else: a
                //    row a settings file brings, or one an adoption re-keys,
                //    is a device already known.
                if (!hasPlace) TakeForeignAssignment(devices, productGuid, instanceGuid);
                var ud = new UserDevice { InstanceGuid = instanceGuid, HomeOfferPending = true };
                devices.Items.Add(ud);
                return ud;
            }
        }

        /// <summary>Gives a device this PC meets for the first time the
        /// assignments of its model that belong to no device here. A profile
        /// from another PC leaves them when it is loaded before its controller
        /// was ever connected (InputService.ApplyProfile): they stand under the
        /// identity the controller had there. The first unit of the model that
        /// connects takes them, by the connection order of the fallback above.
        /// The caller holds the device list's lock, has not listed the new
        /// device yet, and calls for one without a place of its own.</summary>
        private static void TakeForeignAssignment(DeviceCollection devices, Guid productGuid, Guid instanceGuid)
        {
            var settings = SettingsManager.UserSettings;
            if (settings == null || productGuid == Guid.Empty) return;
            Guid foreign = Guid.Empty;
            lock (settings.SyncRoot)
            {
                foreach (var us in settings.Items)
                {
                    if (us == null || us.MapTo < 0 || us.ProductGuid != productGuid
                        || us.InstanceGuid == Guid.Empty || us.InstanceGuid == instanceGuid
                        || devices.Items.Exists(d => d != null && d.InstanceGuid == us.InstanceGuid)) continue;
                    foreign = us.InstanceGuid;
                    break;
                }
            }
            if (foreign == Guid.Empty) return;
            MigrateUserSettingGuid(foreign, instanceGuid);
            // The device-pinned rows follow on the window's thread, as they do
            // for the fallback above.
            lock (PendingDeviceGuidMigrationsLock)
                PendingDeviceGuidMigrations.Add((foreign, instanceGuid));
            NoteConfigurationEdited();
            NoteNamesMoved();
        }

        /// <summary>Adoption re-keys queued by the poll thread for the UI
        /// thread to drain (round eight, R13). InputService's
        /// UpdatePadDeviceInfo rewrites the device-pinned mapping-row /
        /// activator / menu guids and moves the per-pad slot configs.
        /// Those structures are UI-owned and must never be walked from
        /// here.</summary>
        internal static readonly System.Collections.Generic.List<(Guid Old, Guid New)>
            PendingDeviceGuidMigrations = new();
        internal static readonly object PendingDeviceGuidMigrationsLock = new();

        /// <summary>
        /// Updates a UserSetting's InstanceGuid when the physical device's
        /// identity changes (e.g. Bluetooth reconnect with different path).
        /// </summary>
        private static void MigrateUserSettingGuid(Guid oldGuid, Guid newGuid)
        {
            var settings = SettingsManager.UserSettings;
            if (settings == null) return;

            lock (settings.SyncRoot)
            {
                // A device may be assigned to several slots at once (one
                // UserSetting per slot, same InstanceGuid, different
                // MapTo), so EVERY matching row follows the device. The
                // old first-match break silently orphaned slots 2..N on
                // any adoption (round seven, R6; pre-existing since
                // v2.0.0-beta, its comment claimed one row per device).
                // When a (newGuid, MapTo) row ALREADY exists (an orphaned
                // setting colliding with the adoption target), the
                // existing destination row is the live truth and the old
                // row is dropped instead of rewritten, so the migration
                // can never manufacture duplicate (guid, slot) rows
                // (round eight, R5).
                var items = settings.Items;
                for (int i = items.Count - 1; i >= 0; i--)
                {
                    if (items[i].InstanceGuid != oldGuid) continue;
                    int mapTo = items[i].MapTo;
                    bool twinExists = false;
                    for (int j = 0; j < items.Count; j++)
                    {
                        if (j != i && items[j].InstanceGuid == newGuid && items[j].MapTo == mapTo)
                        { twinExists = true; break; }
                    }
                    if (twinExists) items.RemoveAt(i);
                    else items[i].InstanceGuid = newGuid;
                }
            }
        }

        /// <summary>True when the physical device behind <paramref name="orphan"/>
        /// is still online through a DIFFERENT wrapper (the driver re-identify
        /// rebind: same InstanceGuid, new SDL instance id). Disposing the stale
        /// wrapper in that state closes SDL handles whose driver context is
        /// SHARED with the live instance.</summary>
        private static bool DeviceLiveUnderNewWrapper(SdlDeviceWrapper orphan)
        {
            var devs = SettingsManager.UserDevices?.Items;
            if (devs == null) return false;
            lock (SettingsManager.UserDevices.SyncRoot)
            {
                for (int i = 0; i < devs.Count; i++)
                {
                    var d = devs[i];
                    if (d == null || !d.IsOnline || d.Device == null) continue;
                    if (ReferenceEquals(d.Device, orphan)) continue;
                    if (d.InstanceGuid == orphan.InstanceGuid) return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Marks a device as offline, disposes its SDL handle, and clears runtime state.
        /// </summary>
        private void MarkDeviceOffline(UserDevice ud)
        {
            if (ud == null) return;
            DisconnectGyroTiltGravity(ud.InstanceGuid);
            DisconnectGyroSimulation(ud.InstanceGuid);
            // A pad's click and swipe haptics belong to one connection
            // (#622): the next arrival seeds them again.
            ForgetTouchpadHaptics(ud.InstanceGuid);

            Engine.SdlDiagLog.WriteLine($"DEV - {ud.InstanceName}");

            // Stop rumble before closing.
            if (ud.ForceFeedbackState != null && ud.Device != null)
            {
                try { ud.ForceFeedbackState.StopDeviceForces(ud.Device); }
                catch { /* best effort */ }
            }
            // A Bliss-Box port's motors take the adapter's commands, which the
            // SDL stop above never reaches (#469). Its port drops the levels
            // now, so an adapter back on the same path before the next device
            // pass retires the port is not handed them again.
            if (PadForge.Engine.Common.BlissBox.BlissBoxProtocol.IsPort(ud.VendorId, ud.ProdId))
            {
                try { BlissBoxRuntime.StopRumble(ud.DevicePath); }
                catch { /* best effort */ }
            }
            // A haptic mouse or keyboard (#494) plays through a backend worker
            // the SDL stop above never reaches, so its level drops here, and
            // its lighting goes back to the vendor's software until the
            // dispatcher claims it again on its return.
            PadForge.Common.Input.Peripherals.PeripheralOutputs.StopHaptics(ud.InstanceGuid);
            PadForge.Common.Input.Peripherals.PeripheralOutputs.ReleaseDevice(ud.InstanceGuid);

            // Dispose SDL handle.
            if (ud.Device != null)
            {
                try { ud.Device.Dispose(); }
                catch { /* best effort */ }
            }

            // THE RE-ARM REGISTRY. On a confirmed disconnect, every per-device
            // write-gating cache is cleared here so a replug re-establishes
            // device state instead of trusting a latch the firmware no longer
            // remembers: the wheel firmware power-cycles to its default
            // centering spring and forgets uploaded effects, so the rotation
            // range, auto-center and FFB state machines must re-apply.
            //
            // A new per-device cache that gates writes has exactly two legal
            // designs: enroll its reset HERE, or self-heal by asserting its
            // state on every packet (Fanatec's writer is stateless and the
            // DS4 encoder sends its full flag byte each frame, so neither
            // needs an entry). Those are deliberate N/As, not omissions.
            // A per-process latch over per-connection firmware state is how
            // a DualSense on Bluetooth sat on firmware-default blue from
            // v4.2.0 until 4.3.1 (#334 second half): connect-time device
            // init keyed to the process survives the reconnect that resets
            // the device. "Works until a power-cycle, fixed by an app
            // restart" is that defect's field signature.
            if (!string.IsNullOrEmpty(ud.DevicePath))
            {
                _appliedWheelSettings.TryRemove(ud.DevicePath, out _);
                _appliedLeds.TryRemove(ud.DevicePath, out _);
                _appliedWheelFfb.TryRemove(ud.DevicePath, out _);
                _wheelRefusedAt.TryRemove(ud.DevicePath, out _);
                _owedRemoteWheel.TryRemove(ud.DevicePath, out _);
                _owedRemotePad.TryRemove(ud.DevicePath, out _);
                LogitechRawHidWriter.ResetDevice(ud.DevicePath);
                ThrustmasterRawHidWriter.ResetDevice(ud.DevicePath);
                // A wheel that comes back holds none of the centering it was
                // sent, and starts centering afresh (#588).
                WheelCenteringWriter.ResetDevice(ud.DevicePath);
                ud.Centering.Reset();
                RawHidOutput.ResetDevice(ud.DevicePath);
            }
            _stopRefusedAt.TryRemove(ud.InstanceGuid, out _);

            NeutralizeMappedOutputsFor(ud);
            // After NeutralizeMappedOutputsFor took the row offline, so a UI
            // pass between the two cannot seed the low-pass again from the
            // last sample.
            SensorDeviceGone?.Invoke(ud.InstanceGuid);

            // Any confirmed disconnect can reshuffle the synthetic "XInput#N"
            // paths the impulse writer caches its handles under, and a stale
            // entry whose handle is still valid writes to the wrong pad
            // without ever failing into the self-heal path.
            XboxImpulseHidWriter.InvalidateCachedTargets();
        }

        /// <summary>Clears runtime state and neutralizes the device's per-slot
        /// mapped outputs. Step 3 skips offline devices and "keeps the last
        /// OutputState" (a guard against transient read glitches), so whatever
        /// was stamped on the final frames before a confirmed disconnect would
        /// otherwise persist for as long as the slot stays active: a detached
        /// pedal's recentered read (inverted trigger -> ~32767 = 50% engaged),
        /// or a button the user was holding at unplug. Step 4 copies
        /// OutputState into the slot's combined output and the per-device
        /// Triggers/Sticks preview reads RawMappedState, so both must go
        /// neutral (Gamepad default: triggers released, sticks centered).
        ///
        /// <para>Split out of MarkDeviceOffline so the MIDI and NFC teardown
        /// lanes can share it. Those two dispose their own endpoint object and
        /// so cannot call MarkDeviceOffline (it would double-dispose), which is
        /// exactly why they were silently skipping this step and freezing a
        /// held note or CC into the slot after the endpoint vanished.</para></summary>
        private void NeutralizeMappedOutputsFor(UserDevice ud)
        {
            if (ud == null) return;
            ud.ClearRuntimeState();

            // The trackball's per-device state (#291). Both momentum tables key
            // on the device guid, so an unplugged pad's balls stayed in them for
            // the life of the process. This is the third of the three reset
            // sites the issue named, after the profile switch and the per-slot
            // eviction, and it rides the teardown every removal path already
            // funnels through (unplug, MIDI endpoint loss, NFC reader loss).
            PadForge.Engine.Common.Mapping.SourceCoercion.ResetTouchMomentumForDevice(
                ud.InstanceGuid.ToString());

            // The IR pointer's held aim (#485) keys on the device guid the same
            // way, so a remote that reconnects starts from center.
            PadForge.Engine.Common.Mapping.SourceCoercion.ForgetIrPointerForDevice(
                ud.InstanceGuid.ToString());

            // Voice pulse arrays key on the pad guid the same way (#317):
            // a removed device's pulses ride the same teardown funnel.
            PadForge.Common.Input.VoicePulse.Forget(ud.InstanceGuid);

            NeutralizeOutputStates(ud);
        }

        /// <summary>Lets go of what the device holds in every controller it is
        /// assigned to.</summary>
        private void NeutralizeOutputStates(UserDevice ud)
        {
            var allSettings = SettingsManager.UserSettings;
            if (allSettings != null)
            {
                lock (allSettings.SyncRoot)
                {
                    foreach (var us in allSettings.Items)
                    {
                        if (us == null || us.InstanceGuid != ud.InstanceGuid) continue;
                        NeutralizeOutputStates(us);
                    }
                }
            }
        }

        /// <summary>Publishes the released state of all nine outputs a
        /// setting's device feeds its slot. Step 4 merges every setting on a
        /// slot with no online check, so an output left out kept a dropped
        /// device's last frame in the slot for as long as another device
        /// kept the slot active: a mouse button held at the drop stayed
        /// down, a gyro kept turning the cursor on every poll, a finger
        /// stayed on the touchpad, an Extended button or a MIDI note stayed
        /// held.
        ///
        /// <para>The raw HID and MIDI states keep their shape and go to rest
        /// in fresh arrays. Published arrays are never written after publish
        /// (Step 3's contract), the MIDI controller sends a note off only for
        /// a note its state still indexes, and a trigger rests at
        /// short.MinValue rather than zero (RawHidState.ClearToRest). A state
        /// already at rest publishes nothing, so Step 3's per-frame call for
        /// a removed device allocates once.</para></summary>
        private void NeutralizeOutputStates(UserSetting us)
        {
            us.OutputState = default;
            us.RawMappedState = default; // the preview must not freeze on a removed device
            us.MotionRowsOutputState = default;
            us.PressureOutputState = default;
            us.KbmRawOutputState = default;
            us.VrRawOutputState = default;
            us.TouchpadOutputState = default;

            int slot = us.MapTo;
            CustomControllerLayout layout = slot >= 0 && slot < MaxPads ? SlotCustomLayouts[slot] : default;
            var raw = us.RawHidOutputState;
            if (!RawAtRest(in raw, in layout))
            {
                var rest = new RawHidState
                {
                    Axes = raw.Axes == null ? null : new short[raw.Axes.Length],
                    Buttons = raw.Buttons == null ? null : new uint[raw.Buttons.Length],
                    Povs = raw.Povs == null ? null : new int[raw.Povs.Length],
                    HardwareAxes = raw.HardwareAxes == null ? null : new short[raw.HardwareAxes.Length],
                };
                rest.ClearToRest(in layout);
                us.RawHidOutputState = rest;
            }

            var midi = us.MidiRawOutputState;
            if (!MidiAtRest(in midi))
            {
                var rest = new MidiRawState
                {
                    CcValues = midi.CcValues == null ? null : new byte[midi.CcValues.Length],
                    Notes = midi.Notes == null ? null : new bool[midi.Notes.Length],
                };
                rest.Clear();
                us.MidiRawOutputState = rest;
            }
        }

        /// <summary>True when <paramref name="s"/> holds what
        /// RawHidState.ClearToRest leaves for <paramref name="layout"/>: sticks
        /// at zero, triggers at short.MinValue, buttons up, hats centered. A
        /// never-populated state (null arrays) is at rest.</summary>
        private static bool RawAtRest(in RawHidState s, in CustomControllerLayout layout)
        {
            int axes = s.Axes?.Length ?? 0;
            for (int i = 0; i < axes; i++)
                if (s.Axes[i] != (layout.IsTriggerSlot(i) ? short.MinValue : (short)0)) return false;
            if (s.HardwareAxes != null)
                for (int i = 0; i < s.HardwareAxes.Length; i++)
                    if (s.HardwareAxes[i] != (i < axes && layout.IsTriggerSlot(i) ? short.MinValue : (short)0)) return false;
            if (s.Buttons != null)
                for (int i = 0; i < s.Buttons.Length; i++)
                    if (s.Buttons[i] != 0) return false;
            if (s.Povs != null)
                for (int i = 0; i < s.Povs.Length; i++)
                    if (s.Povs[i] != -1) return false;
            return true;
        }

        /// <summary>True when <paramref name="s"/> holds what
        /// MidiRawState.Clear leaves: every CC at center (64), every note
        /// off.</summary>
        private static bool MidiAtRest(in MidiRawState s)
        {
            if (s.CcValues != null)
                for (int i = 0; i < s.CcValues.Length; i++)
                    if (s.CcValues[i] != 64) return false;
            if (s.Notes != null)
                for (int i = 0; i < s.Notes.Length; i++)
                    if (s.Notes[i]) return false;
            return true;
        }

        // ─────────────────────────────────────────────
        //  Keyboard / Mouse enumeration
        // ─────────────────────────────────────────────

        /// <summary>
        /// Tracked Raw Input keyboard device handles.
        /// </summary>
        private readonly HashSet<IntPtr> _openedKeyboardHandles = new HashSet<IntPtr>();

        /// <summary>Tracked PTP device handles.</summary>
        private readonly HashSet<IntPtr> _openedPtpHandles = new();
        private readonly Dictionary<IntPtr, Guid> _ptpHandleToGuid = new();

        /// <summary>Fixed GUID for the merged touchpad aggregate device.</summary>
        private static readonly Guid PtpMergedGuid = new("50545000-ffff-ffff-5054-505450505450");
        private bool _ptpMergedCreated;
        private bool _ptpMouseRedirected;

        /// <summary>
        /// Tracked Raw Input mouse device handles.
        /// </summary>
        private readonly HashSet<IntPtr> _openedMouseHandles = new HashSet<IntPtr>();

        /// <summary>
        /// Processes pre-fetched keyboard device info and creates UserDevice
        /// records for any new keyboards. Returns true if a new keyboard was found.
        /// </summary>
        private bool EnumerateKeyboards(RawInputListener.DeviceInfo[] keyboards)
        {
            // Prune tracked handles whose UserDevice was removed (e.g. via UI "Remove").
            PruneOrphanedHandles(_openedKeyboardHandles, "keyboard");

            bool changed = false;

            foreach (var kb in keyboards)
            {
                if (_openedKeyboardHandles.Contains(kb.Handle))
                    continue;

                SdlKeyboardWrapper wrapper = null;
                try
                {
                    wrapper = new SdlKeyboardWrapper();
                    if (!wrapper.Open(kb))
                        continue;

                    UserDevice ud = FindOrCreateUserDevice(wrapper.InstanceGuid);
                    ud.LoadFromKeyboardDevice(wrapper);
                    ud.IsOnline = true;

                    _openedKeyboardHandles.Add(kb.Handle);
                    wrapper = null; // ownership transferred to UserDevice
                    MarkChanged(ref changed, "keyboard", $"+ {kb.Name} handle=0x{kb.Handle.ToInt64():X}");
                }
                catch (Exception ex)
                {
                    RaiseDeviceError($"Error opening keyboard ({kb.Name})", ex);
                }
                finally
                {
                    wrapper?.Dispose();
                }
            }

            return changed;
        }

        private readonly HashSet<IntPtr> _openedConsumerHandles = new HashSet<IntPtr>();

        /// <summary>
        /// Processes pre-fetched Consumer Control device info (issue #168) and
        /// creates UserDevice records for any new collections. Mirrors
        /// <see cref="EnumerateKeyboards"/>. Returns true if a new device was found.
        /// </summary>
        private bool EnumerateConsumerControls(RawInputListener.DeviceInfo[] consumers)
        {
            // Prune tracked handles whose UserDevice was removed (e.g. via UI "Remove").
            PruneOrphanedHandles(_openedConsumerHandles, "consumer");

            bool changed = false;

            foreach (var cc in consumers)
            {
                if (_openedConsumerHandles.Contains(cc.Handle))
                    continue;

                ConsumerControlWrapper wrapper = null;
                try
                {
                    wrapper = new ConsumerControlWrapper();
                    if (!wrapper.Open(cc))
                        continue;

                    UserDevice ud = FindOrCreateUserDevice(wrapper.InstanceGuid);
                    ud.LoadFromConsumerDevice(wrapper);
                    ud.IsOnline = true;

                    _openedConsumerHandles.Add(cc.Handle);
                    wrapper = null; // ownership transferred to UserDevice
                    MarkChanged(ref changed, "consumer", $"+ {cc.Name} handle=0x{cc.Handle.ToInt64():X}");
                }
                catch (Exception ex)
                {
                    RaiseDeviceError($"Error opening consumer control ({cc.Name})", ex);
                }
                finally
                {
                    wrapper?.Dispose();
                }
            }

            return changed;
        }

        /// <summary>
        /// Processes pre-fetched mouse device info and creates UserDevice
        /// records for any new mice. Returns true if a new mouse was found.
        /// </summary>
        private bool EnumerateMice(RawInputListener.DeviceInfo[] mice)
        {
            // Prune tracked handles whose UserDevice was removed (e.g. via UI "Remove").
            PruneOrphanedHandles(_openedMouseHandles, "mouse");

            bool changed = false;

            foreach (var mouse in mice)
            {
                if (_openedMouseHandles.Contains(mouse.Handle))
                    continue;

                // Skip if an existing device with the same path is already tracked
                // (possibly redirected to IntPtr.Zero by PTP). Don't re-create it.
                if (!string.IsNullOrEmpty(mouse.DevicePath))
                {
                    var existingUd = FindOnlineDeviceByDevicePath(mouse.DevicePath);
                    if (existingUd != null)
                        continue;
                }

                SdlMouseWrapper wrapper = null;
                try
                {
                    wrapper = new SdlMouseWrapper();
                    if (!wrapper.Open(mouse))
                        continue;

                    UserDevice ud = FindOrCreateUserDevice(wrapper.InstanceGuid);
                    ud.LoadFromMouseDevice(wrapper);
                    ud.IsOnline = true;

                    _openedMouseHandles.Add(mouse.Handle);
                    wrapper = null; // ownership transferred to UserDevice
                    MarkChanged(ref changed, "mouse", $"+ {mouse.Name} handle=0x{mouse.Handle.ToInt64():X}");
                }
                catch (Exception ex)
                {
                    RaiseDeviceError($"Error opening mouse ({mouse.Name})", ex);
                }
                finally
                {
                    wrapper?.Dispose();
                }
            }

            return changed;
        }

        // MIDI input endpoints (Phase 1e, issue #128). The endpoint query
        // (WinRT under Windows MIDI Services, WinMM under the legacy API)
        // runs on a background task. The polling thread consumes the latest
        // cached snapshot, mirroring the Raw Input keyboard/mouse
        // enumeration above.
        private readonly Dictionary<string, MidiInputDevice> _openedMidiInputs =
            new Dictionary<string, MidiInputDevice>(StringComparer.OrdinalIgnoreCase);
        private readonly object _midiInputsLock = new object();
        private volatile List<(string Id, string Name)> _cachedMidiEndpoints;
        private volatile bool _midiEnumRunning;

        /// <summary>The endpoint query asked the MIDI service for every
        /// endpoint on every device pass (2 s). An endpoint comes and goes as
        /// a device node, a change the main window counts, so the query runs
        /// on every pass for the gate's settle window after one, and on the
        /// next pass after a new backend, a query that failed, a list dropped
        /// by a shutdown or resume, or an event of the endpoint watch
        /// (<see cref="IMidiBackend.WatchEndpoints"/>). A Windows MIDI
        /// Services backend watches the endpoints from its first query, and
        /// the watch reports a renamed endpoint and one the service adds with
        /// no device node. With no watch reporting, which is the legacy API
        /// and a watch that could not start or has ended, the query runs
        /// after 15 s all the same and on every pass while any endpoint is
        /// listed. The service check runs on every pass while the probe has
        /// recorded a MIDI service instance to watch
        /// (<see cref="MidiWorkerDue"/>).</summary>
        private readonly DeviceScanGate _midiScan = new(15000);
        /// <summary>The gate while the endpoint watch reports: a device
        /// change and its settle window, and no rescan.</summary>
        private readonly DeviceScanGate _midiScanWatched = new(DeviceScanGate.NoRescan);
        /// <summary>The gates' asks, made once, so a device pass allocates
        /// nothing for them.</summary>
        private Func<bool> _midiGateAsk, _midiWatchedGateAsk;
        private volatile bool _midiEnumAgain = true;
        /// <summary>The endpoint watch's events: the next pass queries.</summary>
        private Action _midiEndpointsChanged;

        /// <summary>Whether this pass's worker runs the endpoint query: when
        /// it is asked for again, when no list was read, while the last list
        /// holds an endpoint and no endpoint watch reports
        /// (<paramref name="watched"/>), or when the gate says. The gate is
        /// asked only when nothing else asks for the query, since a yes
        /// counts as the walk.</summary>
        internal static bool MidiQueryDue(bool again, List<(string Id, string Name)> listed, Func<bool> changed, bool watched = false)
            => again || listed == null || (!watched && listed.Count > 0) || changed();

        /// <summary>Whether a query's list holds the normal message endpoints
        /// the endpoint watch lists, by id. True with no watch reporting
        /// (<paramref name="watched"/> answers null). A read of the watch's
        /// list that throws, which a change made while it is read does,
        /// disagrees.</summary>
        internal static bool MidiQueryAgrees(List<(string Id, string Name)> found, Func<List<string>> watched)
        {
            List<string> ids;
            try { ids = watched(); }
            catch { return false; }
            if (ids == null) return true;
            if (found == null) return false;
            var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var endpoint in found) listed.Add(endpoint.Id);
            return listed.SetEquals(ids);
        }

        /// <summary>Whether this pass starts the MIDI worker: for the endpoint
        /// query, or for the service check while a MIDI backend runs through a
        /// service instance the probe recorded
        /// (<see cref="MidiVirtualController.ServiceInstanceRecorded"/>). With
        /// neither the worker had nothing to do: the check returns at once
        /// with no instance, and the service's presence it reads first is
        /// read again by every query before the watchdog needs it.</summary>
        internal static bool MidiWorkerDue(bool query, bool serviceInstanceRecorded) => query || serviceInstanceRecorded;
        // When the worker's endpoint query began, or 0 while it has not yet:
        // the worker first waits for the availability probe. Written by the
        // worker, read by the polling thread.
        private long _midiEnumQueryStartedMs;
        private long _midiEnumRescueMs;
        private volatile bool _midiInputsSuppressed;

        /// <summary>How long an endpoint query may stay in flight before the
        /// watchdog acts: as long as the availability probe's bound. Tests
        /// shorten it.</summary>
        internal int MidiEnumHungMs = 10_000;

        // NFC PC/SC readers (Phase 1f, issue #150). The monitor service owns
        // the PC/SC context + its own event thread. This sweep just mirrors
        // the visible reader set into UserDevices, like the MIDI sweep above.
        private readonly Dictionary<string, NfcReaderDevice> _openedNfcReaders =
            new Dictionary<string, NfcReaderDevice>(StringComparer.OrdinalIgnoreCase);
        private readonly object _nfcReadersLock = new object();
        // Retry throttle for starting the NFC monitor. Not a permanent latch:
        // if the Smart Card service is down at launch, Start() fails, and we
        // retry on a WALL-CLOCK interval so a service/reader that appears later
        // in the session is still picked up (self-healing like the MIDI sweep).
        // Wall-clock, not a poll counter: the device sweep runs at the
        // enumeration cadence (~2 s), not the pipeline rate, so a poll-count
        // throttle sized for 60 Hz would stretch a "5 s" retry to ~10 minutes.
        private long _nfcNextStartTicks; // Environment.TickCount64 of the next allowed Start attempt
        // Set true by ShutdownNfcReaders so a poll thread still inside Phase 1f
        // after the engine stop (the InputManager.Stop join can time out) cannot
        // re-Start a fresh monitor + context after teardown. Mirrors the MIDI
        // _midiInputsSuppressed latch.
        private volatile bool _nfcInputsSuppressed;
        private const int _nfcStartRetryMs = 5000;

        // Handheld PC hidden buttons and system motion (Phase 1h, issue
        // #343). The button row itself opens without I/O. The vendor HID
        // enumeration and opens, the sensor query, and the daemon scan are
        // blocking, so a worker does them on the sweep cadence and the poll
        // thread only registers and retires rows (the headset split).
        private volatile HandheldButtonsDevice _handheldDevice;
        private volatile SystemMotionDevice _systemMotionDevice;
        private readonly object _handheldLock = new object();
        private volatile bool _handheldSweepRunning;
        private volatile bool _handheldInputsSuppressed;
        private long _handheldNextSweepTicks;
        private const int _handheldSweepIntervalMs = 4000;
        // Worker's answer on the sensor stack: null until the first probe.
        private volatile SystemMotionDevice _systemMotionPending;
        private volatile bool _systemMotionProbed;
        private volatile bool _systemMotionOpenFailed;

        // Head tracker (Phase 1i, issue #355). The row opens without
        // blocking I/O (a UDP bind, a file mapping), so the poll thread
        // runs the whole lifecycle itself.
        private volatile HeadTrackerDevice _headTrackerDevice;
        private readonly object _headTrackerLock = new object();
        private volatile bool _headTrackerInputsSuppressed;

        // Logitech G-keys (issue #454). The row opens without blocking I/O
        // beyond a registry read and a library load, so the poll thread runs
        // the whole lifecycle itself, the head tracker's shape.
        private volatile LogitechGKeysDevice _logitechGKeysDevice;
        private readonly object _logitechGKeysLock = new object();
        private volatile bool _logitechGKeysInputsSuppressed;
        private int _logitechGKeysVersion;
        // A row whose SDK never started is retried on this cadence, so a user
        // who acts on the status line sees it take effect.
        private const int _logitechGKeysRetryIntervalMs = 5000;
        private long _logitechGKeysRetryTicks;

        /// <summary>The live G-Keys row, null while the feature is off. Read
        /// by InputService.UpdateGKeysStatus, which writes the G-Keys line in
        /// Settings' Hardware Support card.</summary>
        internal LogitechGKeysDevice LogitechGKeys => _logitechGKeysDevice;

        // Analog keyboards (Phase 1k, issue #468). Discovery and the open are
        // blocking HID I/O, so a worker performs them and the poll thread
        // only registers finished rows and retires vanished or dead ones, the
        // headset sweep's shape (Phase 1g), gated by the Settings switch like
        // the G-keys row.
        private readonly Dictionary<string, AnalogKeyboardDevice> _openedAnalogKeyboards =
            new Dictionary<string, AnalogKeyboardDevice>(StringComparer.OrdinalIgnoreCase);
        private readonly List<AnalogKeyboardDevice> _analogPendingRegister = new List<AnalogKeyboardDevice>();
        private readonly object _analogLock = new object();
        private volatile bool _analogSweepRunning;
        private volatile bool _analogInputsSuppressed;
        // Rows open or waiting to register, so the switched-off steady state
        // costs three volatile reads.
        private volatile bool _analogAnyRows;
        // Latest sweep's present paths. Null until the first sweep completes,
        // so nothing is retired on a cold cache.
        private volatile HashSet<string> _analogPresentPaths;
        private long _analogNextSweepTicks;
        // When each collection that failed to open, or whose reader gave up,
        // may be tried again.
        private readonly Dictionary<string, long> _analogRetryAt =
            new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        // Collections every matching route talked to and none recognized.
        // They are left alone while they stay plugged in, so a keyboard of
        // another make never sees a route's handshake twice.
        private readonly HashSet<string> _analogNotSupported =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // The route that opened each collection, or proved it its own, kept
        // while the collection stays present. A reopen runs only that route,
        // the way a reference reconnects to a keyboard it claimed.
        private readonly Dictionary<string, string> _analogClaims =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // After a timed retry, the routes that asked for it. The retry runs
        // only those, so a route that refused the keyboard does not hear it
        // again.
        private readonly Dictionary<string, string[]> _analogRetryRoutes =
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        // Collections due for a reopen on a route's timer, with the candidate
        // each was found as, so the reopen needs no enumeration: a route's
        // timer can be shorter than the sweep's.
        private readonly Dictionary<string, AnalogKeyboardCandidate> _analogReopen =
            new Dictionary<string, AnalogKeyboardCandidate>(StringComparer.OrdinalIgnoreCase);
        // Earliest due reopen, read by the poll thread without the lock.
        private long _analogNextReopenTicks = long.MaxValue;
        // Failed reopens in a row of a claimed collection, for a route whose
        // reference stops retrying after a few (ReconnectTries).
        private readonly Dictionary<string, int> _analogReopenFailures =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        // Rows being stopped on the thread pool. Their route may still be
        // putting the keyboard back, so no new session opens that keyboard
        // until the stop ends, and shutdown waits for every stop.
        private readonly Dictionary<AnalogKeyboardDevice, Task> _analogDisposing =
            new Dictionary<AnalogKeyboardDevice, Task>();
        // The sweep or reopen worker, which shutdown lets finish an open in
        // flight before the teardowns.
        private volatile Task _analogWorker;
        private const int _analogSweepIntervalMs = 3000;
        // A collection that would not open, or whose reader gave up (a polled
        // keyboard that never answers), waits this long before another try,
        // unless its route reconnects on a timer of its own.
        private const int _analogOpenRetryMs = 60000;

        /// <summary>The open analog keyboard rows, a snapshot for the
        /// Settings status line.</summary>
        internal AnalogKeyboardDevice[] AnalogKeyboards
        {
            get
            {
                lock (_analogLock)
                {
                    var rows = new AnalogKeyboardDevice[_openedAnalogKeyboards.Count];
                    _openedAnalogKeyboards.Values.CopyTo(rows, 0);
                    return rows;
                }
            }
        }

        /// <summary>The live Head Tracker row, null while the feature is off
        /// or the row is retired. Read by the status lane that writes its line on Extras and Home
        /// (InputService.UpdateHeadTrackingStatus), which keys its cache on
        /// the instance plus <see cref="HeadTrackerDevice.StatusVersion"/>,
        /// so a reopen (new instance, version back at 0) still rebuilds.</summary>
        internal HeadTrackerDevice HeadTracker => _headTrackerDevice;

        // Sony headset head trackers (Phase 1g, issue #188). Discovery,
        // qualification (Bluetooth feature-report reads) and the enable
        // sequence are all blocking device I/O, so the worker does the
        // whole open and the poll thread only registers finished devices
        // and retires vanished ones.
        private readonly Dictionary<string, SonyHeadsetMotionDevice> _openedHeadsets =
            new Dictionary<string, SonyHeadsetMotionDevice>(StringComparer.OrdinalIgnoreCase);
        private readonly List<SonyHeadsetMotionDevice> _headsetPendingRegister =
            new List<SonyHeadsetMotionDevice>();
        private readonly object _headsetLock = new object();
        private volatile bool _headsetSweepRunning;
        private volatile bool _headsetInputsSuppressed;
        // Latest sweep's present qualified paths. Null until the first
        // sweep completes so nothing is retired on a cold cache.
        private volatile HashSet<string> _headsetPresentPaths;
        private long _headsetNextSweepTicks;
        private readonly Dictionary<string, long> _headsetOpenFailedAt =
            new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        // Wall-clock cadence like the NFC retry throttle: the sweep opens
        // handles across the HID tree, so it runs well below the ~2 s
        // device-sweep rate.
        private const int _headsetSweepIntervalMs = 3000;

        /// <summary>The sweep walks every HID interface and every present
        /// device node of every class. A tracker comes or goes as a device
        /// change the main window counts, and its node can fail its start a
        /// moment later with no change of its own, so with nothing in flight
        /// the sweep runs on the first pass and every 3 s for the gate's
        /// settle window after a change. With nothing changed it looks on the
        /// old 15 s timer (<see cref="_headsetTimed"/>) and sweeps only when
        /// the look finds something a sweep would act on.
        /// It keeps the 3 s interval while a known tracker is absent (its
        /// reconnect is caught by asking for its HID service), a failed node
        /// waits for its rebind, an open waits for its retry, the last
        /// enumeration failed, or a tracker waits to be registered, and from
        /// the poll thread's retiring an opened tracker to the sweep that
        /// opens it again.</summary>
        private readonly DeviceScanGate _headsetScan = new(OnlyOnDeviceChanges);
        /// <summary>The gate's ask, made once, so a device pass allocates
        /// nothing for it.</summary>
        private Func<bool> _headsetGateAsk;
        private volatile bool _headsetKeepSweeping = true;
        private volatile int _headsetRepairMatches;
        private volatile bool _headsetEnumFailed;

        /// <summary>The 15 s timer the sweep ran on before, asked on the same
        /// passes the gate is, so its looks fall where the old timed sweeps
        /// did, and the passes it sets the 3 s interval from are the old
        /// ones: the first sweep after a change comes when it came before.</summary>
        private readonly DeviceScanGate _headsetTimed = new(15000);
        private Func<bool> _headsetTimedAsk;

        /// <summary>The HID interfaces present at the start of the last
        /// sweep, the worker's.</summary>
        private string[] _headsetHidPaths;

        /// <summary>Set when the poll thread retired an opened tracker (a dead
        /// reader, a row the user removed), which the next sweep opens
        /// again. It keeps the 3 s interval until that sweep starts.</summary>
        private volatile bool _headsetRetired;

        /// <summary>What a pass starts.</summary>
        internal enum HeadsetLook
        {
            None,
            /// <summary>Read the HID interface list and the failed tracker
            /// check, and sweep when either found work.</summary>
            Look,
            Sweep,
        }

        /// <summary>What to start now. Work in flight sweeps on the interval
        /// and asks neither gate. Otherwise both gates are asked, so the timer
        /// walks as the old gate did: a change sweeps, the timer looks.</summary>
        internal static HeadsetLook HeadsetSweepKind(bool running, long now, long nextAt, bool keepSweeping, Func<bool> changed, Func<bool> timed)
        {
            if (running || now < nextAt) return HeadsetLook.None;
            if (keepSweeping) return HeadsetLook.Sweep;
            bool c = changed();
            bool t = timed();
            return c ? HeadsetLook.Sweep : t ? HeadsetLook.Look : HeadsetLook.None;
        }

        /// <summary>Whether a timed look finds work a sweep would do, with
        /// nothing in flight: a tracker retired while its node may remain, the
        /// HID interfaces moved or could not be read, or the failed tracker
        /// check found a head-tracker node that failed its start (or Windows
        /// did not say). Otherwise a sweep would enumerate the same interfaces
        /// into the same cached verdicts and find no failed tracker.</summary>
        internal static bool HeadsetLookFindsWork(bool retired, string[] lastPaths, string[] paths, int failedTrackers)
        {
            if (retired || paths == null || lastPaths == null || failedTrackers != 0) return true;
            if (paths.Length != lastPaths.Length) return true;
            for (int i = 0; i < paths.Length; i++)
                if (!string.Equals(paths[i], lastPaths[i], StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>Test seam: the HID interface list in place of Windows.</summary>
        internal static Func<string[]> HeadsetHidPathsSeam;

        /// <summary>Whether the sweep just ended left work for the next
        /// interval. A known or persisted tracker counts only while no opened
        /// tracker carries its address: an open one is present, and its
        /// leaving is a device change or a retirement.</summary>
        private bool HeadsetSweepMustRepeat()
        {
            if (_headsetEnumFailed || _headsetRepairMatches > 0) return true;
            ulong[] persisted = SonyHeadsetMotionRuntime.GetPersistedAddresses();
            lock (_headsetLock)
            {
                if (_headsetOpenFailedAt.Count > 0 || _headsetPendingRegister.Count > 0) return true;
                foreach (ulong address in persisted)
                    if (!HeadsetAddressOpen(address)) return true;
                foreach (ulong address in _headsetKnownAddresses)
                    if (!HeadsetAddressOpen(address)) return true;
                return false;
            }
        }

        /// <summary>Whether an opened tracker carries the address. Under
        /// <see cref="_headsetLock"/>.</summary>
        private bool HeadsetAddressOpen(ulong address)
        {
            foreach (var dev in _openedHeadsets.Values)
                if (dev.BluetoothAddress == address) return true;
            return false;
        }
        private const int _headsetOpenRetryMs = 60000;
        // Unattended rebind of a failed-start head-tracker node (worker
        // thread). Every sweep looks, so a node that fails right after a
        // Bluetooth connect is fixed within one sweep interval. The look
        // reads the failed children of present Bluetooth nodes and their
        // hardware ids (HeadsetTrackerRepair.FailedTrackerChildren), which
        // are the nodes the walk of every node of every class tests, and
        // walks only when that read got no answer. The backoff is per
        // node instance, so only a node that refuses to start under the
        // inbox driver is left alone between retries. A blanket 30 s cooldown here was the
        // owner-reported 10-20 s connect-to-row latency.
        private string _headsetLastRebindInstance;
        private long _headsetLastRebindTicks;
        private const int _headsetRebindRetryMs = 60000;

        /// <summary>Test seam: the failed tracker check in place of
        /// Windows.</summary>
        internal static Func<PadForge.Services.HeadsetTrackerRepair.FailedTrackers> HeadsetFailedTrackersSeam;

        /// <summary>The walk of every node for failed head-tracker nodes.</summary>
        internal delegate int FailedStartWalk(out string instanceId, out string hardwareId);

        /// <summary>Test seam: the walk in place of Windows.</summary>
        internal static FailedStartWalk HeadsetWalkSeam;

        /// <summary>Test seam: the tracker enumeration in place of
        /// Windows.</summary>
        internal static Func<List<SonyHeadsetMotionRuntime.Candidate>> HeadsetEnumerateSeam;

        /// <summary>Whether a sweep walks every node for a head-tracker node
        /// that failed its start: only when the failed tracker check got no
        /// answer (-1). Otherwise its count, instance and hardware id are the
        /// ones the walk finds.</summary>
        internal static bool HeadsetRepairWalkDue(int failedTrackers) => failedTrackers < 0;

        /// <summary>Whether a walk that found <paramref name="matches"/>
        /// failed nodes rebinds the one it found: a node other than the last
        /// one bound, or the last one past its retry time.</summary>
        internal static bool HeadsetRebindDue(int matches, string instance, string lastInstance, long now, long lastRebindTicks)
            => matches == 1
               && (!string.Equals(instance, lastInstance, StringComparison.OrdinalIgnoreCase)
                   || now - lastRebindTicks > _headsetRebindRetryMs);
        // One-shot PnP-tree identity mining (see the sweep comment).
        private volatile bool _headsetMinedPnpTree;
        // Trackers that qualified this session, by paired-device address.
        // When one's HID node vanishes (the XM5 drops the sensor channel
        // spontaneously: hardware-observed Win32 1167 + node removal,
        // 2026-08-07) the sweep re-requests its HID service. The absence
        // check and the connection probe are cheap cached reads, so they
        // run EVERY sweep. Only an ISSUED service request carries a
        // per-address cooldown. A blanket 20 s gate here made a headset
        // that reconnected right after an attempt wait out the window
        // (owner-measured 25-30 s to reappear).
        private readonly HashSet<ulong> _headsetKnownAddresses = new HashSet<ulong>();
        private readonly Dictionary<ulong, long> _headsetServiceRequestAt = new Dictionary<ulong, long>();
        private const int _headsetServiceRequestIntervalMs = 20000;

        /// <summary>
        /// Tears down every open MIDI input connection and the shared input
        /// session, and suppresses Phase 1e until <see cref="ResumeMidiInputs"/>.
        /// Called by the release before an uninstall of the older Windows
        /// MIDI Services runtime
        /// (<see cref="MidiRuntimeSwitch.ReleaseForUninstall"/>), on its
        /// worker, so no in-process runtime objects are alive while the
        /// uninstaller runs. A teardown whose release was given up on by
        /// then (<see cref="MidiRuntimeSwitch.CallerGaveUp"/>) closes nothing
        /// and leaves Phase 1e running.
        /// </summary>
        public void ShutdownMidiInputs()
        {
            _midiInputsSuppressed = true;
            // The release this teardown belongs to may have been given up
            // on in the instant before, by a call that then resumed MIDI
            // input. That resume came before the line above and is lost
            // behind it, and the session's teardown below can hang on a
            // wedged service with nothing left to resume input. So a
            // teardown whose release was given up on closes nothing. A call
            // that gives up after this look resumes after the suppression,
            // and its resume stands.
            if (MidiRuntimeSwitch.CallerGaveUp)
            {
                _midiInputsSuppressed = false;
                return;
            }
            _cachedMidiEndpoints = null;
            lock (_midiInputsLock)
            {
                foreach (var kvp in _openedMidiInputs)
                {
                    var ud = FindFirstDeviceByInstanceGuid(kvp.Value.InstanceGuid);
                    if (ud != null)
                    {
                        // PadForge's own close: no connection overlay (#600 item 42).
                        PadForge.Engine.OwnDrops.Row(ud.InstanceGuid);
                        ud.IsOnline = false;
                        ud.Device = null;
                        // Same neutralize the unplug path performs. This is not
                        // only an app-shutdown path: it also runs before a
                        // Windows MIDI Services uninstall, with the app still
                        // live, and Step 3 keeps the last OutputState for an
                        // offline device. A note or CC held at that moment
                        // stayed stamped on the slot's combined output.
                        NeutralizeMappedOutputsFor(ud);
                    }
                    kvp.Value.Dispose();
                }
                _openedMidiInputs.Clear();
            }
            MidiInputRuntime.Shutdown();
        }

        /// <summary>
        /// Lifts <see cref="ShutdownMidiInputs"/>. The last release that
        /// holds MIDI released calls it as it ends
        /// (<see cref="MidiRuntimeSwitch.EndUninstall"/>): once the older
        /// runtime's uninstaller has exited, whatever its outcome, or never
        /// started. A release that missed its bound calls it too, with no
        /// uninstaller run: at once as the call that waited on it gives up,
        /// when its worker had begun closing MIDI input, and again when that
        /// worker undoes itself. The next Phase 1e sweep enumerates through
        /// whichever API the next availability probe picks: the in-box API
        /// where Windows has it, the older runtime if it is still installed,
        /// else the legacy API.
        /// </summary>
        public void ResumeMidiInputs()
        {
            _cachedMidiEndpoints = null;
            _midiInputsSuppressed = false;
        }

        /// <summary>
        /// Phase 1e: registers MIDI input endpoints as input devices and
        /// marks vanished ones offline. PadForge's own MIDI virtual
        /// controller endpoints are deliberately included. Assigning one
        /// as an input to another slot is the no-hardware loopback path.
        /// </summary>
        private readonly Dictionary<string, long> _midiOpenFailedAt = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The backend generation the open MIDI inputs belong to
        /// (<see cref="MidiVirtualController.Generation"/>).</summary>
        private int _midiInputGeneration = MidiVirtualController.Generation;

        /// <summary>Closes every open MIDI input and the shared session after
        /// the backend they came from was torn down. Mirrors
        /// <see cref="ShutdownMidiInputs"/> without the suppression, and drops
        /// the session without waiting on it.</summary>
        private void DropMidiInputsForNewBackend()
        {
            _cachedMidiEndpoints = null;
            lock (_midiInputsLock)
            {
                foreach (var kvp in _openedMidiInputs)
                {
                    var ud = FindFirstDeviceByInstanceGuid(kvp.Value.InstanceGuid);
                    if (ud != null)
                    {
                        // The endpoint is still there and the sweep opens it
                        // again: PadForge's own drop, with no connection overlay
                        // (#600 item 42).
                        PadForge.Engine.OwnDrops.Row(ud.InstanceGuid);
                        ud.IsOnline = false;
                        ud.Device = null;
                        NeutralizeMappedOutputsFor(ud);
                    }
                    kvp.Value.Dispose();
                }
                _openedMidiInputs.Clear();
                _midiOpenFailedAt.Clear();
            }
            MidiInputRuntime.ResetSession();
        }

        /// <summary>Closes any open loopback input connections to the
        /// given PadForge MIDI endpoint. MUST run before that endpoint's
        /// device-side teardown: tearing down a virtual endpoint while
        /// this process still holds a client connection to it is the
        /// deterministic midisrv wedge (bench 2026-07-23: every switch
        /// away from a working MIDI slot with the loopback open left the
        /// service hung past SCM control). Callers demote the endpoint's
        /// registry claim first (MidiVirtualController.MarkClosing) so
        /// the scanner cannot reopen it in this window.</summary>
        internal void CloseMidiInputsForEndpoint(string uniqueEndpointId)
        {
            if (string.IsNullOrEmpty(uniqueEndpointId)) return;
            lock (_midiInputsLock)
            {
                List<string> matches = null;
                foreach (var kvp in _openedMidiInputs)
                    if (kvp.Key.IndexOf(uniqueEndpointId, StringComparison.OrdinalIgnoreCase) >= 0)
                        (matches ??= new List<string>()).Add(kvp.Key);
                if (matches == null) return;
                foreach (var id in matches)
                {
                    var dev = _openedMidiInputs[id];
                    var ud = FindFirstDeviceByInstanceGuid(dev.InstanceGuid);
                    if (ud != null)
                    {
                        // PadForge's own endpoint, closed by PadForge: no
                        // connection overlay (#600 item 42).
                        PadForge.Engine.OwnDrops.Row(ud.InstanceGuid);
                        ud.IsOnline = false;
                        ud.Device = null;
                        // Closing one endpoint while the app runs on. Same
                        // neutralize the unplug path performs, for the same
                        // reason: without it a held note or CC survives the
                        // close on the slot's combined output.
                        NeutralizeMappedOutputsFor(ud);
                    }
                    dev.Dispose();
                    _openedMidiInputs.Remove(id);
                }
            }
        }

        private readonly UserSetting[] _midiAssignedProbe = new UserSetting[1];

        /// <summary>Whether a Remote Link peer's slot has this MIDI input
        /// assigned right now, set by the owner of the link. Remote Link
        /// shares every online MIDI input, and under the legacy API an
        /// unassigned one was listed but never opened, so a peer that
        /// assigned it read rest forever.</summary>
        internal Func<Guid, bool> RemoteMidiInputDemand;

        /// <summary>Whether any slot has the MIDI input device assigned: a
        /// slot on this PC, or a Remote Link peer's slot
        /// (<see cref="RemoteMidiInputDemand"/>). Polling thread only (the
        /// probe buffer is shared).</summary>
        private bool IsMidiInputAssigned(Guid instanceGuid)
        {
            var settings = SettingsManager.UserSettings;
            if (settings != null && settings.FindByInstanceGuid(instanceGuid, _midiAssignedProbe) > 0) return true;
            return RemoteMidiInputDemand?.Invoke(instanceGuid) == true;
        }

        /// <summary>The legacy API's open rule for a port already listed:
        /// open it once a slot has it, close it once none does. A failed open
        /// keeps the port listed and backs off like a first open.</summary>
        private void SyncAssignedMidiInput(MidiInputDevice dev, string id, long now)
        {
            bool assigned = IsMidiInputAssigned(dev.InstanceGuid);
            if (assigned && !dev.IsOpen)
            {
                if (dev.Open()) _midiOpenFailedAt.Remove(id);
                else _midiOpenFailedAt[id] = now;
            }
            else if (!assigned && dev.IsOpen)
            {
                dev.Close();
            }
        }

        private bool UpdateMidiInputDevices()
        {
            if (_midiInputsSuppressed)
                return false;

            // A backend torn down since these inputs opened (a runtime
            // install, or a service restart, PadForge's own or one made under
            // it) left their connections and the shared session talking to
            // nothing, and an endpoint that comes back under the same id was
            // never reopened.
            // Close them all without waiting, forget the open failures, and
            // let this sweep open everything again on the current backend.
            int generation = MidiVirtualController.Generation;
            if (generation != _midiInputGeneration)
            {
                _midiInputGeneration = generation;
                DropMidiInputsForNewBackend();
                _midiEnumAgain = true;
            }

            // The query runs on a worker, one at a time. A result from an
            // older generation is dropped: its backend is gone, and it must
            // not refill the snapshot the drop above cleared. A query that
            // stays in flight past MidiEnumHungMs is stuck behind the MIDI
            // service (a WinMM count waits on the lock a hung port open or
            // close holds in wdmaud2, Microsoft's MidiSrvPorts.cpp), and its
            // gate never cleared, so input discovery stopped for the session
            // with nothing in the log. The watchdog writes a diagnostics line
            // that says what follows, and asks for a service restart, as the
            // probe's recovery does, which frees the query. It asks only
            // where a restart can follow. A classic driver's hang (Windows
            // before 24H2, Legacy API mode, the legacy API in Hybrid mode)
            // gets none, and the query's gate stays set until the driver
            // answers. Inside another restart's cooldown none is asked for
            // either, and the watchdog looks again when it next fires.
            //
            // The watchdog times the query alone. The worker first waits for
            // the availability probe, up to the same 10 s, and that wait is
            // not the query's: a probe that hangs has a recovery of its own,
            // which also knows whether the hang is one a restart can reach.
            long midiEnumNow = Environment.TickCount64;
            if (!_midiEnumRunning)
            {
                bool watched = MidiVirtualController.Backend?.EndpointsWatched == true;
                bool query = watched
                    ? MidiQueryDue(_midiEnumAgain, _cachedMidiEndpoints, _midiWatchedGateAsk ??= () => _midiScanWatched.Due(Environment.TickCount64), watched: true)
                    : MidiQueryDue(_midiEnumAgain, _cachedMidiEndpoints, _midiGateAsk ??= () => _midiScan.Due(Environment.TickCount64));
                if (query) _midiEnumAgain = false;
                if (MidiWorkerDue(query, MidiVirtualController.ServiceInstanceRecorded))
                {
                    _midiEnumRunning = true;
                    Volatile.Write(ref _midiEnumQueryStartedMs, 0);
                    int enumGeneration = generation;
                    CountSweep(SweepSite.Midi);
                    Task.Run(() =>
                    {
                        try
                        {
                            // The watchdog below reads this answer on the poll
                            // thread, where the service manager is not asked.
                            _ = MidiServiceRecovery.ServiceExists;
                            // A MIDI service restarted under PadForge leaves every
                            // slot and input on a dead instance. A new generation
                            // rebuilds them.
                            MidiVirtualController.CheckServiceInstance();
                            if (!query) return;
                            // The watch starts before the query, so a change
                            // made while the query runs asks for the next one.
                            // A backend that cannot watch, or a watch that does
                            // not start, leaves the 15 s rescan in place.
                            var watching = MidiVirtualController.IsAvailable() ? MidiVirtualController.Backend : null;
                            watching?.WatchEndpoints(_midiEndpointsChanged ??= () => _midiEnumAgain = true);
                            var found = MidiInputRuntime.EnumerateEndpoints(
                                () => Volatile.Write(ref _midiEnumQueryStartedMs, Math.Max(1, Environment.TickCount64)));
                            if (MidiVirtualController.Generation == enumGeneration)
                                _cachedMidiEndpoints = found;
                            // A query that fails answers an empty or short list
                            // and throws nothing (FindAll and the backends catch).
                            // With no 15 s rescan behind it, a list the watch
                            // does not agree with asks for the next query.
                            if (watching != null && !MidiQueryAgrees(found, watching.WatchedNormalEndpointIds))
                                _midiEnumAgain = true;
                        }
                        catch (Exception ex)
                        {
                            _midiEnumAgain = true;
                            PadForge.Engine.SdlDiagLog.WriteLine(
                                $"MIDIINPUT endpoint query failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
                        }
                        finally { _midiEnumRunning = false; }
                    });
                }
            }
            else
            {
                long queryStartedMs = Volatile.Read(ref _midiEnumQueryStartedMs);
                if (queryStartedMs != 0
                    && midiEnumNow - queryStartedMs >= MidiEnumHungMs
                    && midiEnumNow - _midiEnumRescueMs >= MidiEnumHungMs)
                {
                    bool legacyCall = MidiVirtualController.Backend is MidiBackendLegacy;
                    string follows = MidiVirtualController.DescribeRestartRequest(legacyCall, out bool restarts);
                    if (_midiEnumRescueMs < queryStartedMs)
                        PadForge.Engine.SdlDiagLog.WriteLine(
                            $"MIDIINPUT endpoint query in flight {midiEnumNow - queryStartedMs} ms: {follows}");
                    _midiEnumRescueMs = midiEnumNow;
                    if (restarts)
                    {
                        CountSweep(SweepSite.MidiRestart);
                        Task.Run(() => MidiVirtualController.RestartService("a MIDI endpoint query hung", legacyCall));
                    }
                }
            }

            var endpoints = _cachedMidiEndpoints;
            if (endpoints == null)
                return false;

            bool changed = false;
            var current = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // The legacy API opens only ports assigned to a slot and lists
            // the rest unopened. On the classic MIDI stack (Windows before
            // 24H2, Legacy API mode) a port serves one program at a time, so
            // opening every port would lock the user's other MIDI programs
            // out of all of them. Windows MIDI Services endpoints take any
            // number of clients and all open.
            bool assignedOnly = MidiVirtualController.ActiveApi == MidiApiKind.Legacy;

            // The lock guards against ShutdownMidiInputs (the worker of the
            // MIDI runtime uninstall's release) racing this polling-thread
            // sweep.
            lock (_midiInputsLock)
            {
                // Re-check under the lock: ShutdownMidiInputs may have set
                // the flag (and disposed the session) between the unlocked
                // check above and acquiring the lock. Without this, a stale
                // endpoint snapshot would dev.Open() and lazily recreate the
                // MidiSession that uninstall is about to remove.
                if (_midiInputsSuppressed)
                    return false;

                long midiNow = Environment.TickCount64;
                foreach (var (id, name) in endpoints)
                {
                    current.Add(id);

                    // PadForge's own virtual-controller endpoints (the
                    // documented no-hardware loopback path) open ONLY while
                    // the owning MidiVirtualController in this process
                    // reports its device side fully connected. That is the
                    // authoritative state, not a name-plus-settle-time
                    // heuristic: a PadForge-shaped endpoint with no ready
                    // owner is either mid-create (the owner will flag ready
                    // when the service finishes) or a corpse stranded by a
                    // failed service-side teardown, and opening a corpse
                    // re-animates it inside the service (see
                    // MidiEndpointJanitor, which removes them instead).
                    if (MidiEndpointJanitor.IsPadForgeEndpointId(id)
                        && !_openedMidiInputs.ContainsKey(id)
                        && !MidiVirtualController.IsReadyEndpointInstance(id))
                        continue;

                    // A recent failed open backs off instead of re-poking a
                    // sick service every sweep.
                    if (_midiOpenFailedAt.TryGetValue(id, out long failedAt)
                        && midiNow - failedAt < 60_000)
                        continue;

                    if (_openedMidiInputs.TryGetValue(id, out var existing))
                    {
                        // If the user removed this device from the Devices page,
                        // the connection is still tracked but the UserDevice is
                        // gone. Reset tracking so it gets recreated. (Same
                        // pattern as the PTP phase above.)
                        if (FindFirstDeviceByInstanceGuid(existing.InstanceGuid) != null)
                        {
                            if (assignedOnly)
                                SyncAssignedMidiInput(existing, id, midiNow);
                            continue;
                        }
                        existing.Dispose();
                        _openedMidiInputs.Remove(id);
                    }

                    try
                    {
                        var dev = new MidiInputDevice(id, name);
                        if ((!assignedOnly || IsMidiInputAssigned(dev.InstanceGuid)) && !dev.Open())
                        {
                            dev.Dispose();
                            _midiOpenFailedAt[id] = midiNow;
                            continue;
                        }
                        _midiOpenFailedAt.Remove(id);

                        UserDevice ud = FindOrCreateUserDevice(dev.InstanceGuid, dev.ProductGuid);
                        ud.LoadFromExternalDevice(dev);
                        ud.IsOnline = true;
                        _openedMidiInputs[id] = dev;
                        MarkChanged(ref changed, "midi", $"+ {name}");
                    }
                    catch (Exception ex)
                    {
                        RaiseDeviceError($"Error opening MIDI endpoint '{name}'", ex);
                    }
                }

                // Endpoints that vanished since the last snapshot.
                List<string> gone = null;
                foreach (var kvp in _openedMidiInputs)
                    if (!current.Contains(kvp.Key))
                        (gone ??= new List<string>()).Add(kvp.Key);

                // Forget cooldown tracking for vanished ids so a
                // re-created endpoint starts fresh.
                if (_midiOpenFailedAt.Count > 0)
                {
                    List<string> stale = null;
                    foreach (var key in _midiOpenFailedAt.Keys)
                        if (!current.Contains(key)) (stale ??= new List<string>()).Add(key);
                    if (stale != null) foreach (var key in stale) _midiOpenFailedAt.Remove(key);
                }

                if (gone != null)
                {
                    foreach (var id in gone)
                    {
                        var dev = _openedMidiInputs[id];
                        var ud = FindFirstDeviceByInstanceGuid(dev.InstanceGuid);
                        if (ud != null)
                        {
                            ud.IsOnline = false;
                            ud.Device = null;
                            // Same neutralize MarkDeviceOffline performs. Without
                            // it a note or CC held when the endpoint vanished
                            // stayed stamped on the slot's combined output.
                            NeutralizeMappedOutputsFor(ud);
                        }
                        dev.Dispose();
                        _openedMidiInputs.Remove(id);
                        MarkChanged(ref changed, "midi", $"- {id}");
                    }
                }
            }

            return changed;
        }

        // ── Standalone microphones (issue #317) ──
        private readonly object _micDevicesLock = new object();
        private readonly Dictionary<string, MicrophoneInputDevice> _openedMicDevices =
            new Dictionary<string, MicrophoneInputDevice>(StringComparer.Ordinal);
        private long _micNextSweepTicks;
        private volatile bool _micInputsSuppressed;
        private volatile bool _micSweepRunning;
        private volatile Dictionary<string, string> _micEndpointSnapshot;
        private int _micSnapshotVersion;
        private int _micConsumedVersion = -1;
        private long _micReconcileAt;
        private const int _micSweepIntervalMs = 4000;

        /// <summary>The wait after one walk before the next, while Windows
        /// reports endpoint changes: a plug-in reports several at once, and
        /// they make one walk.</summary>
        private const int _micSweepAfterReportMs = 250;

        /// <summary>Windows' endpoint reports, registered by the first walk.
        /// Null while none is registered, and then the walk runs every
        /// <see cref="_micSweepIntervalMs"/>.</summary>
        private volatile MicEndpointWatch _micWatch;

        /// <summary>A watched list is walked after a device change too, at
        /// the 4 s interval through the gate's settle window, and every
        /// <see cref="MicBackstopMs"/> all the same, for a registration that
        /// stops reporting with no audio service restart to say so. A restart
        /// of AudioEndpointBuilder or Audiosrv registers again and walks at
        /// the next device pass (<see cref="AudioServiceWatch"/>). Asked on
        /// the polling thread only.</summary>
        private readonly DeviceScanGate _micScan = new(MicBackstopMs);

        /// <summary>The longest time between two walks of a watched list.</summary>
        internal const int MicBackstopMs = 600_000;

        /// <summary>Hears the audio services start again, started with the
        /// first registration. Sweep worker only, and the shutdown.</summary>
        private AudioServiceWatch _audioServices;

        /// <summary>An audio service entered the running state again: the
        /// registration may report nothing more, so it is dropped, and the
        /// next device pass registers again and walks. Called on the audio
        /// services' own thread inside its notice, which makes no service
        /// call here: the registration is let go through Core Audio
        /// (UnregisterEndpointNotificationCallback), on that thread.</summary>
        internal void OnAudioServiceRestarted()
        {
            var watch = _micWatch;
            _micWatch = null;
            System.Threading.Interlocked.Exchange(ref _micNextSweepTicks, 0);
            watch?.Dispose();
        }
        /// <summary>The gate's ask, made once, so a device pass allocates
        /// nothing for it.</summary>
        private Func<bool> _micGateAsk;

        /// <summary>Whether to walk the capture endpoints now. A watched list
        /// is walked after a report or when <paramref name="changed"/> says a
        /// device changed or the fallback time passed, an unwatched one on
        /// the interval, one walk at a time. The gate is asked last, since a
        /// yes counts as the walk.</summary>
        internal static bool MicSweepDue(bool running, bool watched, bool stale, long now, long nextAt, Func<bool> changed = null)
            => !running && now >= nextAt && (stale || !watched || (changed?.Invoke() ?? false));

        /// <summary>
        /// Every report that can change the microphone rows marks the list
        /// stale: an endpoint added, removed or changed in state, a property
        /// changed (a rename among them), a new default. Windows calls it on
        /// its own thread. The enumerator it is registered on lives as long
        /// as the watch.
        /// </summary>
        internal sealed class MicEndpointWatch : NAudio.CoreAudioApi.Interfaces.IMMNotificationClient, IDisposable
        {
            private readonly NAudio.CoreAudioApi.MMDeviceEnumerator _enumerator;
            private volatile bool _stale = true;

            internal MicEndpointWatch(NAudio.CoreAudioApi.MMDeviceEnumerator enumerator) => _enumerator = enumerator;

            internal bool Stale => _stale;

            /// <summary>Called before a walk, so a report during it marks the
            /// list stale again.</summary>
            internal void Take() => _stale = false;

            internal void Mark() => _stale = true;

            /// <summary>A watch registered with Windows, or null when it
            /// refused.</summary>
            internal static MicEndpointWatch TryRegister()
            {
                NAudio.CoreAudioApi.MMDeviceEnumerator enumerator = null;
                try
                {
                    enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                    var watch = new MicEndpointWatch(enumerator);
                    if (enumerator.RegisterEndpointNotificationCallback(watch) == 0) return watch;
                }
                catch { }
                try { enumerator?.Dispose(); } catch { }
                return null;
            }

            public void Dispose()
            {
                if (_enumerator == null) return;
                try { _enumerator.UnregisterEndpointNotificationCallback(this); } catch { }
                try { _enumerator.Dispose(); } catch { }
            }

            public void OnDeviceStateChanged(string deviceId, NAudio.CoreAudioApi.DeviceState newState) => Mark();
            public void OnDeviceAdded(string pwstrDeviceId) => Mark();
            public void OnDeviceRemoved(string deviceId) => Mark();
            public void OnDefaultDeviceChanged(NAudio.CoreAudioApi.DataFlow flow, NAudio.CoreAudioApi.Role role, string defaultDeviceId) => Mark();
            public void OnPropertyValueChanged(string pwstrDeviceId, NAudio.CoreAudioApi.PropertyKey key) => Mark();
        }

        /// <summary>
        /// Phase 1f2: every active Windows capture endpoint is an input
        /// device (issue #317). A microphone is real hardware, so it earns a
        /// device row the way MIDI ports and PC/SC readers do, and its
        /// buttons are the registered voice phrases. This includes a WIRED
        /// DualSense's endpoint: phrases live wherever the microphone
        /// surfaces, and wired, it surfaces here. The recognition service is
        /// started lazily alongside, since Bluetooth pads need it even when
        /// no endpoint rows exist.
        /// </summary>
        private bool UpdateMicrophoneDevices()
        {
            if (_micInputsSuppressed)
                return false;

            long now = Environment.TickCount64;
            // The COM endpoint enumeration is NOT allowed on this thread: it
            // costs 5-20 ms and this is the poll loop, so running it
            // inline read as periodic ~920 Hz dips (owner report,
            // 2026-08-16). A worker enumerates and publishes a snapshot. This
            // phase only consumes it, the same split the headset sweep uses
            // for its Bluetooth I/O. The walk took about 100 ms of the audio
            // service's time, so it runs after Windows reports an endpoint
            // change (MicEndpointWatch), after a device change (_micScan),
            // after an audio service restart (AudioServiceWatch), every
            // 10 minutes all the same, and every 4 s only while no report
            // could be registered.
            var micWatch = _micWatch;
            bool reported = micWatch != null && micWatch.Stale;
            if (MicSweepDue(_micSweepRunning, micWatch != null, micWatch?.Stale ?? true, now,
                    System.Threading.Interlocked.Read(ref _micNextSweepTicks), _micGateAsk ??= () => _micScan.Due(Environment.TickCount64)))
            {
                _micSweepRunning = true;
                System.Threading.Interlocked.Exchange(ref _micNextSweepTicks,
                    now + (reported ? _micSweepAfterReportMs : _micSweepIntervalMs));
                CountSweep(SweepSite.Mic);
                System.Threading.Tasks.Task.Run(() =>
                {
                    MicEndpointWatch watch = _micWatch;
                    try
                    {
                        // The recognizer service rides this cadence: absent
                        // when no speech recognizer is installed, harmless
                        // to re-call.
                        PadForge.Services.VoiceMacroService.Start();
                        // Registered before the read, so a change during it
                        // is reported. Shutdown may run meanwhile.
                        if (watch == null && !_micInputsSuppressed)
                        {
                            watch = MicEndpointWatch.TryRegister();
                            _micWatch = watch;
                            if (watch != null)
                                _audioServices ??= AudioServiceWatch.TryStart(OnAudioServiceRestarted);
                            if (_micInputsSuppressed)
                            {
                                _micWatch = null;
                                watch?.Dispose();
                                watch = null;
                                var services = _audioServices;
                                _audioServices = null;
                                services?.Dispose();
                            }
                        }
                        watch?.Take();
                        var snap = new Dictionary<string, string>(StringComparer.Ordinal);
                        using var en = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                        foreach (var dev in en.EnumerateAudioEndPoints(
                            NAudio.CoreAudioApi.DataFlow.Capture, NAudio.CoreAudioApi.DeviceState.Active))
                        {
                            try { snap[dev.ID] = dev.FriendlyName; } catch { }
                        }
                        _micEndpointSnapshot = snap;
                        System.Threading.Interlocked.Increment(ref _micSnapshotVersion);
                    }
                    catch
                    {
                        // Audio stack unavailable: a sweep retries on the
                        // interval.
                        watch?.Mark();
                        System.Threading.Interlocked.Exchange(ref _micNextSweepTicks,
                            Environment.TickCount64 + _micSweepIntervalMs);
                    }
                    finally { _micSweepRunning = false; }
                });
            }

            // Consume each snapshot once, and the last one again every 4 s.
            // The reconcile below takes the mic lock and resolves every
            // endpoint's row, which has no business running per poll on the
            // poll thread. The 4 s pass brings back a row the user removed
            // from the Devices page and retries an endpoint that would not
            // open, with no walk of the endpoints.
            int ver = System.Threading.Volatile.Read(ref _micSnapshotVersion);
            if (ver == _micConsumedVersion && now < _micReconcileAt) return false;
            _micConsumedVersion = ver;
            _micReconcileAt = now + _micSweepIntervalMs;
            // The walk that starts the recognizer service runs only after a
            // report now, so a Start that failed is tried again on this 4 s
            // pass, on a worker, while no service runs.
            if (PadForge.Services.VoiceMacroService.Active == null && !PadForge.Services.VoiceMacroService.SuppressStart && !_micSweepRunning)
            {
                CountSweep(SweepSite.VoiceStart);
                System.Threading.Tasks.Task.Run(() => PadForge.Services.VoiceMacroService.Start());
            }
            var current = _micEndpointSnapshot;
            if (current == null)
                return false; // no snapshot yet

            bool changed = false;
            lock (_micDevicesLock)
            {
                foreach (var kv in current)
                {
                    if (_openedMicDevices.TryGetValue(kv.Key, out var existing))
                    {
                        if (FindFirstDeviceByInstanceGuid(existing.InstanceGuid) != null)
                            continue;
                        // Recreate if the user removed it from the Devices page.
                        existing.Dispose();
                        _openedMicDevices.Remove(kv.Key);
                    }
                    try
                    {
                        var dev = new MicrophoneInputDevice(kv.Key, kv.Value);
                        if (!dev.Open()) { dev.Dispose(); continue; }
                        UserDevice ud = FindOrCreateUserDevice(dev.InstanceGuid, dev.ProductGuid);
                        ud.LoadFromExternalDevice(dev);
                        ud.IsOnline = true;
                        _openedMicDevices[kv.Key] = dev;
                        MarkChanged(ref changed, "mic", $"+ {kv.Value}");
                    }
                    catch (Exception ex)
                    {
                        RaiseDeviceError($"Error opening microphone '{kv.Value}'", ex);
                    }
                }

                List<string> gone = null;
                foreach (var kv in _openedMicDevices)
                    if (!current.ContainsKey(kv.Key))
                        (gone ??= new List<string>()).Add(kv.Key);
                if (gone != null)
                {
                    foreach (var id in gone)
                    {
                        var dev = _openedMicDevices[id];
                        var ud = FindFirstDeviceByInstanceGuid(dev.InstanceGuid);
                        if (ud != null)
                        {
                            ud.IsOnline = false;
                            ud.Device = null;
                            NeutralizeMappedOutputsFor(ud);
                        }
                        dev.Dispose();
                        _openedMicDevices.Remove(id);
                        MarkChanged(ref changed, "mic", $"- {id}");
                    }
                }
            }
            return changed;
        }

        /// <summary>Called on app shutdown alongside ShutdownNfcReaders.</summary>
        public void ShutdownMicrophoneDevices()
        {
            _micInputsSuppressed = true;
            var micWatch = _micWatch;
            _micWatch = null;
            micWatch?.Dispose();
            var audioServices = _audioServices;
            _audioServices = null;
            audioServices?.Dispose();
            PadForge.Services.VoiceMacroService.SuppressStart = true;
            lock (_micDevicesLock)
            {
                foreach (var kv in _openedMicDevices)
                {
                    var ud = FindFirstDeviceByInstanceGuid(kv.Value.InstanceGuid);
                    if (ud != null)
                    {
                        ud.IsOnline = false;
                        ud.Device = null;
                        NeutralizeMappedOutputsFor(ud);
                    }
                    kv.Value.Dispose();
                }
                _openedMicDevices.Clear();
            }
            try { PadForge.Services.VoiceMacroService.Shutdown(); } catch { }
        }

        /// <summary>
        /// Tears down every open NFC reader device and the shared monitor
        /// service. Called on app shutdown alongside ShutdownMidiInputs.
        /// </summary>
        public void ShutdownNfcReaders()
        {
            _nfcInputsSuppressed = true;
            lock (_nfcReadersLock)
            {
                foreach (var kvp in _openedNfcReaders)
                {
                    var ud = FindFirstDeviceByInstanceGuid(kvp.Value.InstanceGuid);
                    if (ud != null)
                    {
                        ud.IsOnline = false;
                        ud.Device = null;
                        // Same neutralize the reader-removed path performs.
                        // Step 3 keeps the last OutputState for an offline
                        // device, so a tag-presence input asserted at teardown
                        // stayed stamped on the slot's combined output.
                        NeutralizeMappedOutputsFor(ud);
                    }
                    kvp.Value.Dispose();
                }
                _openedNfcReaders.Clear();
            }
            try { PadForge.Services.NfcReaderService.Active?.Dispose(); } catch { }
        }

        /// <summary>
        /// Phase 1f: registers each visible PC/SC reader as an input device
        /// and marks vanished ones offline, mirroring UpdateMidiInputDevices.
        /// The shared monitor (NfcReaderService) is started once, lazily. When
        /// the Smart Card service is unavailable Start() fails and the monitor
        /// stays absent, but the start is retried periodically so a service or
        /// reader that appears later in the session is still picked up (the MIDI
        /// sweep self-heals the same way).
        /// </summary>
        private bool UpdateNfcReaderDevices()
        {
            // Suppressed after teardown so a late poll cannot resurrect the
            // monitor + context once ShutdownNfcReaders has disposed Active.
            if (_nfcInputsSuppressed)
                return false;

            var svc = PadForge.Services.NfcReaderService.Active;
            if (svc == null)
            {
                // Throttle start attempts (wall-clock) so a missing Smart Card
                // service does not trigger an SCardEstablishContext every sweep,
                // while still retrying every ~5 s regardless of the sweep rate.
                long now = Environment.TickCount64;
                if (now < _nfcNextStartTicks)
                    return false;
                _nfcNextStartTicks = now + _nfcStartRetryMs;
                svc = PadForge.Services.NfcReaderService.Start();
                if (svc == null) return false; // no Smart Card service yet, so retry later
            }

            var readers = svc.GetReaders();

            bool changed = false;
            var current = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            lock (_nfcReadersLock)
            {
                foreach (var reader in readers)
                {
                    current.Add(reader);

                    if (_openedNfcReaders.TryGetValue(reader, out var existing))
                    {
                        // Recreate if the user removed it from the Devices page.
                        if (FindFirstDeviceByInstanceGuid(existing.InstanceGuid) != null)
                            continue;
                        existing.Dispose();
                        _openedNfcReaders.Remove(reader);
                    }

                    try
                    {
                        var dev = new NfcReaderDevice(reader);
                        if (!dev.Open())
                        {
                            dev.Dispose();
                            continue;
                        }
                        UserDevice ud = FindOrCreateUserDevice(dev.InstanceGuid, dev.ProductGuid);
                        ud.LoadFromExternalDevice(dev);
                        ud.IsOnline = true;
                        _openedNfcReaders[reader] = dev;
                        MarkChanged(ref changed, "nfc", $"+ {reader}");
                    }
                    catch (Exception ex)
                    {
                        RaiseDeviceError($"Error opening NFC reader '{reader}'", ex);
                    }
                }

                List<string> gone = null;
                foreach (var kvp in _openedNfcReaders)
                    if (!current.Contains(kvp.Key))
                        (gone ??= new List<string>()).Add(kvp.Key);

                if (gone != null)
                {
                    foreach (var reader in gone)
                    {
                        var dev = _openedNfcReaders[reader];
                        var ud = FindFirstDeviceByInstanceGuid(dev.InstanceGuid);
                        if (ud != null)
                        {
                            ud.IsOnline = false;
                            ud.Device = null;
                            // Same neutralize MarkDeviceOffline performs. Without
                            // it a note or CC held when the endpoint vanished
                            // stayed stamped on the slot's combined output.
                            NeutralizeMappedOutputsFor(ud);
                        }
                        dev.Dispose();
                        _openedNfcReaders.Remove(reader);
                        MarkChanged(ref changed, "nfc", $"- {reader}");
                    }
                }
            }

            return changed;
        }

        /// <summary>
        /// Phase 1g: registers Sony headset head trackers (issue #188),
        /// mirroring the MIDI sweep shape. Discovery, the marker probe and
        /// the enable-sequence feature writes are Bluetooth I/O, so a
        /// worker performs the entire enumerate-and-open. This poll-thread
        /// phase only registers finished devices and retires ones whose
        /// HID node vanished or whose reader thread died.
        /// </summary>
        private bool UpdateHeadsetMotionDevices()
        {
            if (_headsetInputsSuppressed)
                return false;

            long now = Environment.TickCount64;
            var kind = HeadsetSweepKind(_headsetSweepRunning, now, _headsetNextSweepTicks, _headsetKeepSweeping || _headsetRetired,
                _headsetGateAsk ??= () => _headsetScan.Due(Environment.TickCount64),
                _headsetTimedAsk ??= () => _headsetTimed.Due(Environment.TickCount64));
            if (kind != HeadsetLook.None)
            {
                _headsetSweepRunning = true;
                _headsetNextSweepTicks = now + _headsetSweepIntervalMs;
                bool look = kind == HeadsetLook.Look;
                CountSweep(SweepSite.Headset);
                Task.Run(() =>
                {
                    bool repeat = true;
                    try
                    {
                        // Work a sweep would take on since the last one (a persisted
                        // tracker address, say) sweeps as the old timed sweep did.
                        // A look that finds work hands its tracker check to the sweep.
                        PadForge.Services.HeadsetTrackerRepair.FailedTrackers? looked = null;
                        if (look && !HeadsetSweepMustRepeat())
                        {
                            string[] paths = (HeadsetHidPathsSeam ?? PadForge.Services.HeadsetTrackerRepair.HidInterfacePaths)();
                            var found = (HeadsetFailedTrackersSeam ?? PadForge.Services.HeadsetTrackerRepair.FailedTrackerChildren)();
                            if (!HeadsetLookFindsWork(_headsetRetired, _headsetHidPaths, paths, found.Matches))
                            {
                                repeat = false;
                                return;
                            }
                            looked = found;
                        }
                        HeadsetMotionSweep(looked);
                        repeat = HeadsetSweepMustRepeat();
                    }
                    catch { }
                    finally
                    {
                        _headsetKeepSweeping = repeat;
                        _headsetSweepRunning = false;
                    }
                });
            }

            bool changed = false;
            var present = _headsetPresentPaths;
            lock (_headsetLock)
            {
                // Re-check under the lock: shutdown may have latched while
                // the worker was finishing (the MIDI suppress pattern).
                if (_headsetInputsSuppressed)
                    return false;

                // Register devices the worker finished opening.
                for (int i = 0; i < _headsetPendingRegister.Count; i++)
                {
                    var dev = _headsetPendingRegister[i];
                    try
                    {
                        UserDevice ud = FindOrCreateUserDevice(dev.InstanceGuid, dev.ProductGuid);
                        ud.LoadFromExternalDevice(dev);
                        ud.IsOnline = true;
                        _openedHeadsets[dev.DevicePath] = dev;
                        MarkChanged(ref changed, "headset", $"+ {dev.Name}");
                    }
                    catch (Exception ex)
                    {
                        dev.Dispose();
                        RaiseDeviceError($"Error registering headset tracker '{dev.Name}'", ex);
                    }
                }
                _headsetPendingRegister.Clear();

                // Retire vanished nodes, dead readers, and rows the user
                // removed from the Devices page (the MIDI recreate pattern:
                // dropping the tracking entry lets the next sweep re-open).
                List<string> gone = null;
                foreach (var kvp in _openedHeadsets)
                {
                    bool vanished = present != null && !present.Contains(kvp.Key);
                    bool dead = !kvp.Value.IsAttached;
                    bool removedByUser = FindFirstDeviceByInstanceGuid(kvp.Value.InstanceGuid) == null;
                    if (vanished || dead || removedByUser)
                        (gone ??= new List<string>()).Add(kvp.Key);
                }
                if (gone != null)
                {
                    _headsetRetired = true;
                    foreach (var path in gone)
                    {
                        var dev = _openedHeadsets[path];
                        var ud = FindFirstDeviceByInstanceGuid(dev.InstanceGuid);
                        if (ud != null)
                        {
                            ud.IsOnline = false;
                            ud.Device = null;
                            // Same neutralize the MIDI/NFC retire paths
                            // perform: a gyro deflection held at vanish time
                            // would stay stamped on the slot's output.
                            NeutralizeMappedOutputsFor(ud);
                        }
                        dev.Dispose();
                        _openedHeadsets.Remove(path);
                        MarkChanged(ref changed, "headset", $"- {path}");
                    }
                }

                // Forget open-failure cooldowns for vanished paths so a
                // re-created node starts fresh.
                if (present != null && _headsetOpenFailedAt.Count > 0)
                {
                    List<string> stale = null;
                    foreach (var key in _headsetOpenFailedAt.Keys)
                        if (!present.Contains(key)) (stale ??= new List<string>()).Add(key);
                    if (stale != null) foreach (var key in stale) _headsetOpenFailedAt.Remove(key);
                }
            }
            return changed;
        }

        /// <summary>Worker half of Phase 1g: enumerate qualified trackers,
        /// open and configure the new ones, queue them for poll-thread
        /// registration. All blocking I/O lives here.
        /// <paramref name="looked"/> is the failed tracker check of the timed
        /// look that started it, read a moment before, or null.</summary>
        private void HeadsetMotionSweep(PadForge.Services.HeadsetTrackerRepair.FailedTrackers? looked)
        {
            // What the next timed look compares with, read before the
            // enumeration, so an interface that arrives during it reads as
            // moved.
            _headsetRetired = false;
            _headsetHidPaths = (HeadsetHidPathsSeam ?? PadForge.Services.HeadsetTrackerRepair.HidInterfacePaths)();
            // Self-heal BEFORE enumerating: Windows routinely parks the
            // head-tracker child at CM_PROB_FAILED_START under its sensor
            // class driver (hardware-confirmed 2026-08-07 on a WH-1000XM5),
            // and a failed node never qualifies, so no row exists exactly
            // when the repair is needed. Detection runs every sweep, through
            // the failed tracker check, and walks every node only when that
            // check got no answer (HeadsetRepairWalkDue).
            // The rebind acts only on exactly one matching node (the
            // reference's own gate) with a per-node retry backoff.
            long repairTick = Environment.TickCount64;
            var failed = looked ?? (HeadsetFailedTrackersSeam ?? PadForge.Services.HeadsetTrackerRepair.FailedTrackerChildren)();
            try
            {
                if (HeadsetRepairWalkDue(failed.Matches))
                {
                    string walkedInstance, walkedHardwareId;
                    int walked = HeadsetWalkSeam != null
                        ? HeadsetWalkSeam(out walkedInstance, out walkedHardwareId)
                        : PadForge.Services.HeadsetTrackerRepair.FindFailedStartNode(out walkedInstance, out walkedHardwareId);
                    failed = new PadForge.Services.HeadsetTrackerRepair.FailedTrackers(walked, walkedInstance, walkedHardwareId);
                }
                int matches = failed.Matches;
                string failedInstance = failed.Instance;
                _headsetRepairMatches = matches;
                if (HeadsetRebindDue(matches, failedInstance, _headsetLastRebindInstance, repairTick, _headsetLastRebindTicks))
                {
                    _headsetLastRebindInstance = failedInstance;
                    _headsetLastRebindTicks = repairTick;
                    PadForge.Engine.SdlDiagLog.WriteLine(
                        $"Headset auto-repair: binding {failedInstance} to inbox input.inf");
                    if (PadForge.Services.HeadsetTrackerRepair.RebindNode(failed.HardwareId,
                            line => PadForge.Engine.SdlDiagLog.WriteLine("Headset auto-repair: " + line)))
                        SonyHeadsetMotionRuntime.InvalidateCache();
                }
                else if (matches > 1)
                {
                    PadForge.Engine.SdlDiagLog.WriteLine(
                        $"Headset auto-repair: {matches} failed head-tracker nodes; not rebinding");
                }
            }
            catch { }

            var candidates = (HeadsetEnumerateSeam ?? SonyHeadsetMotionRuntime.Enumerate)();
            _headsetEnumFailed = candidates == null;
            if (candidates == null)
                return; // enumeration failed, so keep the previous snapshot
            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in candidates) present.Add(c.Path);
            _headsetPresentPaths = present;

            // Known trackers (this session or persisted from earlier runs)
            // whose node is absent: re-request the HID service so the
            // stream comes back on its own. The rebind above then starts
            // the recreated node, which routinely returns at failed-start.
            long svcTick = Environment.TickCount64;

            // With no candidates and no remembered addresses (fresh
            // process after a force-kill, settings never saved), the
            // PnP tree itself still records every tracker this machine
            // has seen: the phantom node left behind by a channel drop
            // resolves to its paired address (hardware-observed
            // 2026-08-07, the exact state that stranded a connected
            // headset with no recovery path).
            if (candidates.Count == 0 && !_headsetMinedPnpTree)
            {
                bool haveAny;
                lock (_headsetLock)
                    haveAny = _headsetKnownAddresses.Count > 0
                        || SonyHeadsetMotionRuntime.GetPersistedAddresses().Length > 0;
                if (!haveAny)
                {
                    // Once per process: the scan walks every node's
                    // hardware IDs, and its only job is recovering PAST
                    // identity. A first-ever tracker arrives as a live
                    // candidate through normal enumeration instead.
                    _headsetMinedPnpTree = true;
                    try
                    {
                        foreach (ulong mined in PadForge.Services.HeadsetTrackerRepair.FindKnownTrackerAddresses())
                        {
                            PadForge.Engine.SdlDiagLog.WriteLine(
                                $"Headset: recovered tracker address {mined:X12} from a PnP node record");
                            SonyHeadsetMotionRuntime.RememberAddress(mined);
                        }
                    }
                    catch { }
                }
            }

            List<ulong> absent = null;
            lock (_headsetLock)
            {
                foreach (ulong persisted in SonyHeadsetMotionRuntime.GetPersistedAddresses())
                    _headsetKnownAddresses.Add(persisted);
                foreach (ulong address in _headsetKnownAddresses)
                {
                    bool covered = false;
                    foreach (var c in candidates)
                        if (c.BluetoothAddress == address) { covered = true; break; }
                    if (covered) continue;
                    // The per-address cooldown applies to ISSUED requests
                    // only. A disconnected headset is probed again next
                    // sweep so a reconnect is caught within ~3 s.
                    if (_headsetServiceRequestAt.TryGetValue(address, out long at)
                        && svcTick - at < _headsetServiceRequestIntervalMs)
                        continue;
                    (absent ??= new List<ulong>()).Add(address);
                }
            }
            if (absent != null)
            {
                foreach (ulong address in absent)
                {
                    try
                    {
                        var outcome = PadForge.Services.HeadsetTrackerRepair.RequestHidServiceByAddress(
                            address, line => PadForge.Engine.SdlDiagLog.WriteLine("Headset service: " + line));
                        if (outcome == PadForge.Services.HeadsetTrackerRepair.Outcome.ServiceRequested
                            || outcome == PadForge.Services.HeadsetTrackerRepair.Outcome.Failed)
                        {
                            // Both outcomes touched BluetoothSetServiceState.
                            // Pace further attempts for this address.
                            lock (_headsetLock)
                                _headsetServiceRequestAt[address] = svcTick;
                        }
                        if (outcome == PadForge.Services.HeadsetTrackerRepair.Outcome.ServiceRequested)
                            SonyHeadsetMotionRuntime.InvalidateCache();
                    }
                    catch { }
                }
            }

            long now = Environment.TickCount64;
            foreach (var candidate in candidates)
            {
                lock (_headsetLock)
                {
                    if (_headsetInputsSuppressed) return;
                    if (_openedHeadsets.ContainsKey(candidate.Path)) continue;
                    bool pending = false;
                    for (int i = 0; i < _headsetPendingRegister.Count; i++)
                        if (string.Equals(_headsetPendingRegister[i].DevicePath, candidate.Path,
                                StringComparison.OrdinalIgnoreCase)) { pending = true; break; }
                    if (pending) continue;
                    if (_headsetOpenFailedAt.TryGetValue(candidate.Path, out long failedAt)
                        && now - failedAt < _headsetOpenRetryMs)
                        continue;
                }

                var dev = new SonyHeadsetMotionDevice(candidate);
                bool ok = false;
                try { ok = dev.Open(); }
                catch { }
                PadForge.Engine.SdlDiagLog.WriteLine(ok
                    ? $"Headset: opened '{candidate.Name}' (accel={candidate.HasAccel})"
                    : $"Headset: open/enable failed for '{candidate.Name}', retry in {_headsetOpenRetryMs / 1000} s");
                lock (_headsetLock)
                {
                    if (_headsetInputsSuppressed) { dev.Dispose(); return; }
                    if (!ok)
                    {
                        dev.Dispose();
                        _headsetOpenFailedAt[candidate.Path] = now;
                        continue;
                    }
                    _headsetOpenFailedAt.Remove(candidate.Path);
                    _headsetPendingRegister.Add(dev);
                    if (candidate.BluetoothAddress != 0)
                    {
                        _headsetKnownAddresses.Add(candidate.BluetoothAddress);
                        // Persisted through AppSettings so an app restart
                        // with the node absent can still re-request the
                        // tracker's HID service.
                        SonyHeadsetMotionRuntime.RememberAddress(candidate.BluetoothAddress);
                    }
                }
            }
        }

        /// <summary>
        /// Phase 1h: the handheld hidden-buttons row and the system motion
        /// row (issue #343). Both exist only while the Settings toggle is
        /// on. The button row registers at once (no I/O in Open). The
        /// worker enumerates vendor collections and syncs the device's
        /// readers, probes the sensor stack once and opens the motion row
        /// off the poll thread, and refreshes the vendor daemon scan.
        /// </summary>
        private bool UpdateHandheldDevices()
        {
            if (_handheldInputsSuppressed)
                return false;

            bool enabled = HandheldButtonRegistry.FeatureEnabled;
            // Off with nothing to retire: five volatile reads and out. The
            // feature must cost a machine that never uses it nothing.
            if (!enabled && _handheldDevice == null && _systemMotionDevice == null && _systemMotionPending == null)
                return false;

            bool changed = false;
            bool stopChords = false;
            lock (_handheldLock)
            {
                if (_handheldInputsSuppressed)
                    return false;

                if (!enabled)
                {
                    changed |= RetireHandheldRows();
                    // Off means off (issue #353). Retiring the rows alone left
                    // the chord worker thread parked and the hook manager
                    // still holding the engine for the life of the process,
                    // so the feature kept a thread and a hook-path branch on
                    // a machine whose owner had turned it off.
                    //
                    // The stop itself happens OUTSIDE this lock, the way
                    // ShutdownHandheldInputs already does it: Stop takes the
                    // runtime's own lock, raises ButtonChanged through
                    // SetChords(null), and joins its worker. This method runs
                    // on the POLL thread, so holding _handheldLock across all
                    // of that would nest two locks and put a join on the
                    // thread that has to hold the rate.
                    stopChords = true;
                }
            }
            if (stopChords)
            {
                try { HandheldChordRuntime.Stop(); } catch { }
                return changed;
            }
            lock (_handheldLock)
            {
                if (_handheldInputsSuppressed)
                    return changed;

                // Button row: recreate if the user removed it from the
                // Devices page (the NFC recreate pattern).
                if (_handheldDevice != null && FindFirstDeviceByInstanceGuid(_handheldDevice.InstanceGuid) == null)
                {
                    _handheldDevice.Dispose();
                    _handheldDevice = null;
                }
                if (_handheldDevice == null)
                {
                    try
                    {
                        var dev = new HandheldButtonsDevice(PadForge.Engine.Common.MachineIdentity.Current);
                        if (dev.Open())
                        {
                            UserDevice ud = FindOrCreateUserDevice(dev.InstanceGuid, dev.ProductGuid);
                            ud.LoadFromExternalDevice(dev);
                            ud.IsOnline = true;
                            _handheldDevice = dev;
                            MarkChanged(ref changed, "handheld", "+ buttons");
                        }
                        else dev.Dispose();
                    }
                    catch (Exception ex)
                    {
                        RaiseDeviceError("Error opening handheld buttons device", ex);
                    }
                }

                // Motion row: register what the worker opened.
                var pending = _systemMotionPending;
                if (pending != null)
                {
                    _systemMotionPending = null;
                    try
                    {
                        UserDevice ud = FindOrCreateUserDevice(pending.InstanceGuid, pending.ProductGuid);
                        ud.LoadFromExternalDevice(pending);
                        ud.IsOnline = true;
                        _systemMotionDevice = pending;
                        MarkChanged(ref changed, "handheld", "+ system motion");
                    }
                    catch (Exception ex)
                    {
                        pending.Dispose();
                        RaiseDeviceError("Error registering system motion device", ex);
                    }
                }
                if (_systemMotionDevice != null)
                {
                    bool dead = !_systemMotionDevice.IsAttached;
                    bool removedByUser = FindFirstDeviceByInstanceGuid(_systemMotionDevice.InstanceGuid) == null;
                    if (dead || removedByUser)
                    {
                        var ud = FindFirstDeviceByInstanceGuid(_systemMotionDevice.InstanceGuid);
                        if (ud != null)
                        {
                            ud.IsOnline = false;
                            ud.Device = null;
                            NeutralizeMappedOutputsFor(ud);
                        }
                        _systemMotionDevice.Dispose();
                        _systemMotionDevice = null;
                        _systemMotionProbed = false; // re-probe, the sensor may be back
                        MarkChanged(ref changed, "handheld", dead ? "- system motion (dead)" : "- system motion (removed by user)");
                    }
                }
            }

            long now = Environment.TickCount64;
            if (!_handheldSweepRunning && now >= _handheldNextSweepTicks)
            {
                _handheldSweepRunning = true;
                _handheldNextSweepTicks = now + _handheldSweepIntervalMs;
                CountSweep(SweepSite.Handheld);
                Task.Run(() =>
                {
                    try { HandheldSweep(); }
                    catch { }
                    finally { _handheldSweepRunning = false; }
                });
            }
            return changed;
        }

        /// <summary>Worker half of Phase 1h. All blocking calls live here.</summary>
        private void HandheldSweep()
        {
            if (_handheldInputsSuppressed || !HandheldButtonRegistry.FeatureEnabled) return;

            HandheldDaemonWatch.Refresh();

            var dev = _handheldDevice;
            if (dev != null)
            {
                var present = VendorHidRuntime.Enumerate();
                if (present != null) dev.SyncReaders(present);
                dev.SyncWmi();
            }

            bool probe;
            lock (_handheldLock)
            {
                probe = !_systemMotionProbed && _systemMotionDevice == null && _systemMotionPending == null && !_systemMotionOpenFailed;
                if (probe) _systemMotionProbed = true;
            }
            if (probe)
            {
                if (SystemMotionDevice.IsAvailable())
                {
                    var motion = new SystemMotionDevice(PadForge.Engine.Common.MachineIdentity.Current);
                    if (motion.Open())
                    {
                        lock (_handheldLock)
                        {
                            if (_handheldInputsSuppressed || !HandheldButtonRegistry.FeatureEnabled)
                            {
                                // The toggle went off mid-probe. Forget the
                                // probe too, or a re-enable never retries.
                                motion.Dispose();
                                _systemMotionProbed = false;
                                return;
                            }
                            _systemMotionPending = motion;
                        }
                    }
                    else
                    {
                        motion.Dispose();
                        _systemMotionOpenFailed = true;
                    }
                }
            }
        }

        // Caller holds _handheldLock.
        private bool RetireHandheldRows()
        {
            bool changed = false;
            if (_handheldDevice != null)
            {
                var ud = FindFirstDeviceByInstanceGuid(_handheldDevice.InstanceGuid);
                if (ud != null)
                {
                    ud.IsOnline = false;
                    ud.Device = null;
                    NeutralizeMappedOutputsFor(ud);
                }
                _handheldDevice.Dispose();
                _handheldDevice = null;
                MarkChanged(ref changed, "handheld", "- buttons (feature off)");
            }
            var pending = _systemMotionPending;
            if (pending != null)
            {
                _systemMotionPending = null;
                pending.Dispose();
            }
            if (_systemMotionDevice != null)
            {
                var ud = FindFirstDeviceByInstanceGuid(_systemMotionDevice.InstanceGuid);
                if (ud != null)
                {
                    ud.IsOnline = false;
                    ud.Device = null;
                    NeutralizeMappedOutputsFor(ud);
                }
                _systemMotionDevice.Dispose();
                _systemMotionDevice = null;
                MarkChanged(ref changed, "handheld", "- system motion (feature off)");
            }
            _systemMotionProbed = false;
            _systemMotionOpenFailed = false;
            return changed;
        }

        /// <summary>Phase 1i (issue #355). One row while either input is on,
        /// recreated when the user removes it (the NFC recreate
        /// pattern) and reopened when the port or the FreeTrack toggle
        /// changes. Off with nothing to retire: five volatile reads and out.</summary>
        private bool UpdateHeadTrackerDevice()
        {
            if (_headTrackerInputsSuppressed)
                return false;

            bool enabled = HeadTrackingRuntime.AnyEnabled;
            if (!enabled && _headTrackerDevice == null)
                return false;

            bool changed = false;
            lock (_headTrackerLock)
            {
                if (_headTrackerInputsSuppressed)
                    return false;

                var dev = _headTrackerDevice;
                if (dev != null)
                {
                    // The hand rows count too. Checking only the headset row
                    // meant deleting a controller on the Devices page left it
                    // gone for the session, since the recreate is keyed on the
                    // row that was still present.
                    bool removedByUser = FindFirstDeviceByInstanceGuid(dev.InstanceGuid) == null;
                    if (!removedByUser)
                        foreach (var hand in new[] { dev.LeftHand, dev.RightHand })
                        {
                            if (hand == null) continue;
                            if (FindFirstDeviceByInstanceGuid(hand.InstanceGuid) != null) continue;
                            removedByUser = true;
                            break;
                        }
                    bool reconfigured = dev.ConfigVersion != HeadTrackingRuntime.Version;
                    if (!enabled || removedByUser || reconfigured)
                    {
                        RetireHeadTrackerRow();
                        MarkChanged(ref changed, "headtracker", !enabled ? "- (feature off)" : removedByUser ? "- (removed by user)" : "- (reconfigured)");
                    }
                }

                if (enabled && _headTrackerDevice == null)
                {
                    try
                    {
                        var created = HeadTrackerDevice.FromCurrentSettings();
                        if (created.Open())
                        {
                            UserDevice ud = FindOrCreateUserDevice(created.InstanceGuid, created.ProductGuid);
                            ud.LoadFromExternalDevice(created);
                            ud.IsOnline = true;
                            _headTrackerDevice = created;
                            MarkChanged(ref changed, "headtracker", "+ opened");
                            // The controllers ride the same OpenXR session, so
                            // they appear and retire with the headset row.
                            foreach (var hand in new[] { created.LeftHand, created.RightHand })
                            {
                                if (hand == null) continue;
                                UserDevice hud = FindOrCreateUserDevice(hand.InstanceGuid, hand.ProductGuid);
                                hud.LoadFromExternalDevice(hand);
                                hud.IsOnline = true;
                                MarkChanged(ref changed, "openxrhand", "+ " + hand.Name);
                            }
                        }
                        else created.Dispose();
                    }
                    catch (Exception ex)
                    {
                        RaiseDeviceError("Error opening head tracker device", ex);
                    }
                }
            }
            return changed;
        }

        // Caller holds _headTrackerLock.
        private void RetireHeadTrackerRow()
        {
            var dev = _headTrackerDevice;
            if (dev == null) return;
            var ud = FindFirstDeviceByInstanceGuid(dev.InstanceGuid);
            if (ud != null)
            {
                ud.IsOnline = false;
                ud.Device = null;
                NeutralizeMappedOutputsFor(ud);
            }
            foreach (var hand in new[] { dev.LeftHand, dev.RightHand })
            {
                if (hand == null) continue;
                var hud = FindFirstDeviceByInstanceGuid(hand.InstanceGuid);
                if (hud == null) continue;
                hud.IsOnline = false;
                hud.Device = null;
                NeutralizeMappedOutputsFor(hud);
            }
            dev.Dispose();
            _headTrackerDevice = null;
        }

        public void ShutdownHeadTrackerInputs()
        {
            _headTrackerInputsSuppressed = true;
            lock (_headTrackerLock)
            {
                RetireHeadTrackerRow();
            }
        }

        /// <summary>Phase 1j (issue #454). One row while the feature is on,
        /// recreated when the user removes it from the Devices page (the NFC
        /// recreate pattern). Off with nothing to retire: three volatile
        /// reads and out.
        ///
        /// <para>The row opens even when the SDK is absent, so the Devices
        /// list can carry the reason. A row that vanishes tells a user nothing
        /// about why their G-keys are quiet.</para></summary>
        private bool UpdateLogitechGKeysDevice()
        {
            if (_logitechGKeysInputsSuppressed)
                return false;

            bool enabled = LogitechGKeysRuntime.Enabled;
            if (!enabled && _logitechGKeysDevice == null)
                return false;
            long now = Environment.TickCount64;

            bool changed = false;
            lock (_logitechGKeysLock)
            {
                if (_logitechGKeysInputsSuppressed)
                    return false;

                var dev = _logitechGKeysDevice;
                if (dev != null)
                {
                    bool removedByUser = FindFirstDeviceByInstanceGuid(dev.InstanceGuid) == null;
                    bool reconfigured = _logitechGKeysVersion != LogitechGKeysRuntime.Version;
                    // The status line tells a user to start Logitech Gaming
                    // Software, so starting it has to be enough. Without this
                    // the row held its failure for the life of the session and
                    // the only way through was to toggle the setting off and
                    // on, which the message never mentions.
                    bool retry = !removedByUser && !reconfigured
                        && dev.SourceState != PadForge.Engine.Common.Logitech.LogitechGKeyState.Running
                        && now >= _logitechGKeysRetryTicks;
                    if (retry) _logitechGKeysRetryTicks = now + _logitechGKeysRetryIntervalMs;
                    if (!enabled || removedByUser || reconfigured || retry)
                    {
                        RetireLogitechGKeysRow();
                        MarkChanged(ref changed, "gkeys", !enabled ? "- (feature off)"
                            : removedByUser ? "- (removed by user)"
                            : reconfigured ? "- (reconfigured)" : "- (retrying the SDK)");
                    }
                }

                if (enabled && _logitechGKeysDevice == null)
                {
                    try
                    {
                        var created = new LogitechGKeysDevice();
                        if (created.Open())
                        {
                            UserDevice ud = FindOrCreateUserDevice(created.InstanceGuid, created.ProductGuid);
                            ud.LoadFromExternalDevice(created);
                            ud.IsOnline = true;
                            _logitechGKeysDevice = created;
                            _logitechGKeysVersion = LogitechGKeysRuntime.Version;
                            MarkChanged(ref changed, "gkeys", "+ " + created.SourceState);
                        }
                        else created.Dispose();
                    }
                    catch (Exception ex)
                    {
                        RaiseDeviceError("Error opening Logitech G-Keys device", ex);
                    }
                }
            }
            return changed;
        }

        // Caller holds _logitechGKeysLock.
        private void RetireLogitechGKeysRow()
        {
            var dev = _logitechGKeysDevice;
            if (dev == null) return;
            var ud = FindFirstDeviceByInstanceGuid(dev.InstanceGuid);
            if (ud != null)
            {
                ud.IsOnline = false;
                ud.Device = null;
                NeutralizeMappedOutputsFor(ud);
            }
            dev.Dispose();
            _logitechGKeysDevice = null;
        }

        public void ShutdownLogitechGKeysInputs()
        {
            _logitechGKeysInputsSuppressed = true;
            lock (_logitechGKeysLock)
            {
                RetireLogitechGKeysRow();
            }
        }

        /// <summary>
        /// Phase 1k (issue #468): one row per analog keyboard while the
        /// Settings switch is on. A worker enumerates and opens, and this
        /// poll-thread phase registers finished rows and retires rows whose
        /// collection vanished, whose reader stopped, or that the user removed
        /// from the Devices page (the headset sweep's legs). Switching the
        /// setting off retires every row. Off with nothing to retire: two
        /// volatile reads and out.
        /// </summary>
        private bool UpdateAnalogKeyboardDevices()
        {
            if (_analogInputsSuppressed)
                return false;

            bool enabled = AnalogKeyboardRuntime.Enabled;
            if (!enabled && !_analogAnyRows)
                return false;

            long now = Environment.TickCount64;
            if (enabled && !_analogSweepRunning)
            {
                // A full sweep every 3 s. Between sweeps, a reopen that a
                // route's timer made due runs on its own, with the candidate
                // it was found as.
                bool full = now >= _analogNextSweepTicks;
                if (full || now >= Volatile.Read(ref _analogNextReopenTicks))
                {
                    _analogSweepRunning = true;
                    if (full) _analogNextSweepTicks = now + _analogSweepIntervalMs;
                    CountSweep(SweepSite.Analog);
                    _analogWorker = Task.Run(() =>
                    {
                        try
                        {
                            if (full) AnalogKeyboardSweep();
                            else AnalogKeyboardReopenDue();
                        }
                        catch { }
                        finally { _analogSweepRunning = false; }
                    });
                }
            }

            bool changed = false;
            var present = _analogPresentPaths;
            lock (_analogLock)
            {
                if (_analogInputsSuppressed)
                    return false;

                List<AnalogKeyboardDevice> listening = null;
                for (int i = 0; i < _analogPendingRegister.Count; i++)
                {
                    var dev = _analogPendingRegister[i];
                    if (!enabled)
                    {
                        DisposeAnalogKeyboardAsync(dev);
                        continue;
                    }
                    // A route that recognizes its keyboards by their reports
                    // registers the row at the first key set. Until then the
                    // collection is only listened to, and it gives way as soon
                    // as a route of its own reads the keyboard through another
                    // collection: a listener never writes, so stopping it
                    // costs nothing.
                    if (dev.RegistersOnFirstReport && dev.ReportCount == 0)
                    {
                        bool vanished = present != null && !present.Contains(dev.HidPath);
                        bool readElsewhere = false;
                        foreach (var open in _openedAnalogKeyboards.Values)
                            if (string.Equals(open.IdentityKey, dev.IdentityKey, StringComparison.OrdinalIgnoreCase))
                            { readElsewhere = true; break; }
                        for (int j = 0; j < _analogPendingRegister.Count && !readElsewhere; j++)
                        {
                            var other = _analogPendingRegister[j];
                            if (other != dev && !(other.RegistersOnFirstReport && other.ReportCount == 0)
                                && string.Equals(other.IdentityKey, dev.IdentityKey, StringComparison.OrdinalIgnoreCase))
                                readElsewhere = true;
                        }
                        if (dev.IsAttached && !vanished && !readElsewhere)
                        {
                            (listening ??= new List<AnalogKeyboardDevice>()).Add(dev);
                        }
                        else
                        {
                            if (!vanished && !readElsewhere) _analogRetryAt[dev.HidPath] = now + _analogOpenRetryMs;
                            DisposeAnalogKeyboardAsync(dev);
                        }
                        continue;
                    }
                    // Two collections of one keyboard, or two keyboards that
                    // report one serial, would share a row. The first keeps it.
                    bool duplicate = false;
                    foreach (var open in _openedAnalogKeyboards.Values)
                        if (open.InstanceGuid == dev.InstanceGuid) { duplicate = true; break; }
                    if (duplicate)
                    {
                        // Wait out the cooldown, or the sweep reopens the
                        // collection and starts its reader every pass.
                        _analogRetryAt[dev.HidPath] = now + _analogOpenRetryMs;
                        DisposeAnalogKeyboardAsync(dev);
                        continue;
                    }
                    try
                    {
                        UserDevice ud = FindOrCreateUserDevice(dev.InstanceGuid, dev.ProductGuid);
                        ud.LoadFromExternalDevice(dev);
                        ud.IsOnline = true;
                        dev.PublishKeyOrder();
                        _openedAnalogKeyboards[dev.HidPath] = dev;
                        MarkChanged(ref changed, "analogkb", $"+ {dev.Name} ({dev.Protocol})");
                    }
                    catch (Exception ex)
                    {
                        DisposeAnalogKeyboardAsync(dev);
                        RaiseDeviceError($"Error registering analog keyboard '{dev.Name}'", ex);
                    }
                }
                _analogPendingRegister.Clear();
                if (listening != null) _analogPendingRegister.AddRange(listening);

                List<string> gone = null;
                foreach (var kvp in _openedAnalogKeyboards)
                {
                    bool vanished = present != null && !present.Contains(kvp.Key);
                    bool dead = !kvp.Value.IsAttached;
                    bool removedByUser = FindFirstDeviceByInstanceGuid(kvp.Value.InstanceGuid) == null;
                    if (!enabled || vanished || dead || removedByUser)
                        (gone ??= new List<string>()).Add(kvp.Key);
                    // A reader that stopped on a collection that is still
                    // there reopens on its route's reconnect timer, the wait
                    // its reference takes after a session. A route without
                    // one waits out the cooldown (a polled keyboard that never
                    // answers) instead of reopening every sweep.
                    if (enabled && dead && !vanished)
                    {
                        int reconnect = kvp.Value.ReconnectMs;
                        if (reconnect > 0)
                            ScheduleAnalogReopen(kvp.Value.Candidate, now + reconnect);
                        else
                            _analogRetryAt[kvp.Key] = now + _analogOpenRetryMs;
                    }
                }
                if (gone != null)
                {
                    foreach (var path in gone)
                    {
                        var dev = _openedAnalogKeyboards[path];
                        var ud = FindFirstDeviceByInstanceGuid(dev.InstanceGuid);
                        if (ud != null)
                        {
                            // The feature switched off is PadForge's own
                            // work: no connection overlay (#600 item 42).
                            if (!enabled) PadForge.Engine.OwnDrops.Row(ud.InstanceGuid);
                            ud.IsOnline = false;
                            ud.Device = null;
                            // A key held at retire time would stay stamped on
                            // the slot's output, the MIDI/NFC/headset reason.
                            NeutralizeMappedOutputsFor(ud);
                        }
                        // A stop lets the route undo its keyboard mode, which
                        // can take a pass, so it never runs on this thread.
                        DisposeAnalogKeyboardAsync(dev);
                        _openedAnalogKeyboards.Remove(path);
                        MarkChanged(ref changed, "analogkb", $"- {path}");
                    }
                }

                if (present != null && _analogRetryAt.Count > 0)
                {
                    List<string> stale = null;
                    foreach (var key in _analogRetryAt.Keys)
                        if (!present.Contains(key)) (stale ??= new List<string>()).Add(key);
                    if (stale != null)
                        foreach (var key in stale)
                        {
                            _analogRetryAt.Remove(key);
                            _analogReopen.Remove(key);
                            _analogRetryRoutes.Remove(key);
                            _analogReopenFailures.Remove(key);
                        }
                }
                if (present != null && _analogNotSupported.Count > 0)
                    _analogNotSupported.RemoveWhere(key => !present.Contains(key));
                // A claim lasts while its collection is plugged in.
                if (present != null && _analogClaims.Count > 0)
                {
                    List<string> unplugged = null;
                    foreach (var key in _analogClaims.Keys)
                        if (!present.Contains(key)) (unplugged ??= new List<string>()).Add(key);
                    if (unplugged != null)
                        foreach (var key in unplugged)
                        {
                            _analogClaims.Remove(key);
                            _analogReopenFailures.Remove(key);
                        }
                }

                _analogAnyRows = _openedAnalogKeyboards.Count > 0 || _analogPendingRegister.Count > 0;
            }
            return changed;
        }

        /// <summary>Worker half of Phase 1k: enumerate analog keyboards, open
        /// the new ones, queue them for poll-thread registration. All blocking
        /// I/O lives here.</summary>
        private void AnalogKeyboardSweep()
        {
            var candidates = AnalogKeyboardHidRuntime.Enumerate();
            if (candidates == null)
                return; // enumeration failed, so the previous snapshot stays
            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in candidates) present.Add(c.Path);
            _analogPresentPaths = present;

            try
            {
                foreach (var candidate in candidates)
                    if (!TryOpenAnalogCandidate(candidate)) return;
            }
            finally
            {
                lock (_analogLock) RecomputeAnalogNextReopen();
            }
        }

        /// <summary>Worker for the reopens a route's timer made due between
        /// sweeps: each runs with the candidate it was found as, while the
        /// last sweep still saw its collection.</summary>
        private void AnalogKeyboardReopenDue()
        {
            List<AnalogKeyboardCandidate> due = null;
            lock (_analogLock)
            {
                long now = Environment.TickCount64;
                var present = _analogPresentPaths;
                List<string> gone = null;
                foreach (var kvp in _analogReopen)
                {
                    if (present != null && !present.Contains(kvp.Key))
                    {
                        (gone ??= new List<string>()).Add(kvp.Key);
                        continue;
                    }
                    if (_analogRetryAt.TryGetValue(kvp.Key, out long at) && now < at) continue;
                    (due ??= new List<AnalogKeyboardCandidate>()).Add(kvp.Value);
                }
                if (gone != null) foreach (var key in gone) _analogReopen.Remove(key);
                RecomputeAnalogNextReopen();
            }
            if (due == null) return;
            try
            {
                foreach (var candidate in due)
                    if (!TryOpenAnalogCandidate(candidate)) return;
            }
            finally
            {
                lock (_analogLock) RecomputeAnalogNextReopen();
            }
        }

        /// <summary>Opens one collection unless a row has it, a stop is still
        /// putting its keyboard back, or its wait has not run out, and files
        /// the result. False once the feature is off or the app is closing,
        /// which ends the worker.</summary>
        private bool TryOpenAnalogCandidate(AnalogKeyboardCandidate candidate)
        {
            string claimed;
            string[] retryRoutes;
            bool retrying;
            lock (_analogLock)
            {
                if (_analogInputsSuppressed || !AnalogKeyboardRuntime.Enabled) return false;
                string path = candidate.Path;
                if (_openedAnalogKeyboards.ContainsKey(path) || _analogNotSupported.Contains(path)
                    || AnalogCandidateTaken(candidate))
                {
                    _analogReopen.Remove(path);
                    return true;
                }
                // A stop still running on this keyboard owns it until the
                // route has put the keyboard back: a new session reading the
                // keyboard's state now would record the old session's change
                // as the keyboard's own. Try again shortly.
                if (AnalogCandidateStopping(candidate))
                {
                    ScheduleAnalogReopen(candidate, Environment.TickCount64 + _analogStoppingRetryMs);
                    return true;
                }
                if (_analogRetryAt.TryGetValue(path, out long retryAt) && Environment.TickCount64 < retryAt)
                    return true;
                _analogReopen.Remove(path);
                _analogClaims.TryGetValue(path, out claimed);
                _analogRetryRoutes.TryGetValue(path, out retryRoutes);
                retrying = retryRoutes != null || _analogReopenFailures.ContainsKey(path);
            }

            var dev = new AnalogKeyboardDevice(candidate);
            var result = AnalogKeyboardOpenResult.Busy;
            try { result = dev.Open(claimed, claimed == null ? retryRoutes : null); }
            catch { }
            // The handshakes can take seconds, so the waits count from here.
            long now = Environment.TickCount64;
            // A route's timer can retry ten times a second, so a retry that
            // fails like the last one is not logged again.
            if (!(retrying && result == AnalogKeyboardOpenResult.RetryLater))
            {
                PadForge.Engine.SdlDiagLog.WriteLine(result switch
                {
                    AnalogKeyboardOpenResult.Opened =>
                        $"Analog keyboard: opened '{dev.Name}' ({dev.Protocol}, {candidate.VendorId:X4}:{candidate.ProductId:X4})",
                    AnalogKeyboardOpenResult.NotSupported =>
                        $"Analog keyboard: no route recognized '{candidate.Name}' ({candidate.VendorId:X4}:{candidate.ProductId:X4}), left alone while plugged in",
                    AnalogKeyboardOpenResult.RetryLater =>
                        $"Analog keyboard: '{candidate.Name}' did not complete a handshake, retry in {dev.RetryAfterMs} ms",
                    _ => $"Analog keyboard: open failed for '{candidate.Name}', retry in {_analogOpenRetryMs / 1000} s",
                });
            }
            lock (_analogLock)
            {
                if (_analogInputsSuppressed || !AnalogKeyboardRuntime.Enabled)
                {
                    DisposeAnalogKeyboardAsync(dev);
                    return false;
                }
                string path = candidate.Path;
                _analogRetryRoutes.Remove(path);
                if (dev.ClaimRouteId != null) _analogClaims[path] = dev.ClaimRouteId;
                if (result == AnalogKeyboardOpenResult.Opened)
                {
                    _analogRetryAt.Remove(path);
                    _analogReopenFailures.Remove(path);
                    _analogPendingRegister.Add(dev);
                    _analogAnyRows = true;
                    return true;
                }
                dev.Dispose();
                // A route whose reference gives up after a few reopens leaves
                // the keyboard alone once they are spent.
                if (claimed != null)
                {
                    _analogReopenFailures.TryGetValue(path, out int failures);
                    _analogReopenFailures[path] = ++failures;
                    int limit = PadForge.Engine.Common.AnalogKeyboard.AnalogKeyboardRoutes.Find(claimed)?.ReconnectTries ?? 0;
                    if (limit > 0 && failures >= limit) result = AnalogKeyboardOpenResult.NotSupported;
                }
                if (result == AnalogKeyboardOpenResult.NotSupported)
                {
                    _analogNotSupported.Add(path);
                }
                else if (result == AnalogKeyboardOpenResult.RetryLater)
                {
                    if (dev.ClaimRouteId == null && claimed == null && dev.RetryRouteIds != null)
                        _analogRetryRoutes[path] = dev.RetryRouteIds;
                    ScheduleAnalogReopen(candidate, now + dev.RetryAfterMs);
                }
                else
                {
                    _analogRetryAt[path] = now + _analogOpenRetryMs;
                }
            }
            return true;
        }

        /// <summary>A row open or waiting to register already reads this
        /// keyboard: the same collection, the collection a row reads as its
        /// companion, or another collection of the same keyboard. A row that
        /// only listens for its first report claims its own collection and
        /// nothing else, so a route of the keyboard's own can still open it
        /// through another collection. Caller holds <c>_analogLock</c>.</summary>
        private bool AnalogCandidateTaken(AnalogKeyboardCandidate candidate)
        {
            foreach (var open in _openedAnalogKeyboards.Values)
                if (string.Equals(open.IdentityKey, candidate.IdentityKey, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(open.CompanionPath, candidate.Path, StringComparison.OrdinalIgnoreCase))
                    return true;
            foreach (var pending in _analogPendingRegister)
            {
                if (string.Equals(pending.HidPath, candidate.Path, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(pending.CompanionPath, candidate.Path, StringComparison.OrdinalIgnoreCase))
                    return true;
                bool listening = pending.RegistersOnFirstReport && pending.ReportCount == 0;
                if (!listening && string.Equals(pending.IdentityKey, candidate.IdentityKey, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>A row of this keyboard is still stopping. Caller holds
        /// <c>_analogLock</c>.</summary>
        private bool AnalogCandidateStopping(AnalogKeyboardCandidate candidate)
        {
            foreach (var stopping in _analogDisposing.Keys)
                if (string.Equals(stopping.HidPath, candidate.Path, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(stopping.CompanionPath, candidate.Path, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(stopping.IdentityKey, candidate.IdentityKey, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        // How soon a collection whose keyboard is still stopping is tried again.
        private const int _analogStoppingRetryMs = 100;

        /// <summary>Reopens <paramref name="candidate"/> at
        /// <paramref name="at"/>, from the candidate it was found as. Caller
        /// holds <c>_analogLock</c>.</summary>
        private void ScheduleAnalogReopen(AnalogKeyboardCandidate candidate, long at)
        {
            if (candidate == null) return;
            _analogRetryAt[candidate.Path] = at;
            _analogReopen[candidate.Path] = candidate;
            if (at < Volatile.Read(ref _analogNextReopenTicks)) Volatile.Write(ref _analogNextReopenTicks, at);
        }

        /// <summary>The earliest reopen still waiting. Caller holds
        /// <c>_analogLock</c>.</summary>
        private void RecomputeAnalogNextReopen()
        {
            long next = long.MaxValue;
            foreach (var key in _analogReopen.Keys)
                if (_analogRetryAt.TryGetValue(key, out long at) && at < next) next = at;
            Volatile.Write(ref _analogNextReopenTicks, next);
        }

        /// <summary>Tears down every analog keyboard row and suppresses Phase
        /// 1k. Called on app shutdown beside the G-keys teardown. An open in
        /// flight finishes first, and every stop already running, from the
        /// switch turned off or a removed row, runs to its end: each is a
        /// route putting its keyboard back.</summary>
        public void ShutdownAnalogKeyboardInputs()
        {
            _analogInputsSuppressed = true;
            int longestStop = AnalogKeyboardDevice.LongestStopMs;
            // The worker sees the suppression when its open returns and hands
            // that device to a stop of its own.
            try { _analogWorker?.Wait(longestStop + 5000); } catch { }
            var stopping = new List<AnalogKeyboardDevice>();
            lock (_analogLock)
            {
                foreach (var kvp in _openedAnalogKeyboards)
                {
                    var ud = FindFirstDeviceByInstanceGuid(kvp.Value.InstanceGuid);
                    if (ud != null)
                    {
                        ud.IsOnline = false;
                        ud.Device = null;
                        NeutralizeMappedOutputsFor(ud);
                    }
                    stopping.Add(kvp.Value);
                }
                _openedAnalogKeyboards.Clear();
                stopping.AddRange(_analogPendingRegister);
                _analogPendingRegister.Clear();
                _analogReopen.Clear();
                Volatile.Write(ref _analogNextReopenTicks, long.MaxValue);
                _analogAnyRows = false;
            }
            // Every keyboard gets its route's teardown before the app exits,
            // all at once rather than one wait after another.
            if (stopping.Count > 0)
                System.Threading.Tasks.Parallel.ForEach(stopping, dev =>
                {
                    try { dev.Dispose(); } catch { }
                });
            Task[] retiring;
            lock (_analogLock)
            {
                retiring = new Task[_analogDisposing.Count];
                _analogDisposing.Values.CopyTo(retiring, 0);
            }
            if (retiring.Length > 0)
            {
                try { Task.WaitAll(retiring, longestStop + 1000); } catch { }
            }
        }

        /// <summary>Stops a retired analog keyboard on the thread pool: its
        /// route may need a pass to finish and a few writes to put the
        /// keyboard back, and neither belongs on the poll thread. The stop is
        /// tracked until it ends, so the sweep leaves that keyboard alone
        /// meanwhile and shutdown can wait for it.</summary>
        private void DisposeAnalogKeyboardAsync(AnalogKeyboardDevice dev)
        {
            if (dev == null) return;
            lock (_analogLock)
            {
                if (_analogDisposing.ContainsKey(dev)) return;
                var stop = new Task(() =>
                {
                    try { dev.Dispose(); } catch { }
                    lock (_analogLock) _analogDisposing.Remove(dev);
                });
                _analogDisposing[dev] = stop;
                stop.Start(TaskScheduler.Default);
            }
        }

        /// <summary>Called on app shutdown in the same window as the NFC,
        /// microphone and headset teardowns: after Stop(), before
        /// ShutdownSdl().</summary>
        public void ShutdownHandheldInputs()
        {
            _handheldInputsSuppressed = true;
            lock (_handheldLock)
            {
                RetireHandheldRows();
            }
            try { HandheldChordRuntime.Stop(); } catch { }
        }

        /// <summary>
        /// Tears down every open headset tracker and suppresses Phase 1g.
        /// Called on app shutdown alongside ShutdownNfcReaders.
        /// </summary>
        public void ShutdownHeadsetMotionInputs()
        {
            _headsetInputsSuppressed = true;
            lock (_headsetLock)
            {
                foreach (var kvp in _openedHeadsets)
                {
                    var ud = FindFirstDeviceByInstanceGuid(kvp.Value.InstanceGuid);
                    if (ud != null)
                    {
                        ud.IsOnline = false;
                        ud.Device = null;
                        NeutralizeMappedOutputsFor(ud);
                    }
                    kvp.Value.Dispose();
                }
                _openedHeadsets.Clear();
                foreach (var dev in _headsetPendingRegister)
                    dev.Dispose();
                _headsetPendingRegister.Clear();
            }
        }

        /// <summary>
        /// Detects disconnected keyboards or mice by comparing tracked handles
        /// to current Raw Input device handles. Marks disconnected devices offline
        /// and removes their tracking entries so they can be re-opened on reconnect.
        /// </summary>
        private bool DetectDisconnectedHandles(
            HashSet<IntPtr> trackedHandles, RawInputListener.DeviceInfo[] currentDevices)
        {
            if (trackedHandles.Count == 0)
                return false;

            var currentSet = new HashSet<IntPtr>();
            for (int i = 0; i < currentDevices.Length; i++)
                currentSet.Add(currentDevices[i].Handle);

            var disconnected = new List<IntPtr>();
            var redirected = new List<IntPtr>();
            bool changed = false;

            foreach (IntPtr handle in trackedHandles)
            {
                if (!currentSet.Contains(handle))
                {
                    UserDevice ud = FindOnlineDeviceByHandle(handle);
                    if (ud != null)
                    {
                        // When PTP is active, the trackpad's mouse collection
                        // disappears from GetRawInputDeviceList but synthetic
                        // mouse WM_INPUT still arrives at hDevice=0. Keep that
                        // device online and redirect its wrapper to IntPtr.Zero.
                        // Any other mouse whose handle left was unplugged.
                        // The device tree is read here on a removal alone.
                        if (ud.Device is SdlMouseWrapper mouseWrapper &&
                            StaysOnlineWhenHandleLeaves(_ptpReader != null && _ptpReader.IsAvailable, ud, PadForge.Services.InputService.IsTouchpadMouseRow))
                        {
                            mouseWrapper.UpdateHandle(IntPtr.Zero);
                            redirected.Add(handle);
                        }
                        else
                        {
                            MarkDeviceOffline(ud);
                            MarkChanged(ref changed);
                            disconnected.Add(handle);
                        }
                    }
                    else
                    {
                        disconnected.Add(handle);
                    }
                }
            }

            foreach (IntPtr handle in disconnected)
                trackedHandles.Remove(handle);

            // Redirected devices: swap old handle for IntPtr.Zero in tracking.
            foreach (IntPtr handle in redirected)
            {
                trackedHandles.Remove(handle);
                trackedHandles.Add(IntPtr.Zero);
            }

            return changed;
        }

        /// <summary>Flags a device-list change that a DEV line already
        /// named: the SDL open (DEV + above it) and every path through
        /// MarkDeviceOffline (DEV -). The overload below is for every
        /// other flip.</summary>
        private static void MarkChanged(ref bool changed) => changed = true;

        /// <summary>Flags a device-list change and names it, one line
        /// "DEVCHG {lane} {what}". Every flip of the flag raises
        /// DevicesUpdated, and that runs ApplyDeviceHiding (a CM
        /// enumeration plus driver IOCTLs) and the registry signature. On
        /// the owner's idle bench something flipped every enumeration
        /// interval and nothing said what: the flips were silent
        /// assignments, so the trace showed the consequence (215 of 305
        /// lines were HIDHIDE apply) and never the cause. Every flip now
        /// goes through here, so the next such trace names the lane and
        /// the device that flapped.</summary>
        private static void MarkChanged(ref bool changed, string lane, string what)
        {
            MarkChanged(ref changed);
            Engine.SdlDiagLog.WriteLine($"DEVCHG {lane} {what}");
        }

        /// <summary>
        /// Removes tracked handles that no longer have a corresponding UserDevice.
        /// This handles the case where the user removes a device via the UI while
        /// it's still physically connected. The tracking must be cleared so the
        /// device can be re-detected on the next enumeration cycle.
        ///
        /// <para>Each prune logs, because a pruned handle is re-opened by the
        /// caller on the same pass and that re-open is a device-list change.
        /// A record that keeps going offline between enumerations (the
        /// consumer-control lane was the suspect on the owner's idle bench)
        /// shows here as a prune and a DEVCHG open every interval, with the
        /// lane and the handle, instead of as an unexplained flap.</para>
        /// </summary>
        private void PruneOrphanedHandles(HashSet<IntPtr> trackedHandles, string lane)
        {
            if (trackedHandles.Count == 0)
                return;

            var toRemove = new List<IntPtr>();
            foreach (IntPtr handle in trackedHandles)
            {
                if (FindOnlineDeviceByHandle(handle) == null)
                    toRemove.Add(handle);
            }

            for (int i = 0; i < toRemove.Count; i++)
            {
                trackedHandles.Remove(toRemove[i]);
                Engine.SdlDiagLog.WriteLine($"DEVCHG {lane} prune handle=0x{toRemove[i].ToInt64():X} (no online record)");
            }
        }

        // ─────────────────────────────────────────────
        //  External device registration (web controllers)
        // ─────────────────────────────────────────────

        /// <summary>Test seam: runs in a registration off the poll thread
        /// between taking the device's row and loading it.</summary>
        internal static Action RegistrationFoundForTest;

        /// <summary>
        /// Registers the touchpad overlay as a virtual device in the device list.
        /// </summary>
        public void RegisterOverlayDevice(TouchpadOverlayDevice device)
        {
            if (device == null) return;

            UserDevice ud = FindOrCreateUserDevice(device.InstanceGuid, device.ProductGuid);
            ud.LoadFromOverlayDevice(device);
            ud.IsOnline = true;

            DevicesUpdated?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Registers an external (non-SDL) input device into the device list.
        /// Called by WebControllerServer when a browser client connects.
        /// Thread-safe via UserDevices.SyncRoot.
        /// </summary>
        public void RegisterExternalDevice(WebControllerDevice device)
        {
            if (device == null) return;

            // The row is taken and loaded under the list's lock, so a settings
            // reload on the window thread sees it either before the find or
            // loaded and online, and never drops it in between.
            lock (SettingsManager.UserDevices?.SyncRoot ?? new object())
            {
                UserDevice ud = FindOrCreateUserDevice(device.InstanceGuid, device.ProductGuid);
                RegistrationFoundForTest?.Invoke();
                ud.LoadFromWebDevice(device);
                ud.IsOnline = true;
            }

            // A web pad's motion caps flip on the first motion message, AFTER
            // this connect-time snapshot, so re-sync the UserDevice and refresh
            // the UI when they do. Idempotent handler, unsubscribed on
            // unregister below so a reconnect does not stack subscriptions.
            device.CapabilitiesChanged -= OnWebDeviceCapabilitiesChanged;
            device.CapabilitiesChanged += OnWebDeviceCapabilitiesChanged;

            DevicesUpdated?.Invoke(this, EventArgs.Empty);
        }

        private void OnWebDeviceCapabilitiesChanged()
        {
            // Fired on the WS receive thread. Re-load every web UserDevice's
            // caps from its live device (cheap, a handful of pads) and raise
            // DevicesUpdated. The App layer marshals the UI refresh.
            try
            {
                // Under SyncRoot: this runs on the WS receive thread while the
                // polling thread adds and removes rows, and an unsynchronized
                // walk threw into the blanket catch below, which silently
                // skipped the re-sync the caps flip exists to perform.
                lock (SettingsManager.UserDevices.SyncRoot)
                {
                    foreach (var ud in SettingsManager.UserDevices.Items)
                        if (ud?.Device is WebControllerDevice web)
                            ud.LoadFromWebDevice(web);
                }
            }
            catch { }
            DevicesUpdated?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Registers a remote peer's device (issue #138) into the device list.
        /// Called by LinkServer when a paired peer exposes a device. Same shape as
        /// RegisterExternalDevice but uses the generic LoadFromExternalDevice, since
        /// a RemotePeerDevice is just another ISdlInputDevice. Disconnect reuses
        /// UnregisterExternalDevice(Guid) below.
        /// </summary>
        public void RegisterPeerDevice(PadForge.Engine.RemoteLink.RemotePeerDevice device)
        {
            if (device == null) return;

            // Taken and loaded under the list's lock, as RegisterExternalDevice
            // does.
            lock (SettingsManager.UserDevices?.SyncRoot ?? new object())
            {
                UserDevice ud = FindOrCreateUserDevice(device.InstanceGuid, device.ProductGuid);
                RegistrationFoundForTest?.Invoke();
                ud.LoadFromExternalDevice(device);
                ud.IsOnline = true;
            }

            DevicesUpdated?.Invoke(this, EventArgs.Empty);
        }

        // ── Gamepad-only restriction (issue #138) ───────────────────────────
        // A peer paired with the "gamepad only" option may drive gamepad output
        // but never keyboard/mouse/scroll: neither via a KBM virtual controller
        // nor via a macro. The set holds the InstanceGuids of restricted peer
        // devices. The SendInput chokepoints consult IsSlotRestricted.
        private readonly HashSet<Guid> _restrictedDevices = new();
        private readonly object _restrictedLock = new();

        /// <summary>Mark (or clear) a device as gamepad-only restricted.</summary>
        public void SetDeviceRestricted(Guid instanceGuid, bool restricted)
        {
            lock (_restrictedLock)
            {
                bool changed = restricted
                    ? _restrictedDevices.Add(instanceGuid)
                    : _restrictedDevices.Remove(instanceGuid);
                if (changed) _restrictedSnapshotCache = null;
            }
        }

        // Rebuilt only when the set changes: while a Remote Link
        // gamepad-only restriction was active, the old shape allocated a
        // Guid[] per poll tick (menu walk + per-macro-slot checks).
        private Guid[] _restrictedSnapshotCache;

        /// <summary>Snapshot of restricted device GUIDs, or null when none (early-out).</summary>
        private Guid[] RestrictedSnapshot()
        {
            lock (_restrictedLock)
            {
                if (_restrictedDevices.Count == 0) return null;
                var cached = _restrictedSnapshotCache;
                if (cached != null) return cached;
                var a = new Guid[_restrictedDevices.Count];
                _restrictedDevices.CopyTo(a);
                _restrictedSnapshotCache = a;
                return a;
            }
        }

        /// <summary>True if any of these macros is triggered by a restricted device,
        /// even when it lives on a slot the restricted device isn't mapped to.</summary>
        internal bool AnyMacroTriggerRestricted(PadForge.ViewModels.MacroItem[] macros)
        {
            if (macros == null) return false;
            var restricted = RestrictedSnapshot();
            if (restricted == null) return false;
            foreach (var m in macros)
            {
                if (m == null) continue;
                if (Array.IndexOf(restricted, m.TriggerDeviceGuid) >= 0) return true;
                var entries = m.GetTriggerInputEntries();
                if (entries != null)
                    foreach (var e in entries)
                        if (Array.IndexOf(restricted, e.DeviceGuid) >= 0) return true;
            }
            return false;
        }

        /// <summary>True if any online restricted device is a source for this slot.
        /// Free when no peer is restricted (the common case early-outs).</summary>
        internal bool IsSlotRestricted(int slot)
        {
            Guid[] restricted = RestrictedSnapshot();
            if (restricted == null) return false;
            var settings = SettingsManager.UserSettings;
            if (settings == null) return false;
            lock (settings.SyncRoot)
            {
                foreach (var us in settings.Items)
                    if (us.MapTo == slot && Array.IndexOf(restricted, us.InstanceGuid) >= 0)
                        return true;
            }
            return false;
        }

        /// <summary>
        /// Marks an external device as offline when its connection is lost.
        /// Called by WebControllerServer when a browser client disconnects.
        /// </summary>
        public void UnregisterExternalDevice(Guid instanceGuid)
        {
            // Drop the motion-cap subscription if this was a web pad.
            try
            {
                var udev = SettingsManager.UserDevices.Items.FirstOrDefault(u => u.InstanceGuid == instanceGuid);
                if (udev?.Device is WebControllerDevice web)
                    web.CapabilitiesChanged -= OnWebDeviceCapabilitiesChanged;
            }
            catch { }
            var devices = SettingsManager.UserDevices;
            if (devices == null) return;

            // Resolve under the devices lock, but mark offline OUTSIDE it.
            // MarkDeviceOffline takes the UserSettings lock to neutralize
            // the device's per-slot outputs. Nesting devices->settings here
            // would be legal under the lock canon (devices before settings,
            // never the reverse; no Settings-first nesting site exists in
            // the repo as of the 2026-07-20 audit sweep), but the marking
            // needs no collection lock, so keep it outside on principle.
            UserDevice target = null;
            lock (devices.SyncRoot)
            {
                for (int i = 0; i < devices.Items.Count; i++)
                {
                    var d = devices.Items[i];
                    if (d.IsOnline && d.InstanceGuid == instanceGuid)
                    {
                        target = d;
                        break;
                    }
                }
            }

            if (target != null)
                MarkDeviceOffline(target);

            // Drop the device's menu runtime contexts NOW: a fired context
            // stays credible for the staleness window, and a restricted
            // peer's restriction is cleared at disconnect, so leaving the
            // context alive allowed one last key injection after the gate
            // was gone.
            PurgeMenuContextsForDevice(instanceGuid);

            DevicesUpdated?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Finds an online device that was opened from the given Raw Input handle.
        /// Checks the RawInputHandle property on keyboard/mouse wrappers.
        /// </summary>
        private UserDevice FindOnlineDeviceByHandle(IntPtr handle)
        {
            var devices = SettingsManager.UserDevices?.Items;
            if (devices == null) return null;

            // The raw-input wrappers store _sdlId = (uint)devicePath.GetHashCode().
            // We need to match on the device reference since we can't recover the path
            // from just the handle. Check Device.RawInputHandle on every raw-input
            // wrapper kind. The consumer-control wrapper was missing from this list,
            // so PruneOrphanedHandles found no online record for any consumer handle,
            // dropped all of them, and the lane re-opened them on the same pass every
            // enumeration: three device flips every five seconds on an idle bench,
            // each one raising DevicesUpdated and a full hiding apply. The DEVCHG
            // trace named it.
            lock (SettingsManager.UserDevices.SyncRoot)
            {
                for (int i = 0; i < devices.Count; i++)
                {
                    var d = devices[i];
                    if (!d.IsOnline || d.Device == null)
                        continue;

                    if (d.Device is SdlKeyboardWrapper kb && kb.RawInputHandle == handle)
                        return d;
                    if (d.Device is SdlMouseWrapper mouse && mouse.RawInputHandle == handle)
                        return d;
                    if (d.Device is ConsumerControlWrapper cc && cc.RawInputHandle == handle)
                        return d;
                }
                return null;
            }
        }

        private UserDevice FindOnlineDeviceByDevicePath(string path)
        {
            var devices = SettingsManager.UserDevices?.Items;
            if (devices == null || string.IsNullOrEmpty(path)) return null;

            lock (SettingsManager.UserDevices.SyncRoot)
            {
                for (int i = 0; i < devices.Count; i++)
                {
                    var d = devices[i];
                    if (d.IsOnline && d.DevicePath == path)
                        return d;
                }
                return null;
            }
        }
    }

    /// <summary>
    /// Placeholder for the SettingsManager's UserDevices collection.
    /// </summary>
    public static partial class SettingsManager
    {
        public static DeviceCollection UserDevices { get; set; }
        /// <summary>The setting records. A new collection is a new set of
        /// assignments (<see cref="UserSetting.AssignmentNotice"/>).</summary>
        public static SettingsCollection UserSettings
        {
            get => s_userSettings;
            set
            {
                s_userSettings = value;
                UserSetting.RaiseAssignmentNotice();
            }
        }
        private static SettingsCollection s_userSettings;
    }

    /// <summary>
    /// Thread-safe collection of UserDevice records with a sync root for locking.
    /// </summary>
    public class DeviceCollection
    {
        public DeviceList Items { get; } = new DeviceList();
        public object SyncRoot { get; } = new object();
    }

    /// <summary>The device records, counting each change to which records
    /// it holds (<see cref="Version"/>). A reader that keeps a record it
    /// found asks the list again only once the count moved, with no lock
    /// taken to learn that. The count moves as a change starts and again
    /// when it ends, so it is odd while a change is under way, and a count
    /// read equal to an even one a reader kept means no change started
    /// since. The changes are made through this type, so each one counts:
    /// a change made through a List or IList reference to it is not
    /// counted.</summary>
    public sealed class DeviceList : List<UserDevice>
    {
        private int _version;

        /// <summary>How many changes to the records the list has had.</summary>
        public int Version => System.Threading.Volatile.Read(ref _version);

        private void Changed() => System.Threading.Interlocked.Increment(ref _version);

        public new UserDevice this[int index]
        {
            get => base[index];
            set { Changed(); try { base[index] = value; } finally { Changed(); } }
        }

        public new void Add(UserDevice item) { Changed(); try { base.Add(item); } finally { Changed(); } }
        public new void AddRange(IEnumerable<UserDevice> items) { Changed(); try { base.AddRange(items); } finally { Changed(); } }
        public new void Insert(int index, UserDevice item) { Changed(); try { base.Insert(index, item); } finally { Changed(); } }
        public new void InsertRange(int index, IEnumerable<UserDevice> items) { Changed(); try { base.InsertRange(index, items); } finally { Changed(); } }

        public new bool Remove(UserDevice item)
        {
            int at = IndexOf(item);
            if (at < 0) return false;
            RemoveAt(at);
            return true;
        }

        public new void RemoveAt(int index) { Changed(); try { base.RemoveAt(index); } finally { Changed(); } }
        public new void RemoveRange(int index, int count) { Changed(); try { base.RemoveRange(index, count); } finally { Changed(); } }

        public new int RemoveAll(Predicate<UserDevice> match)
        {
            if (FindIndex(match) < 0) return 0;
            Changed();
            try { return base.RemoveAll(match); }
            finally { Changed(); }
        }

        public new void Clear() { Changed(); try { base.Clear(); } finally { Changed(); } }
    }

    /// <summary>The setting records, raising
    /// <see cref="UserSetting.AssignmentNotice"/> on each change to which
    /// records it holds, as <see cref="DeviceList"/> counts its own. The
    /// changes are made through this type, so each one is heard: a change
    /// made through a List or IList reference to it is not.</summary>
    public sealed class SettingList : List<UserSetting>
    {
        private static void Changed() => UserSetting.RaiseAssignmentNotice();

        public new UserSetting this[int index]
        {
            get => base[index];
            set { base[index] = value; Changed(); }
        }

        public new void Add(UserSetting item) { base.Add(item); Changed(); }
        public new void AddRange(IEnumerable<UserSetting> items) { base.AddRange(items); Changed(); }
        public new void Insert(int index, UserSetting item) { base.Insert(index, item); Changed(); }
        public new void InsertRange(int index, IEnumerable<UserSetting> items) { base.InsertRange(index, items); Changed(); }

        public new bool Remove(UserSetting item)
        {
            bool removed = base.Remove(item);
            if (removed) Changed();
            return removed;
        }

        public new void RemoveAt(int index) { base.RemoveAt(index); Changed(); }
        public new void RemoveRange(int index, int count) { base.RemoveRange(index, count); Changed(); }

        public new int RemoveAll(Predicate<UserSetting> match)
        {
            int removed = base.RemoveAll(match);
            if (removed > 0) Changed();
            return removed;
        }

        public new void Clear() { base.Clear(); Changed(); }
    }

    /// <summary>
    /// Thread-safe collection of UserSetting records.
    /// </summary>
    public class SettingsCollection
    {
        public SettingList Items { get; } = new SettingList();
        public object SyncRoot { get; } = new object();

        /// <summary>Live record count under the lock. Used by hot-path callers
        /// to size a reusable buffer for the non-allocating FindByPadIndex
        /// overload: any single slot's settings are a subset of all records,
        /// so a buffer this size can never truncate a per-slot query.</summary>
        public int Count { get { lock (SyncRoot) return Items.Count; } }

        /// <summary>
        /// Returns all UserSettings assigned to a specific pad slot (0–15).
        /// Allocates a new List. Use <see cref="FindByPadIndex(int, UserSetting[], out int)"/>
        /// in the hot path to avoid allocations.
        /// </summary>
        public List<UserSetting> FindByPadIndex(int padIndex)
        {
            var results = new List<UserSetting>();
            lock (SyncRoot)
            {
                for (int i = 0; i < Items.Count; i++)
                {
                    if (Items[i].MapTo == padIndex)
                        results.Add(Items[i]);
                }
            }
            return results;
        }

        /// <summary>
        /// Fills a pre-allocated buffer with all UserSettings
        /// for a given device (by InstanceGuid) that have a valid MapTo (>= 0).
        /// Returns the count of matches. Skips orphaned entries (MapTo == -1).
        /// </summary>
        public int FindByInstanceGuid(Guid instanceGuid, UserSetting[] buffer)
        {
            int count = 0;
            lock (SyncRoot)
            {
                for (int i = 0; i < Items.Count && count < buffer.Length; i++)
                {
                    if (Items[i].InstanceGuid == instanceGuid && Items[i].MapTo >= 0)
                        buffer[count++] = Items[i];
                }
            }
            return count;
        }

        /// <summary>
        /// Non-allocating overload: fills a pre-allocated buffer with UserSettings
        /// assigned to the specified pad slot. Returns the count of matches.
        /// </summary>
        public int FindByPadIndex(int padIndex, UserSetting[] buffer)
        {
            int count = 0;
            lock (SyncRoot)
            {
                for (int i = 0; i < Items.Count && count < buffer.Length; i++)
                {
                    if (Items[i].MapTo == padIndex)
                        buffer[count++] = Items[i];
                }
            }
            return count;
        }
    }
}
