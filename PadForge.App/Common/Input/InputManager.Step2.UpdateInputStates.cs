using System;
using PadForge.Common.Telemetry;
using PadForge.Engine;
using PadForge.Engine.Common;
using PadForge.Engine.Data;

namespace PadForge.Common.Input
{
    public partial class InputManager
    {
        // ─────────────────────────────────────────────
        //  Step 2: UpdateInputStates
        //  Reads the current input state from each online device via SDL.
        //  Also applies force feedback (rumble) to devices that support it.
        // ─────────────────────────────────────────────

        /// <summary>Whether the device reads nothing once its reports stopped
        /// for seconds, though it is still connected: a linked PC's device and
        /// a Sony headset. Its row goes offline then, lets go of what it held
        /// in its controllers, and is back with its next report.</summary>
        private static bool AnswersAfterSilence(ISdlInputDevice device)
            => device is PadForge.Engine.RemoteLink.RemotePeerDevice { IsAttached: true }
                or SonyHeadsetMotionDevice { IsAttached: true };

        /// <summary>
        /// Step 2: Read current input states from all online devices and apply force feedback.
        ///
        /// For each online device:
        ///   1. Save the current state as OldInputState (preserved for any consumer
        ///      that needs change detection on the next cycle).
        ///   2. Read a new state snapshot from SDL.
        ///   3. Apply supported force feedback from HIDMaestro output and
        ///      configured effects.
        /// </summary>
        private void UpdateInputStates()
        {
            // One frame for the travel inputs every reader without a wheel
            // of its own reads in this pass (TravelPosition). One clock
            // reading serves it, the programs' holds and the gyro tilt.
            long passNow = System.Diagnostics.Stopwatch.GetTimestamp();
            // The bench meter's parts (PADFORGE_DIAG). Without it the
            // optimized code compiles them out, as the read timing below.
            if (QuietPassCount.Armed) { _quietCount?.From(); _quietCount?.SubFrom(); }
            BeginTravelReadPass(passNow);
            if (QuietPassCount.Armed) _quietCount?.SubMark(QuietPassCount.Sub.Travel);
            var devices = SettingsManager.UserDevices?.Items;
            if (devices == null) return;

            // Decay the audio bass detector exactly ONCE per polling tick.
            // ScaleRumbleForDevice is called many times per tick (slot
            // pass + per-device pass + per-device dispatcher pass), and
            // each DecayIfSilent invocation multiplies the decay rate
            // when audio is silent — collapsing bass energy between hits
            // and weakening audio rumble. The detector docstring spells
            // out "once per frame"; this is that one frame call.
            //
            // Same reasoning for Sensitivity / CutoffHz: the detector
            // applies these IN the WASAPI callback (rms × _sensitivity).
            // Setting them many times per polling tick from per-device
            // PadSettings creates a race with the audio thread and
            // (when devices have different sensitivities) lets the
            // last-call-wins value bleed into the next callback. Set
            // them once per tick from the slot's primary audio-enabled
            // device — matches the 3.1.0 path exactly.
            var det = AudioBassDetector;
            if (det != null)
            {
                det.DecayIfSilent();
                ApplyDetectorSettingsForTick(det);
            }
            if (QuietPassCount.Armed) _quietCount?.SubMark(QuietPassCount.Sub.Bass);

            // Fill FinalVibrationStates (the slot-wide rumble the Joy-Con
            // pair's tone sink reads) and SelectedDeviceVibrationStates (the
            // Motor Activity bars) once a pass. The device writes scale each
            // device's rumble themselves (ApplyForceFeedback) and read
            // neither.
            ComputeFinalVibrationStates();
            if (QuietPassCount.Armed) { _quietCount?.SubMark(QuietPassCount.Sub.Vibration); _quietCount?.Mark(QuietPassCount.Part.Pre); }

            // Whose reads pause while nothing reads the device
            // (InputManager.ReadGate.cs).
            UpdateReadGate(devices);
            if (QuietPassCount.Armed) _quietCount?.SubMark(QuietPassCount.Sub.GateKey);

            // Snapshot online devices into pre-allocated buffer (no LINQ allocation).
            int snapshotCount;
            lock (SettingsManager.UserDevices.SyncRoot)
            {
                PruneGyroTiltGravity(devices);
                PruneGyroSimulation(devices);
                if (_deviceSnapshotBuffer.Length < devices.Count)
                    _deviceSnapshotBuffer = new UserDevice[devices.Count];

                snapshotCount = 0;
                int online = 0;
                _pausedMice.Clear();
                for (int i = 0; i < devices.Count; i++)
                {
                    if (devices[i].IsOnline || AnswersAfterSilence(devices[i].Device))
                    {
                        online++;
                        // A device nothing reads is not read, and none of
                        // its Step 2 work runs. A paused mouse is drained
                        // below instead.
                        if (!ReadPaused(devices[i]))
                            _deviceSnapshotBuffer[snapshotCount++] = devices[i];
                        else if (devices[i].Device is SdlMouseWrapper or PadForge.Common.Input.Touchpads.TouchpadMouseDevice)
                            _pausedMice.Add(devices[i]);
                    }
                }
                _readGateOnline = online;
            }
            if (QuietPassCount.Armed) _quietCount?.SubMark(QuietPassCount.Sub.DeviceList);
            // A paused mouse's counts are dropped on each pass, outside the
            // device list's lock, so its first read when it resumes hands out
            // the counts of that pass and none from before. A touchpad mouse
            // whose capture stopped is read, which takes it offline as before.
            for (int i = 0; i < _pausedMice.Count; i++)
                if (!DrainPausedMouse(_pausedMice[i]))
                    _deviceSnapshotBuffer[snapshotCount++] = _pausedMice[i];
            if (QuietPassCount.Armed) { _quietCount?.SubMark(QuietPassCount.Sub.Drain); _quietCount?.Mark(QuietPassCount.Part.Gather); }

            // Programs' holds and claims (#600 item 22): the steps due land
            // before any device is read, one change per control per pass.
            ControlHolds.BeginPass(passNow);
            BeginProgramMarks();
            if (QuietPassCount.Armed) _quietCount?.Mark(QuietPassCount.Part.Holds);

            long gyroTiltTimestamp = passNow;
            for (int si = 0; si < snapshotCount; si++)
            {
                var ud = _deviceSnapshotBuffer[si];
                try
                {
                    var inputDevice = ud.Device;
                    // Save previous state for change detection.
                    ud.OldInputState = ud.InputState;

                    CustomInputState newState;

                    // The bench count times the raw reads (PADFORGE_DIAG). The
                    // switch is a read-only static set at start, which the
                    // optimized loop is compiled with as a constant, so
                    // without it the timing costs nothing.
                    long readStart = QuietPassCount.Armed ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                    if (ud.IsTouchpad && ud.Device == null && _ptpReader != null && _ptpReader.IsAvailable)
                    {
                        // Precision Touchpad (no SDL wrapper).
                        // Pooled per-device pair (the last per-tick
                        // constructor the allocation trace showed after the
                        // wrapper pooling landed).
                        newState = ud.PtpStatePool.Next();
                        if (ud.InstanceGuid == PtpMergedGuid)
                            _ptpReader.ReadInto(newState); // merged: first device
                        else
                        {
                            IntPtr ptpHandle = FindPtpHandle(ud.InstanceGuid);
                            if (ptpHandle != IntPtr.Zero)
                                _ptpReader.ReadInto(ptpHandle, newState);
                        }
                    }
                    else if (inputDevice != null)
                    {
                        // An SDL device, read through its wrapper. A problem recording
                        // names a read that takes long, and one that does not
                        // return while it hangs (#600).
                        var callWatch = Recording.RecordingCapture.Active;
                        if (callWatch != null) BeginRecordedRead(callWatch, ud, inputDevice);
                        try { newState = inputDevice.GetCurrentState(ud.ForceRawJoystickMode); }
                        // A read that throws is a failed read in the
                        // recording too. The filter answers false, so the
                        // pass's own handler below takes the exception.
                        catch (Exception ex) when (RecordReadThrew(callWatch, ud, ex)) { throw; }
                        finally { callWatch?.EndCall(); }
                        // A Bliss-Box port's pressure and native arrows ride
                        // its own state, ahead of the idle detector and every
                        // consumer after it (#469). The merge follows the
                        // row's shape rather than the switch, which changes
                        // the shape a cycle later.
                        if (newState != null && PadForge.Engine.Common.BlissBox.BlissBoxProtocol.IsPort(ud.VendorId, ud.ProdId))
                            BlissBoxRuntime.Merge(ud, newState);
                    }
                    else
                    {
                        // Device handle lost — mark offline. Its click and
                        // swipe haptics seed again on its return, dropped on
                        // the online-to-offline edge only, so a live remote
                        // link read while offline costs nothing per pass.
                        if (ud.IsOnline) ForgetTouchpadHaptics(ud.InstanceGuid);
                        ud.IsOnline = false;
                        Recording.RecordingCapture.Active?.InputLost(ud, PadForge.Engine.Recording.RecordingCodec.OfflineReason.HandleLost);
                        InvalidateGyroTiltGravity(ud.InstanceGuid);
                        InvalidateGyroSimulation(ud.InstanceGuid);
                        continue;
                    }

                    if (QuietPassCount.Armed)
                    {
                        _quietCount?.AddRead(System.Diagnostics.Stopwatch.GetTimestamp() - readStart);
                        _quietCount?.From();
                        _quietCount?.SubFrom();
                    }

                    if (newState == null)
                    {
                        // Read failed — device may have been disconnected.
                        // Its click and swipe haptics seed again on its
                        // return, as above. One silent for seconds lets go of
                        // what it held in its controllers, which Step 4 keeps
                        // while another device has them in use. A read that
                        // fails for a moment keeps it (Step 3).
                        if (ud.IsOnline)
                        {
                            ForgetTouchpadHaptics(ud.InstanceGuid);
                            if (AnswersAfterSilence(inputDevice)) NeutralizeOutputStates(ud);
                        }
                        ud.IsOnline = false;
                        RecordReadFailed(ud, inputDevice);
                        InvalidateGyroTiltGravity(ud.InstanceGuid);
                        InvalidateGyroSimulation(ud.InstanceGuid);
                        continue;
                    }

                    if (!ud.IsOnline && AnswersAfterSilence(ud.Device))
                    {
                        ud.IsOnline = true;
                        DevicesUpdated?.Invoke(this, EventArgs.Empty);
                    }

                    // On-Screen Keyboard (#566): a controller it drives reads
                    // at rest for everything else, and one let go at the
                    // close keeps what it held silent until released.
                    // Keyboard menus and the idle timer keep the real state.
                    var rawState = newState;
                    if (_oskMasks.Count > 0)
                        newState = OnScreenKeyboardFilter(ud, newState);

                    // A program's holds (#600) go over what mappings read, at
                    // the same point, and the device's own state stays for
                    // whoever follows it.
                    newState = ControlHolds.Apply(ud.InstanceGuid, newState);
                    // What of it a program fed (#600), which its key and
                    // mouse output carries to ProgramInputGate.
                    NoteProgramMarks(ud, rawState);

                    // Atomic reference swap, safe for cross-thread reading.
                    ud.ReadInputState = rawState;
                    ud.InputState = newState;
                    ud.InputStateSeq++;
                    // A problem recording takes the state as the device
                    // reported it (#600), before the On-Screen Keyboard
                    // rests what it drives.
                    RecordInput(ud, rawState);
                    // A Flydigi Apex pad (#586): its session is kept here, and
                    // takes the triggers' real positions, which a bow, a zone
                    // curve and the Apex 6 Pro's renderer follow.
                    PadForge.Common.Input.Flydigi.FlydigiApexService.OnPolled(ud, rawState);
                    // A 2026 Steam Controller's grips play trigger effects,
                    // which follow its triggers too.
                    HapticToneService.OnPolled(ud, rawState);
                    if (Ds5WriteTrace.Enabled && ud.VendorId == 0x054C && newState.Accel != null)
                        Ds5WriteTrace.Sample(ud.InstanceGuid, ud.InstanceName, newState.Accel);
                    if (QuietPassCount.Armed) _quietCount?.SubMark(QuietPassCount.Sub.Publish);
                    UpdateGyroTiltGravity(ud, inputDevice, newState, gyroTiltTimestamp);
                    UpdateGyroSimulation(ud, inputDevice, newState, gyroTiltTimestamp);
                    if (QuietPassCount.Armed) _quietCount?.SubMark(QuietPassCount.Sub.Tilt);

                    // Idle disconnect countdown (#162). Tracks last activity at
                    // poll rate, checks the countdown ~1 Hz, and hands the
                    // radio I/O to the thread pool. Charging does not block
                    // the idle timeout.
                    UpdateIdleDisconnect(ud, rawState);
                    if (QuietPassCount.Armed) _quietCount?.SubMark(QuietPassCount.Sub.Idle);

                    // Touchpad gesture engine — runs once per device per
                    // tick, across every touchpad surface this device
                    // exposes. Settings come from the per-(device, pad)
                    // provider wired by the App layer against the active
                    // profile's PadSetting; defaults apply when unwired.
                    UpdateGestureContexts(ud, newState);

                    // Mouse-gesture recognizer (issue #200), the sibling
                    // lane for mouse-class devices, which the touchpad walk
                    // above never enters.
                    UpdateMouseGestureContexts(ud, newState);
                    if (QuietPassCount.Armed) _quietCount?.SubMark(QuietPassCount.Sub.Gestures);

                    // Radial / touch menu hover-commit state (#9 B-17).
                    // Not gated on touchpads: sticks host menus too. Keyboard
                    // menus (#566) read the real state.
                    UpdateMenuContexts(ud, newState, rawState);
                    if (QuietPassCount.Armed) _quietCount?.SubMark(QuietPassCount.Sub.Menus);

                    // Two-stage trigger pulls (#561): the hip fire and hair
                    // trigger state DS4Windows keeps per trigger, stepped here
                    // so a pull sees every release whether or not a row or a
                    // macro reads it this tick.
                    PadForge.Engine.Common.Mapping.BoundedReads.StepPulls(
                        ud.InstanceGuid, ud.InstanceGuidString, newState, Environment.TickCount64);

                    // Web Menus (#471): a phone's held tiles fire their cells.
                    if (ud.Device is WebControllerDevice webMenus && webMenus.IsMenuSurface)
                        UpdateMenuDirectPresses(ud, webMenus);
                    if (QuietPassCount.Armed) _quietCount?.SubMark(QuietPassCount.Sub.Pulls);

                    // Apply force feedback (rumble) if applicable.
                    WriteFeedback(ud);
                    if (QuietPassCount.Armed) { _quietCount?.SubMark(QuietPassCount.Sub.Feedback); _quietCount?.Mark(QuietPassCount.Part.Derived); }
                }
                catch (Exception ex)
                {
                    InvalidateGyroTiltGravity(ud.InstanceGuid);
                    InvalidateGyroSimulation(ud.InstanceGuid);
                    RaiseDeviceError($"Error reading state for device {ud.ResolvedName}", ex);
                }
            }

            // A reader off the poll thread that waits for a device this pass
            // resumed copies its state now (InputManager.ReadGate.cs), and so
            // does one that asked the focus suspension for a read it ended
            // before.
            if (_pausedReadsOwed && !_readGateOn) ReleasePausedReads();
            ReleaseSuspendedRead();

            // The bench count of quiet passes (PADFORGE_DIAG): a null check
            // while it is unarmed.
            _quietCount?.Pass(_deviceSnapshotBuffer, snapshotCount);
            if (QuietPassCount.Armed) _quietCount?.From();

            // The programs that follow devices (#600) hear what changed on
            // this pass. The watcher only queues: it never waits on a
            // program, and it is null while no program follows anything.
            var watcher = AutomationPass;
            if (watcher != null)
            {
                try { watcher(_deviceSnapshotBuffer, snapshotCount, new AutomationPassRun(_automationRunToken, t_runStamp)); }
                catch (Exception ex) { RaiseEngineError("Automation events", ex); }
            }

            // ══════════════════════════════════════════════════════════════
            // Per-slot Sony-rumble poke for UserEffectsDispatcher.
            // ══════════════════════════════════════════════════════════════
            // DO NOT REMOVE THIS LOOP without also reverting the Sony
            // VID/PID skip below + the synthesizers' unconditional rumble
            // writes. The three pieces form the sole-writer rumble
            // architecture for DS5/DS4:
            //
            //   1. ApplyForceFeedback skips Sony pads (below) → SDL
            //      never writes rumble for them.
            //   2. UserEffectsDispatcher writes the entire effect packet
            //      every tick (rumble + lightbar + AT + mic LED).
            //   3. THIS poke keeps the dispatcher's 33 ms timer alive
            //      during audio-rumble or game-rumble periods even
            //      when the lightbar mode is static / off — because
            //      the timer was originally gated only on lightbar
            //      animation, and an idle-lightbar slot would otherwise
            //      have NO writer at all.
            //
            // The architecture exists because two writers (PadForge
            // dispatcher + SDL3 PS5/PS4 driver) racing on an
            // asynchronously-sampled audio peak produced the v3.1.x
            // audio-rumble + animated-lightbar
            // regression.
            //
            // Inputs:
            //   - hasGameRumble: raw VibrationStates non-zero (game or
            //     test rumble in flight)
            //   - hasAudioRumbleEnabled: any per-device PadSetting on
            //     the slot has AudioRumbleEnabled=="1" (audio peaks
            //     should be flowing into rumble bytes)
            // The dispatcher merges these with its lightbar-animation
            // logic in UpdateAnimTimer to decide whether to keep its
            // 33 ms timer running.
            // Per-slot settings and Sony assignment groups are snapshotted
            // every 250 ms. Each polling tick consumes those cached facts.
            var settingsForPoke = SettingsManager.UserSettings;
            long pokeNow = System.Environment.TickCount64;
            long steeringNow = SteeringResistanceClockForTest?.Invoke() ?? pokeNow;
            if (pokeNow - _sonyPokeCfgRefreshTick >= 250)
            {
                _sonyPokeCfgRefreshTick = pokeNow;
                RefreshSonyPokeCfg(settingsForPoke);
            }
            // Pass 1 (owner facts, 2026-07-20): compute every slot's own
            // need first; pass 2 pokes each dispatcher with the OR across
            // its share group, so the OWNER slot's timer runs whenever any
            // slot sharing its pad has a reason to rumble, and the final
            // stop frame lands only when the whole group goes quiet.
            int needGameMask = 0, needAudioMask = 0, sonyHapticMask = 0;
            for (int padIndex = 0; padIndex < MaxPads; padIndex++)
            {
                // Empty pad — no VC means no dispatcher to poke. Skip the
                // lock acquire + UserSettings scan that would otherwise
                // run 14× per cycle on a typical 2-active-slot setup.
                if (!SettingsManager.SlotCreated[padIndex]) continue;

                var raw = VibrationStates[padIndex];
                // Impulse trigger motors keep the dispatcher's timer
                // alive same as main motors. Without this, the Xbox-VC →
                // DualSense AT Vibration auto-route never fires: a game
                // writing only impulse triggers (no main rumble, no
                // animated lightbar, no audio rumble) parks the timer
                // and the dispatcher never polls VibrationStates.
                bool hasGameRumble = raw != null && (
                    raw.LeftMotorSpeed > 0 || raw.RightMotorSpeed > 0
                    || raw.LeftTriggerMotorSpeed > 0 || raw.RightTriggerMotorSpeed > 0);
                // An active macro rumble override on a Sony slot needs
                // the dispatcher's timer running so the override actually
                // reaches the motors. Treat it as game-rumble equivalent
                // for timer-keepalive purposes — the dispatcher's per-
                // device rumble pump merges them via max() at write time.
                if (!hasGameRumble && MacroRumbleOverrides[padIndex].IsActive)
                    hasGameRumble = true;
                // A macro's trigger rumble is an override of its own and needs the
                // timer as much. The triggers of a DualSense and of a Flydigi Apex
                // pad, and the motors of a DualShock 4 that folds trigger rumble
                // into them, take it only in a dispatcher pass, and the pass after
                // it ends writes the stop.
                if (!hasGameRumble && MacroTriggerRumbleOverrides[padIndex].IsActive)
                    hasGameRumble = true;
                // A steering at-lock trigger-vibration pulse (#94 ch.2) likewise needs the
                // dispatcher's timer alive so the momentary block reaches the trigger
                // actuators when nothing else is driving the slot.
                if (!hasGameRumble && SteeringTrigVibOverrides[padIndex].IsActive)
                    hasGameRumble = true;
                // A touchpad swipe-haptic burst (#219) rides the dispatcher's
                // rumble bytes on Sony pads; while one is live the timer must
                // run even on an otherwise idle slot, or the tick silently
                // never reaches the motors.
                if (!hasGameRumble && TouchpadPulseService.IsSlotActive(padIndex))
                    hasGameRumble = true;
                // Haptics a game plays as audio on the slot's DualSense
                // persona reach a DualShock 4 on it as rumble (discussion
                // #522), which only the dispatcher writes, so the timer runs
                // while they play. A DualSense playing the haptics itself
                // takes none and wakes nothing.
                if (SonyPadTakesPersonaHaptics(padIndex, pokeNow))
                {
                    sonyHapticMask |= 1 << padIndex;
                    hasGameRumble = true;
                }

                // Config-derived poke facts come from the 250 ms snapshot
                // below (the engage-family pattern): audio enables and
                // constant-force values change only on user edit, and the
                // per-tick lock + Items walk + string compares + parses ran
                // per created slot every pass. An edit lands within a
                // quarter second, matching the sibling snapshots' contract.
                if (!hasGameRumble && _sonySteeringAngleEnabled[padIndex]
                    && ReadSteeringAngleFrame(padIndex) != 0)
                    hasGameRumble = true;
                // The steering at-lock trigger resistance (#94 ch.4) reaches the
                // triggers only in a dispatcher pass, so a change in the force it
                // writes keeps the timer alive a moment on a slot whose
                // DualSense or Flydigi pad shows it, and the pass after the last
                // change writes where it stopped. A force that holds still, or
                // that no pad on the slot shows, keeps no timer.
                if (SteeringResistanceMoved(padIndex, steeringNow) && SlotShowsSteeringResistance(padIndex))
                    hasGameRumble = true;
                var poke = _sonyPokeCfg[padIndex];
                bool hasAudioRumbleEnabled = poke.audio;
                if (!hasGameRumble && poke.cfPoke) hasGameRumble = true;

                if (hasGameRumble) needGameMask |= 1 << padIndex;
                if (hasAudioRumbleEnabled) needAudioMask |= 1 << padIndex;
            }
            Volatile.Write(ref _sonyPersonaHapticSlots, sonyHapticMask);

            // Pass 2: group-OR poke.
            for (int padIndex = 0; padIndex < MaxPads; padIndex++)
            {
                if (!SettingsManager.SlotCreated[padIndex]) continue;
                var (needG, needA) = GroupNeed(needGameMask, needAudioMask,
                    _sonyPokeCfg[padIndex].shareMask, padIndex);
                UserEffectsDispatcher.OnPollingTick(padIndex, needG, needA);
            }
            if (QuietPassCount.Armed) _quietCount?.Mark(QuietPassCount.Part.Post);
        }

        // Per-slot dispatcher-poke config snapshot (see the 250 ms refresh
        // in the caller): audio (either audio-rumble enable) and cfPoke
        // (constant force or constant trigger force enabled with nonzero
        // components, the game-rumble-equivalent keepalive that keeps the
        // Sony dispatcher's effect-packet timer running on game-silent,
        // lightbar-static slots).
        private readonly (bool audio, bool cfPoke, int shareMask)[] _sonyPokeCfg =
            new (bool, bool, int)[MaxPads];

        // Scratch for RefreshSonyPokeCfg's share-group build (250 ms
        // cadence, refresh thread only): Sony-vendor and Flydigi Apex guids and
        // per-guid slot masks. Reused to keep the refresh allocation-free.
        private readonly System.Collections.Generic.HashSet<Guid> _sonyGuidScratch = new();
        private readonly System.Collections.Generic.Dictionary<Guid, int> _sonyGuidSlotMask = new();
        private long _sonyPokeCfgRefreshTick;
        private readonly bool[] _sonySteeringAngleEnabled = new bool[MaxPads];

        /// <summary>How long after the steering resistance's force last moved
        /// the dispatcher's timer keeps running: three of its ticks.</summary>
        internal const int SteeringResistanceHoldMs = 100;

        /// <summary>Test seam: the clock of the steering resistance's hold, in
        /// place of Environment.TickCount64, for a test that runs the
        /// dispatcher's ticks on its own clock. Null in the app.</summary>
        internal Func<long> SteeringResistanceClockForTest;

        // What each slot's steering resistance last wrote, as the dispatcher
        // writes it (UserEffectsDispatcher.SteeringResistanceWritten), and
        // when it last changed. Poll thread only.
        private readonly int[] _steeringResistanceForce = new int[MaxPads];
        private readonly long[] _steeringResistanceMovedAt = new long[MaxPads];

        /// <summary>The slots with a DualSense assigned, the pads whose
        /// triggers take the steering resistance, from the 250 ms snapshot.</summary>
        private int _dualSenseSlotMask;

        /// <summary>Whether a pad on the slot may take the steering resistance
        /// on its triggers: a DualSense, or a pad the slot's last effects pass
        /// handed trigger effects to. Poll thread.</summary>
        private bool SlotShowsSteeringResistance(int padIndex)
            => (_dualSenseSlotMask & (1 << padIndex)) != 0 || UserEffectsDispatcher.SlotHasTriggerEffectPad(padIndex);

        /// <summary>Whether the slot's steering resistance force changed on
        /// this poll pass or within <see cref="SteeringResistanceHoldMs"/>
        /// before it. Poll thread.</summary>
        private bool SteeringResistanceMoved(int padIndex, long nowMs)
        {
            int force = UserEffectsDispatcher.SteeringResistanceWritten(SteeringAtResistance[padIndex]);
            if (force != _steeringResistanceForce[padIndex])
            {
                _steeringResistanceForce[padIndex] = force;
                _steeringResistanceMovedAt[padIndex] = nowMs;
                return true;
            }
            long movedAt = _steeringResistanceMovedAt[padIndex];
            return movedAt != 0 && nowMs - movedAt < SteeringResistanceHoldMs;
        }

        // The Sony guids whose effects the dispatcher writes (DualSense,
        // DualSense Edge, DualShock 4), refreshed with the masks above, and
        // the bit per slot whose persona haptics one of them takes as rumble
        // (discussion #522). The poke pass writes the bits every tick for
        // the dispatcher's change detection, InputService's raw rumble read.
        private readonly System.Collections.Generic.HashSet<Guid> _sonyEffectsGuidScratch = new();
        private readonly System.Collections.Generic.HashSet<Guid> _dualSenseGuidScratch = new();
        private int _sonyPersonaHapticSlots;

        /// <summary>Whether a pad the dispatcher writes on the slot takes the
        /// slot's persona haptics as rumble: a DualShock 4, or a DualSense
        /// whose haptic route is down. Poll thread, over the poke pass's
        /// snapshot.</summary>
        private bool SonyPadTakesPersonaHaptics(int slot, long nowMs)
        {
            if (PersonaHapticLevel(slot, nowMs) == 0L) return false;
            foreach (var kv in _sonyGuidSlotMask)
                if ((kv.Value & (1 << slot)) != 0 && _sonyEffectsGuidScratch.Contains(kv.Key)
                    && PersonaHapticRumble.TakesRumble(slot, kv.Key, nowMs))
                    return true;
            return false;
        }

        /// <summary>The slot's persona haptic level while a pad the
        /// dispatcher writes takes it as rumble, else 0. Any thread.</summary>
        internal long SonyPersonaHapticLevel(int slot, long nowMs)
            => (uint)slot < MaxPads && (Volatile.Read(ref _sonyPersonaHapticSlots) & (1 << slot)) != 0
                ? PersonaHapticLevel(slot, nowMs) : 0L;

        private void RefreshSonyPokeCfg(SettingsCollection settings)
        {
            for (int slot = 0; slot < MaxPads; slot++) _sonyPokeCfg[slot] = default;
            Array.Clear(_sonySteeringAngleEnabled);
            _dualSenseSlotMask = 0;
            if (settings == null) return;

            // Share-group prep (owner facts, 2026-07-20): a Sony pad
            // assigned to several slots is written only by its OWNER slot,
            // whose own need can be false while a sharing slot rumbles.
            // Collect Sony-vendor guids under the devices lock (taken and
            // RELEASED before the settings lock; the canon order allows
            // nesting devices->settings but never the reverse).
            _sonyGuidScratch.Clear();
            _sonyGuidSlotMask.Clear();
            _sonyEffectsGuidScratch.Clear();
            _dualSenseGuidScratch.Clear();
            int dualSenseSlots = 0;
            var devicesForMask = SettingsManager.UserDevices;
            if (devicesForMask != null)
            {
                lock (devicesForMask.SyncRoot)
                {
                    foreach (var ud in devicesForMask.Items)
                    {
                        if (ud == null) continue;
                        // A Flydigi Apex pad's triggers have one writer too, and it
                        // gives them the trigger rumble of every slot the pad is on.
                        if (ud.VendorId != 0x054C // Sony VID
                            && UserEffectsDispatcher.TriggerEffectPadOf(ud.InstanceGuid)?.MovesTriggers != true) continue;
                        if (ud.InstanceGuid == Guid.Empty) continue;
                        _sonyGuidScratch.Add(ud.InstanceGuid);
                        if (TouchpadPulseService.IsSonyRumblePad(ud))
                            _sonyEffectsGuidScratch.Add(ud.InstanceGuid);
                        if (DualSenseStatusBytes.IsDualSense(ud.VendorId, ud.ProdId))
                            _dualSenseGuidScratch.Add(ud.InstanceGuid);
                    }
                }
            }

            lock (settings.SyncRoot)
            {
                for (int i = 0; i < settings.Items.Count; i++)
                {
                    var us = settings.Items[i];
                    if (us == null || us.MapTo < 0 || us.MapTo >= MaxPads) continue;
                    var ps = us.GetPadSetting();
                    if (ps == null) continue;
                    if (ps.SteeringAngleRumbleEnabled == "1")
                        _sonySteeringAngleEnabled[us.MapTo] = true;
                    var cur = _sonyPokeCfg[us.MapTo];
                    if (!cur.audio
                        && (ps.AudioRumbleEnabled == "1" || ps.AudioRumbleTriggersEnabled == "1"))
                        cur.audio = true;
                    if (!cur.cfPoke
                        && ps.ConstantForceEnabled == "1"
                        && (ParseConstantForceComponent(ps.ConstantForceX) != 0.0
                            || ParseConstantForceComponent(ps.ConstantForceY) != 0.0))
                        cur.cfPoke = true;
                    if (!cur.cfPoke
                        && ps.ConstantTriggerForceEnabled == "1"
                        && (ParseConstantForceComponent(ps.ConstantTriggerForceLeft) != 0.0
                            || ParseConstantForceComponent(ps.ConstantTriggerForceRight) != 0.0))
                        cur.cfPoke = true;
                    _sonyPokeCfg[us.MapTo] = cur;
                }

                // Second pass, same lock: per-guid slot masks for the
                // devices collected above.
                for (int i = 0; i < settings.Items.Count; i++)
                {
                    var us = settings.Items[i];
                    if (us == null) continue;
                    int slot = us.MapTo;
                    if (slot < 0 || slot >= MaxPads) continue;
                    if (!_sonyGuidScratch.Contains(us.InstanceGuid)) continue;
                    _sonyGuidSlotMask.TryGetValue(us.InstanceGuid, out int m);
                    _sonyGuidSlotMask[us.InstanceGuid] = m | (1 << slot);
                    if (_dualSenseGuidScratch.Contains(us.InstanceGuid)) dualSenseSlots |= 1 << slot;
                }
            }
            _dualSenseSlotMask = dualSenseSlots;

            FoldShareMasks(_sonyGuidSlotMask, _sonyPokeCfg);
        }

        /// <summary>Pure fold, extracted for the tests: a slot's share
        /// mask is the union of the slot masks of every Sony device and
        /// Flydigi Apex assigned to it (self bit included via the device's
        /// own row). Slots with neither keep 0 and the poke loop falls
        /// back to their own bit.</summary>
        internal static void FoldShareMasks(
            System.Collections.Generic.Dictionary<Guid, int> guidSlotMasks,
            (bool audio, bool cfPoke, int shareMask)[] cfg)
        {
            foreach (var kvp in guidSlotMasks)
            {
                int m = kvp.Value;
                for (int slot = 0; slot < cfg.Length; slot++)
                {
                    if ((m & (1 << slot)) == 0) continue;
                    var cur = cfg[slot];
                    cur.shareMask |= m;
                    cfg[slot] = cur;
                }
            }
        }

        /// <summary>Pure group-need decision, extracted for the tests
        /// (owner facts, 2026-07-20): a slot is poked with the OR of
        /// need across its share group. A slot with no share group
        /// falls back to its own bit.</summary>
        internal static (bool game, bool audio) GroupNeed(
            int needGameMask, int needAudioMask, int shareMask, int padIndex)
        {
            int m = shareMask;
            if (m == 0) m = 1 << padIndex;
            return ((needGameMask & m) != 0, (needAudioMask & m) != 0);
        }

        // PadSetting stores ConstantForceX/Y as InvariantCulture strings
        // (XmlElement-serialized). Parse defensively: anything we can't
        // turn into a number reads as zero so the dispatcher-timer poke
        // logic above never trips on a malformed setting.
        private static double ParseConstantForceComponent(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0.0;
            return double.TryParse(s, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double v)
                && double.IsFinite(v) ? v : 0.0;
        }

        /// <summary>Finds the PTP device handle for a given InstanceGuid.</summary>
        private IntPtr FindPtpHandle(Guid instanceGuid)
        {
            foreach (var kvp in _ptpHandleToGuid)
            {
                if (kvp.Value == instanceGuid)
                    return kvp.Key;
            }
            return IntPtr.Zero;
        }

        /// <summary>Idle disconnect countdown for one device (#162), the
        /// DS4Windows activity-stamp pattern (DS4Device.cs:1437-1491): refresh the activity
        /// stamp whenever the input is non-idle, and once the stamp ages past
        /// the per-device timeout, drop the Bluetooth link on a worker so the
        /// controller sleeps. Gamepad-typed devices use the absolute idle
        /// test; everything else uses change detection against the previous
        /// poll. BluetoothLinkHelper decides target eligibility. Charging
        /// does not pause the idle countdown.</summary>
        internal static void UpdateIdleDisconnect(UserDevice ud, CustomInputState state)
        {
            long now = Environment.TickCount64;

            // First tick after a (re)connect: each connection opens a fresh
            // wrapper instance, so a reference mismatch marks it exactly once.
            // Stamp fresh so the countdown starts from reconnect, never from a
            // stale pre-disconnect stamp (InputState is not cleared on
            // disconnect, so the stale stamp would otherwise fire the
            // disconnect instantly on an idle reconnecting pad).
            if (!ReferenceEquals(ud.IdleTrackedConnection, ud.Device))
            {
                ud.IdleTrackedConnection = ud.Device;
                ud.LastActiveTick = now;
                // Quick Charge (#372) deliberately does NOT re-arm here:
                // its edge memory must survive the reconnect, or a user who
                // re-links Bluetooth while the cable stays in would be
                // dropped again on arrival. The unplug (a known
                // charging=false read) is the only re-arm.
                return;
            }

            CheckQuickCharge(ud, state, now);

            if (ud.IdleDisconnectSeconds <= 0)
            {
                ud.LastActiveTick = now;
                return;
            }

            bool idle = ud.CapType == InputDeviceType.Gamepad
                ? IdleInputDetector.IsGamepadIdle(state, ud.OldInputState)
                : IdleInputDetector.IsUnchanged(state, ud.OldInputState);

            if (!idle || ud.LastActiveTick == 0)
            {
                ud.LastActiveTick = now;
                return;
            }

            // The countdown itself only needs ~1 Hz resolution.
            if (now - ud.LastIdleCheckTick < 1000) return;
            ud.LastIdleCheckTick = now;

            if (now - ud.LastActiveTick < ud.IdleDisconnectSeconds * 1000L) return;
            // No charging gate, diverging from DS4Windows: the user may want
            // an idle pad to disconnect while it charges (the countdown's
            // whole point is that the pad is sitting untouched), and dropping
            // Bluetooth does not interrupt charging.
            if (!PadForge.Common.Input.BluetoothLinkHelper.IsDisconnectTarget(ud.DevicePath, ud.VendorId, ud.ProdId, ud.SerialNumber)) return;

            // Re-arm so a failed or ignored disconnect retries after a full
            // countdown instead of hammering the radio every second.
            ud.LastActiveTick = now;

            FireIdleDisconnect(ud);
        }

        /// <summary>Quick Charge (#372, discussion #367, reworked after
        /// @Jobima1st's bench showed the USB-twin scan never firing): the
        /// trigger is this Bluetooth-connected pad's OWN charging report,
        /// the DS4Windows shape and the owner-directed design ("the same
        /// behavior as the idle timeout, with the charging state as the
        /// trigger instead of the timer"). PadForge's 5 s battery sample
        /// (SDL_GetGamepadPowerInfo, CHARGING or CHARGED) sees the plug on
        /// the SAME record the checkbox lives on, so there is
        /// no twin record, no serial parsing, and no dependence on the USB
        /// side enumerating at all, and a wall charger triggers exactly
        /// like a PC port. The drop is a rising-edge one-shot through the
        /// idle timeout's own hardware-confirmed lane
        /// (<see cref="FireIdleDisconnect"/>): QuickChargePrevCharging
        /// remembers the last read across reconnects, so a user who
        /// deliberately re-links Bluetooth while the cable stays in reads
        /// charging with no edge and is left alone until the next unplug
        /// re-arms it, the same user-outranks-automation principle as
        /// #366's pin. A read with no battery level and no charge says
        /// nothing about the cable and is skipped: the wrapper's first read
        /// of a newly opened pad comes before SDL has posted any power
        /// state, and SDL answers the same while its state is unknown.
        /// The first known read after the check starts observing a record
        /// seeds that memory instead of comparing against it (see
        /// <see cref="QuickChargeStep"/>), so an app restart or a Bluetooth
        /// re-link with the cable in does not read a default or unknown
        /// false as a plug edge and drop the link the user chose to keep.</summary>
        private static void CheckQuickCharge(UserDevice ud, CustomInputState state, long now)
        {
            if (!ud.QuickChargeEnabled)
            {
                // Off: forget the observation so the next enable seeds
                // afresh from the live read. Otherwise a stale unplugged
                // memory from before the flag went off would fire on the
                // first read after it comes back on while already plugged.
                if (ud.LastQuickChargeCheckTick != 0) ud.LastQuickChargeCheckTick = 0;
                return;
            }
            if (state.BatteryPercent < 0 && !state.BatteryCharging) return;
            if (!QuickChargeStep(ud, state.BatteryCharging, now)) return;

            // Two shapes reach this edge, because BuildInstanceGuid keys
            // identity on serial:{vid}:{pid}:{serial} and Sony pads report
            // the SAME MAC serial on both transports, so the cable does NOT
            // create a twin record: the USB arrival REBINDS this record and
            // overwrites DevicePath with the USB path. That rebind is what
            // killed both earlier passes on @Jobima1st's bench (the twin
            // scan found no second record because there never is one, and
            // the first edge rework died on a Bluetooth-path gate that the
            // rebind had already falsified).
            if (PadForge.Common.DeviceTransport.IsBluetooth(ud.DevicePath, ud.VendorId, ud.ProdId, ud.SdlGuid))
            {
                // Still Bluetooth-pathed: the wall-charger shape (power with
                // no USB data), or a pad SDL does not de-dup. Full #162 lane.
                if (!PadForge.Common.Input.BluetoothLinkHelper.IsDisconnectTarget(ud.DevicePath, ud.VendorId, ud.ProdId, ud.SerialNumber))
                {
                    PadForge.Engine.SdlDiagLog.WriteLine(
                        $"QUICKCHARGE {ud.VendorId:X4}:{ud.ProdId:X4} edge on Bluetooth path but not a disconnect target, serial={ud.SerialNumber}");
                    return;
                }
                PadForge.Engine.SdlDiagLog.WriteLine(
                    $"QUICKCHARGE {ud.VendorId:X4}:{ud.ProdId:X4} charging over Bluetooth, dropping link serial={ud.SerialNumber}");
                FireIdleDisconnect(ud);
                return;
            }

            // Wired-pathed: the cable-into-PC shape. The record now reads
            // through the USB wrapper, but the pad's Bluetooth radio link
            // may still be up (SDL's de-dup removes only the JOYSTICK).
            // The link is addressed by the record's own MAC serial, which
            // the rebind preserves (an arrival that reports no serial never
            // erases one). A pad that was never on Bluetooth makes this a
            // cheap radio query that finds nothing.
            if (!PadForge.Common.Input.BluetoothLinkHelper.TryParseAddress(ud.SerialNumber, out long qcAddr) || qcAddr == 0)
            {
                PadForge.Engine.SdlDiagLog.WriteLine(
                    $"QUICKCHARGE {ud.VendorId:X4}:{ud.ProdId:X4} edge on wired path but no parseable address, serial={ud.SerialNumber}");
                return;
            }
            PadForge.Engine.SdlDiagLog.WriteLine(
                $"QUICKCHARGE {ud.VendorId:X4}:{ud.ProdId:X4} charging on wired rebind, dropping radio by address serial={ud.SerialNumber}");
            DropRadioByAddress(ud.SerialNumber);
        }

        /// <summary>The capturing tail of Quick Charge's wired drop, in a
        /// method of its own for the reason <see cref="FireIdleDisconnect"/>
        /// is: a lambda that captures a local of
        /// <see cref="CheckQuickCharge"/> made Roslyn allocate its display
        /// class at that method's entry, 24 bytes for every device on every
        /// pass, though the lambda runs only on a plug edge (measured
        /// 2026-11-16: 289 bytes a pass with twelve devices, the poll
        /// thread's whole allocation).</summary>
        private static void DropRadioByAddress(string serial)
            => System.Threading.Tasks.Task.Run(() =>
                PadForge.Common.Input.BluetoothLinkHelper.TryDisconnect(serial));

        /// <summary>Pure rising-edge decision for Quick Charge, extracted
        /// for the tests (the GroupNeed arrangement): true exactly when the
        /// charging read goes false to true. A false read re-arms. The edge
        /// memory lives on the record and survives reconnects by design;
        /// see <see cref="UserDevice.QuickChargePrevCharging"/>.</summary>
        internal static bool QuickChargeEdge(UserDevice ud, bool charging)
        {
            if (!charging)
            {
                ud.QuickChargePrevCharging = false;
                return false;
            }
            if (ud.QuickChargePrevCharging) return false;
            ud.QuickChargePrevCharging = true;
            return true;
        }

        /// <summary>One observation of a record's charging read, pure for
        /// the tests: true exactly when this read is a plug edge the
        /// caller should act on. The caller passes known reads only.
        /// Three gates in order. The FIRST read of a record
        /// (LastQuickChargeCheckTick still zero) seeds the edge memory
        /// from the live state and is never an edge: both fields are
        /// [XmlIgnore], so after an app restart the memory is the
        /// default false, and comparing a plugged-in pad's first read
        /// against that default fired a drop on a link the user had
        /// deliberately re-made while the cable stayed in. The same rule
        /// means turning the checkbox on while already plugged does not
        /// drop the link, which is the stated trigger (the charging edge,
        /// never the charging state). Then the ~1 Hz cadence, the idle
        /// countdown's own discipline. Then <see cref="QuickChargeEdge"/>.</summary>
        internal static bool QuickChargeStep(UserDevice ud, bool charging, long now)
        {
            if (ud.LastQuickChargeCheckTick == 0)
            {
                ud.QuickChargePrevCharging = charging;
                ud.LastQuickChargeCheckTick = now;
                return false;
            }
            if (now - ud.LastQuickChargeCheckTick < 1000) return false;
            ud.LastQuickChargeCheckTick = now;
            return QuickChargeEdge(ud, charging);
        }

        /// <summary>The capturing tail of the idle-disconnect countdown,
        /// extracted so the closure's display class allocates only when a
        /// disconnect actually fires. Inside the caller the captured
        /// locals sat in the method-body scope, so Roslyn allocated the
        /// display class at METHOD ENTRY, per device per poll tick,
        /// even though every call early-returned at the 1 Hz gate
        /// (dotnet-trace AllocationTick: ~675 KB/s, the process's single
        /// largest allocator post-pooling).</summary>
        private static void FireIdleDisconnect(UserDevice ud)
        {
            ushort vid = ud.VendorId, pid = ud.ProdId;
            string path = ud.DevicePath, serial = ud.SerialNumber ?? string.Empty;
            string[] bthIds = ud.HidHideInstanceIds?.ToArray();
            IntPtr gamepadHandle = ud.Device?.GamepadHandle ?? IntPtr.Zero;
            System.Threading.Tasks.Task.Run(() =>
                PadForge.Common.Input.BluetoothLinkHelper.TryDisconnectDevice(vid, pid, path, serial, bthIds, gamepadHandle));
        }

        // ─────────────────────────────────────────────
        //  Force feedback
        // ─────────────────────────────────────────────

        /// <summary>Whether a device with no rumble cache needs one. It now
        /// has what UserDevice.LoadFromDevice makes one for, SDL rumble or SDL
        /// haptics, and had neither when it was loaded. Or PadForge's own
        /// writers drive it, which needs neither.</summary>
        internal static bool NeedsARumbleCache(UserDevice ud)
            => ud != null && ud.ForceFeedbackState == null && ud.Device != null
               && (ud.Device.HasRumble || ud.Device.HasHaptic || HasOwnForceWriter(ud));

        /// <summary>Whether PadForge's own writers play forces on the device,
        /// which has no rumble and no haptics in SDL then. SDL drives a few
        /// Logitech wheels itself. Any other wheel has haptics there only with
        /// its maker's driver installed, and so do Fanatec's pedals.</summary>
        internal static bool HasOwnForceWriter(UserDevice ud)
            => ud != null && (WheelCenteringFacts.IsNativeWheel(ud.VendorId, ud.ProdId)
               || FanatecRawHidWriter.IsFanatecPedal(ud.VendorId, ud.ProdId));

        /// <summary>Whether PadForge plays rumble or forces on the device,
        /// through SDL or through a writer of its own.</summary>
        internal static bool PlaysForces(UserDevice ud)
            => ud != null && (ud.HasForceFeedback || HasOwnForceWriter(ud));

        /// <summary>A program's device that takes trigger effects (#600 item
        /// 18) hears the ones the game, a game mod or a macro sent the
        /// DualSense of the first of its slots (<paramref name="slots"/>, the
        /// first <paramref name="count"/>) that holds any, as directional
        /// force feedback takes the first slot that has it. Once no slot holds
        /// any, it hears the off pair, so the program stops playing the last
        /// effect. Called once per pass, so an unchanged pair costs a compare
        /// (ProgramDevice.SetTriggerEffects).</summary>
        internal static void PassTriggerEffects(ProgramDevice device, UserSetting[] slots, int count, Span<byte> left, Span<byte> right)
        {
            bool found = false;
            for (int i = 0; i < count && i < slots.Length && !found; i++)
            {
                int padIndex = slots[i]?.MapTo ?? -1;
                if (padIndex < 0 || padIndex >= MaxPads) continue;
                found = UserEffectsDispatcher.TryGetInboundTriggerEffects(padIndex, left, right);
            }
            if (!found)
            {
                left.Slice(0, 11).Clear();
                right.Slice(0, 11).Clear();
            }
            device.SetTriggerEffects(left, right);
        }

        /// <summary>
        /// Applies force feedback (rumble) to a device based on the vibration
        /// state received from games through the virtual controller. The v2 bus
        /// no longer carries any of this, so naming it here sent readers to the
        /// wrong driver.
        ///
        /// When a device is mapped to multiple slots, vibration from all slots
        /// is combined (max of each motor) so rumble from any game reaches the
        /// physical controller.
        /// </summary>
        private void ApplyForceFeedback(UserDevice ud)
        {
            if (ud == null)
                return;
            if (_remoteWheelOwed) SendOwedRemoteWheel(ud);
            if (_remotePadOwed) SendOwedRemotePad(ud);
            // A Sony pad's effect, a player's number and a light are made when
            // they change. The last one to a pad of another PC can be lost on the
            // way, so this pass sends it again (RemoteLinkOutputRouter.HeldFrame).
            // It stands ahead of the gates below, since a pad without motors has a
            // number and a light too.
            if (ud.Device is PadForge.Engine.RemoteLink.RemotePeerDevice && !OutputsQuiesced)
                RemoteLinkOutputRouter.RepeatLastFrames(ud.DevicePath);
            if (ud.ForceFeedbackState == null)
            {
                // A haptic mouse, keyboard or the Razer Sensa row (#494)
                // reports no SDL rumble, so loading the device never made its
                // cache. It is made here, on the poll thread, which alone
                // writes it in this pass, the way Bliss-Box makes it at its
                // hand-off. A new cache starts from zero, so the row's stored
                // level does too: one kept from before the row was removed
                // and found again would otherwise play on, since a zero
                // against a zero cache reads as no change (the #402 rule in
                // UserDevice.LoadFromDevice).
                // A Falcon (#521) reports no SDL rumble either: its haptic
                // thread renders the force this pass hands it.
                // A pad whose rumble SDL found after the open
                // (SdlDeviceWrapper.TakeLateRumbleCapability) had none when
                // it was loaded, so its cache is made here too. So is that of
                // a wheel PadForge drives itself, such as a G923 for
                // PlayStation without Logitech's software.
                bool falconRow = ud.Device is PadForge.Common.Input.Falcon.FalconDevice;
                bool gainedRumble = NeedsARumbleCache(ud);
                if (ud.Device == null || (!falconRow && !gainedRumble && !PadForge.Common.Input.Peripherals.PeripheralOutputs.TakesHaptics(ud)))
                    return;
                // A haptic row's stored level is zeroed with its new cache,
                // whether or not the row gained SDL rumble as well.
                if (!falconRow && PadForge.Common.Input.Peripherals.PeripheralOutputs.TakesHaptics(ud))
                    PadForge.Common.Input.Peripherals.PeripheralOutputs.StopHaptics(ud.InstanceGuid);
                ud.ForceFeedbackState = new ForceFeedbackState();
            }

            // Abnormal-exit quiesce (crash handler / ProcessExit): the
            // panic sweep zeroed the hardware once; without this gate
            // the very next tick re-asserts VibrationStates and the pad
            // buzzes through the crash dialog (discussion #179).
            if (OutputsQuiesced)
                return;

            // Xbox One+ routing: those devices skip the SDL-rumble path
            // entirely and write through XboxImpulseHidWriter, which sends
            // one 9-byte report to the pad's XUSB device interface whatever
            // the transport. SDL's HasRumble flag is
            // ignored — every Microsoft Xbox One+ controller has rumble
            // + impulse-trigger motors as a hardware fact. We still
            // require ud.Device != null so we know the controller is
            // currently connected.
            bool isXboxImpulse = XboxControllerIdentity.IsImpulseTriggerDevice(ud.VendorId, ud.ProdId);
            // Native vendor FFB (Logitech / Fanatec wheels + Fanatec pedals) is
            // written via a custom HID output report (RawHidOutput), bypassing
            // SDL. These devices don't necessarily advertise standard HID
            // rumble/haptic and are intercepted BEFORE the SDL path, so they skip
            // the HasRumble/HasHaptic gate. Dispatched below by ud.DevicePath, so
            // ud.Device may be null. Strictly VID/PID-gated — non-vendor devices
            // fall through to the unchanged scalar/haptic path.
            bool isLogitechWheel = LogitechRawHidWriter.IsLogitechWheel(ud.VendorId, ud.ProdId);
            bool isFanatecWheel  = FanatecRawHidWriter.IsFanatecWheel(ud.VendorId, ud.ProdId);
            bool isFanatecPedal  = FanatecRawHidWriter.IsFanatecPedal(ud.VendorId, ud.ProdId);
            bool isThrustmasterWheel = ThrustmasterRawHidWriter.IsThrustmasterWheel(ud.VendorId, ud.ProdId);
            bool isVendorFfb = isLogitechWheel || isFanatecWheel || isFanatecPedal || isThrustmasterWheel;
            // Padix PSX/USB converter (Buffalo BSGC101 / BSGC201): PadForge
            // writes the converter's 9-byte motor report itself, the same
            // sole-writer shape as the Xbox impulse path. SDL's rumble flag for
            // it only says whether Buffalo's effect plug-in is installed, and
            // that plug-in is never driven (#440).
            bool isPadixConverter = PadForge.Engine.PadixConverterIdentity.IsPlayStationConverter(ud.VendorId, ud.ProdId);
            // A Bliss-Box port's motors take the adapter's own commands while
            // Read Bliss-Box Adapters is on (#469), the converter's shape: SDL's
            // DirectInput path averages both motors into one sine effect.
            bool isBlissBox = PadForge.Engine.Common.BlissBox.BlissBoxApi.OwnsRumble(ud.VendorId, ud.ProdId);
            // A haptic mouse or keyboard, or the Razer Sensa row (#494): its
            // level goes to the peripheral backends, the converter's shape.
            // The mouse wrapper reports no SDL rumble, so this skips that
            // gate too. A row whose device sleeps keeps taking its level, so
            // the device plays the current one when it wakes.
            bool isPeripheralHaptic = PadForge.Common.Input.Peripherals.PeripheralOutputs.TakesHaptics(ud);
            // A Novint Falcon (#521): its haptic thread renders the slot's
            // force as force on the handle, the peripheral rows' shape, so it
            // passes the SDL gate with no SDL rumble of its own.
            var falcon = ud.Device as PadForge.Common.Input.Falcon.FalconDevice;
            bool isFalcon = falcon != null;
            // This PC's Falcon or one on another PC.
            bool forceOnHandle = isFalcon || ud.Device?.GetInputDeviceType() == InputDeviceType.NovintFalcon;
            if (!isXboxImpulse && !isVendorFfb && !isPadixConverter && !isBlissBox && !isPeripheralHaptic)
            {
                if (ud.Device == null || (!isFalcon && !ud.Device.HasRumble && !ud.Device.HasHaptic))
                    return;
            }
            else if ((isXboxImpulse || isPadixConverter || isBlissBox || isPeripheralHaptic) && ud.Device == null)
            {
                return;
            }

            // SDL stops a rumble 65.5 s after the call that set it. A level the
            // device holds is asked for again before then, whoever set it: this
            // pass, a Remote Link peer's relayed frame, or a Bliss-Box hand-back
            // (#572). Ahead of the slot lookup, so a pad held for a peer with
            // no slot of its own here is renewed too.
            ud.Device?.RenewHeldRumble();

            // ══════════════════════════════════════════════════════════════
            // SONY DS5 / DS4 SKIP — DO NOT REMOVE.
            // ══════════════════════════════════════════════════════════════
            // UserEffectsDispatcher is the SOLE writer of effect packets
            // for Sony DualSense / DualShock 4 — rumble + lightbar +
            // adaptive triggers + mic LED, all in one HID write per
            // dispatcher tick. SDL_RumbleJoystick MUST NOT be called
            // for these devices.
            //
            // Calling SDL rumble here would have SDL3's PS5/PS4 driver
            // write its own effect packet through a separate HID handle
            // that races with the dispatcher's per-tick writes. The
            // firmware applies whichever WriteFile lands most recently;
            // when the two writers' rumble bytes disagree (which they
            // always do during audio rumble, because AudioBassDetector.
            // MotorValue is sampled asynchronously from the WASAPI
            // callback), motors stutter at 30 Hz and the user perceives
            // weak rumble. This was the v3.1.x audio-rumble +
            // animated-lightbar regression. The architectural fix is
            // sole-writer mode; do not undo it.
            //
            // The poke loop at the end of UpdateInputStates keeps the
            // dispatcher's 33 ms timer alive across audio-rumble and
            // game-rumble periods even with a static / off lightbar.
            // Game rumble, test rumble, and audio rumble all flow
            // through the dispatcher's effect packet path.
            //
            // UserEffectsDispatcher is their one writer.
            const ushort SonyVid = 0x054C;
            if (ud.VendorId == SonyVid &&
                (ud.ProdId == 0x0CE6   // DualSense
              || ud.ProdId == 0x0DF2   // DualSense Edge
              || ud.ProdId == 0x05C4   // DS4 v1
              || ud.ProdId == 0x09CC   // DS4 v2
              || ud.ProdId == 0x0BA0)) // DS4 wireless adapter
                return;

            // Find ALL pad slots this device is mapped to (multi-slot assignment).
            var settings = SettingsManager.UserSettings;
            if (settings == null) return;

            int slotCount = settings.FindByInstanceGuid(ud.InstanceGuid, _instanceGuidBuffer);
            // In the focus suspension (RestDevices) a device ends what it plays
            // as one that no slot has. The branch below asks what the device
            // holds, so each stop goes out once. The settings of the slot it
            // has say what it keeps.
            bool rests = _focusSuspended && slotCount > 0;
            if (rests) slotCount = 0;
            // A wheel SDL drives keeps the centering spring of its slot, as one
            // PadForge drives itself does.
            bool keepsSpring = rests && ForceFeedbackState.IsGenericWheelSpringCapable(ud.Device);
            long hapticNow = Environment.TickCount64;
            if (slotCount == 0)
            {
                // A Flydigi Apex pad no slot is assigned (#586): its
                // triggers hold their last effect and its session its last
                // rumble until told otherwise, so they are let go once. In
                // the suspension the rumble alone stops here, unless a
                // peer's game plays it. The triggers go on until the service
                // closes the session of the pad, which goes unread
                // (FlydigiApexService.StaleAfterMs).
                if (!rests) PadForge.Common.Input.Flydigi.FlydigiApexService.Unassigned(ud.InstanceGuid);
                else if (!RemoteLinkOutputRouter.IsClaimedByPeer(ud.DevicePath) && !RemoteLinkOutputRouter.PeerWroteLast(ud.DevicePath))
                    PadForge.Common.Input.Flydigi.FlydigiApexService.TakeRumble(ud, 0, 0, out _);
                // A Falcon no slot is assigned holds itself up and does
                // nothing else (#521), unless a peer's game drives it. In the
                // suspension it keeps its feel (SilenceFalcons).
                if (isFalcon)
                {
                    if (!rests) UnassignFalcon(ud, falcon);
                    return;
                }
                if (RemoteLinkOutputRouter.IsPeerPath(ud.DevicePath))
                {
                    // A peer's wheel holds the last frame shipped to it, Vehicle
                    // mode's centering with it, until it is sent a stop frame. The
                    // vibration lane's stop makes none for a wheel, whose frames
                    // never set it, and repeats the one that went out here. A stop
                    // frame the link did not take goes again after a pause.
                    if (isVendorFfb && !isFanatecPedal && _appliedWheelFfb.ContainsKey(ud.DevicePath))
                    {
                        if (!WheelRests(ud.DevicePath, hapticNow) && !StopNativeWheel(ud)) _wheelRefusedAt[ud.DevicePath] = hapticNow;
                    }
                    // A Falcon on another PC keeps its feel in the suspension.
                    else if (rests && forceOnHandle)
                        RemoteLinkOutputRouter.ShipVibration(ud.DevicePath, StillVibration,
                            PadForge.Common.Input.Falcon.FalconSettings.ToWire(_instanceGuidBuffer[0].GetPadSetting()));
                    else RemoteLinkOutputRouter.StopVibration(ud.DevicePath);
                    return;
                }

                // Unassigning a device's last slot sends no zero of its own, so
                // a rumble in flight at that moment stayed on a forwarded pad's
                // page, which renews whatever it was last told (#402). Stop it
                // here, once, the tick the slots run out. Web pads and program
                // devices only (IRelayedFeedbackDevice): their one writer is
                // the event that passes the rumble on. Xbox impulse pads and vendor
                // wheels write through their own paths below, which this branch
                // cannot reach, and a pad a remote peer is driving (#138) keeps
                // its output, zero local slots or not: the peer's lease while it
                // is fresh, and past that whether the peer was the last writer,
                // since a peer holding an unchanged rumble soon sends no more.
                // Under the device's output gate (#416), the same one a peer's
                // relayed frame holds from its claim through its write, so the
                // decision here and the stop are one step against that write.
                // The gate is taken for a web pad only: a native device's pending
                // HID write under its gate must never hold the polling thread.
                if (ud.Device is PadForge.Engine.IRelayedFeedbackDevice && ud.ForceFeedbackState.IsActive)
                {
                    var relayed = ud.Device;
                    lock (ud.OutputSync)
                    {
                        if (ud.ForceFeedbackState.IsActive
                            && (relayed.HasRumble || relayed.HasHaptic)
                            && !RemoteLinkOutputRouter.IsClaimedByPeer(ud.DevicePath)
                            && !RemoteLinkOutputRouter.PeerWroteLast(ud.DevicePath))
                            ud.ForceFeedbackState.StopDeviceForces(relayed);
                    }
                }
                else if (!isVendorFfb && ud.Device != null && (ud.ForceFeedbackState.IsActive || keepsSpring)
                    && !StopRests(ud.InstanceGuid, hapticNow)
                    && System.Threading.Monitor.TryEnter(ud.OutputSync))
                {
                    // A native rumble device also needs a final zero after its
                    // last assignment leaves. Retry next poll if a peer owns
                    // the write gate, without waiting for that device's I/O.
                    // The zero is recorded once the device has it. One it
                    // refused goes to it again after a pause. An Xbox pad's
                    // writer looks for the pad at once the first time, and then
                    // no oftener than its own cooldown has it.
                    try
                    {
                        if (!RemoteLinkOutputRouter.IsClaimedByPeer(ud.DevicePath)
                            && !RemoteLinkOutputRouter.PeerWroteLast(ud.DevicePath))
                        {
                            bool taken = true;
                            if (isXboxImpulse)
                            {
                                taken = XboxImpulseHidWriter.Write(ud, 0, 0, 0, 0, force: !_stopRefusedAt.ContainsKey(ud.InstanceGuid));
                                if (taken) ud.ForceFeedbackState.TryRecordXboxImpulseSnapshot(0, 0, 0, 0);
                            }
                            else if (isPadixConverter)
                            {
                                taken = PadixConverterRawHidWriter.Write(ud.DevicePath, 0, 0);
                                if (taken) ud.ForceFeedbackState.TryRecordMotorSnapshot(0, 0);
                            }
                            else if (isBlissBox)
                            {
                                taken = BlissBoxRuntime.SetRumble(ud.DevicePath, 0, 0);
                                if (taken) ud.ForceFeedbackState.TryRecordMotorSnapshot(0, 0);
                            }
                            else if (isPeripheralHaptic)
                            {
                                PadForge.Common.Input.Peripherals.PeripheralOutputs.SetMotors(ud.InstanceGuid, 0, 0);
                                ud.ForceFeedbackState.TryRecordMotorSnapshot(0, 0);
                            }
                            else if (keepsSpring)
                                taken = ud.ForceFeedbackState.SetDeviceForces(ud, ud.Device, _instanceGuidBuffer[0].GetPadSetting(), StillVibration);
                            else taken = ud.ForceFeedbackState.StopDeviceForces(ud.Device);
                            if (taken) _stopRefusedAt.TryRemove(ud.InstanceGuid, out _);
                            else _stopRefusedAt[ud.InstanceGuid] = hapticNow;
                        }
                    }
                    finally { System.Threading.Monitor.Exit(ud.OutputSync); }
                }
                else if (isVendorFfb && !string.IsNullOrEmpty(ud.DevicePath)
                    && _appliedWheelFfb.ContainsKey(ud.DevicePath)
                    && !WheelRests(ud.DevicePath, hapticNow)
                    && System.Threading.Monitor.TryEnter(ud.OutputSync))
                {
                    // A vendor wheel or pedal holds its last force in firmware
                    // and its writers never mark its force-feedback state
                    // active, so the branch above could never reach it and an
                    // unassigned wheel kept pulling for the life of the
                    // process. Stop the
                    // family's own force and drop the signature, or a
                    // reassignment would match the stale entry and skip the
                    // write that re-establishes the force. A wheel that
                    // refuses its stop keeps its entry and gets another after
                    // a pause.
                    try
                    {
                        if (!RemoteLinkOutputRouter.IsClaimedByPeer(ud.DevicePath)
                            && !RemoteLinkOutputRouter.PeerWroteLast(ud.DevicePath))
                        {
                            if (!StopNativeWheel(ud)) WheelRefused(ud.DevicePath, hapticNow);
                        }
                    }
                    finally { System.Threading.Monitor.Exit(ud.OutputSync); }
                }
                return;
            }

            // Per-(device, slot) PadSetting drives the audio-rumble + FFB
            // gain applied to THIS device. Different physical devices on
            // the same slot can have different gain / audio rumble settings,
            // so each device pulls its own UserSetting's PadSetting rather
            // than reading slotSettings[0]'s like the per-slot meter pass
            // does. For directional FFB data, use the first slot that
            // has it (no sensible way to combine two polar directions).
            ushort combinedL = 0, combinedR = 0;
            ushort combinedLT = 0, combinedRT = 0;
            Vibration directionalSource = null;
            PadSetting firstPadSetting = null;
            // The setting belonging to whichever device actually produced the
            // directional force, as distinct from the first device processed.
            PadSetting directionalPadSetting = null;
            // A wheel that centers itself (#588) does so whether or not a slot
            // gives a force this pass, so it keeps its first slot's settings
            // through a pass that gives none: a slot with no vibration state
            // yet, or a test rumble aimed at another device in the slot.
            bool centersItself = (isVendorFfb && !isFanatecPedal) || ForceFeedbackState.IsGenericWheelVehicleCapable(ud.Device);
            PadSetting centeringPadSetting = null;
            // Centering runs for a wheel on a slot that is created and turned on
            // (centeringSlot), in the engine's active pass. A wheel left on a
            // disabled slot was centered every pass, and from the idle pass every
            // 50 ms, past the delay the centering model is built for.
            bool centeringSlot = false;
            // #271 item 3 scratch, hoisted out of the loop (stackalloc in
            // a loop accumulates stack per iteration).
            Span<byte> atLeftBlock = stackalloc byte[11];
            Span<byte> atRightBlock = stackalloc byte[11];
            for (int i = 0; i < slotCount; i++)
            {
                var us = _instanceGuidBuffer[i];
                int padIndex = us.MapTo;
                if (padIndex < 0 || padIndex >= MaxPads) continue;
                if (centersItself && SettingsManager.SlotCreated[padIndex] && SettingsManager.SlotEnabled[padIndex])
                {
                    centeringSlot = true;
                    if (centeringPadSetting == null) centeringPadSetting = us.GetPadSetting();
                }

                // If a test rumble targets a specific device in this slot, skip others.
                Guid targetGuid = TestRumbleTargetGuid[padIndex];
                if (targetGuid != Guid.Empty && targetGuid != ud.InstanceGuid)
                    continue;

                var raw = VibrationStates[padIndex];
                if (raw == null) continue;

                // A game's force reaches the motor levels too, for pads that
                // have no force feedback. A Falcon plays the force itself, so
                // those levels neither shake nor kick its handle. Rumble that
                // joins below still does.
                if (forceOnHandle && (raw.HasDirectionalData || raw.HasConditionData))
                {
                    var force = CaptureDirectional(raw, ref _falconForceScratch);
                    force.LeftTriggerMotorSpeed = raw.LeftTriggerMotorSpeed;
                    force.RightTriggerMotorSpeed = raw.RightTriggerMotorSpeed;
                    raw = force;
                }

                // Haptics a game plays as audio on the slot's DualSense
                // persona join as rumble, unless this device plays the haptic
                // track itself (discussion #522, PersonaHapticRumble). They
                // count as the game's force, so constant force rests while
                // they play, and this device's gain, motor strengths and swap
                // apply to them below.
                if (_personaHapticScratch == null) _personaHapticScratch = new Vibration();
                raw = WithPersonaHaptics(padIndex, ud.InstanceGuid, raw, _personaHapticScratch, hapticNow);

                var devicePs = us.GetPadSetting();

                // Macro rumble layers on top of game force via max() so
                // user-driven feedback is always felt even mid-game-rumble.
                // Constant force then resolves over the merged result with
                // override-with-resume semantics: if game OR macro is
                // producing force this tick, the constant force stays
                // dormant; the moment both go silent it kicks back in.
                if (_macroRumbleScratch == null) _macroRumbleScratch = new Vibration();
                var withMacro = ResolveUserRumble(padIndex, devicePs, raw, _macroRumbleScratch,
                    devicePs?.SteeringAngleRumbleEnabled == "1" && SupportsSteeringAngleRumble(ud));

                if (_constantForceScratch == null) _constantForceScratch = new Vibration();
                var effective = ConstantForceEvaluator.Resolve(withMacro, devicePs, _constantForceScratch);
                // The user's constant force comes with such levels as well.
                if (forceOnHandle && ReferenceEquals(effective, _constantForceScratch))
                {
                    effective.LeftMotorSpeed = 0;
                    effective.RightMotorSpeed = 0;
                }

                // Constant-trigger-force evaluator: trigger-motor analogue
                // of ConstantForceEvaluator. When game/macro trigger
                // rumble is silent AND the Impulse Triggers group has
                // ConstantTriggerForce enabled, fills the trigger fields
                // with the user-set values. Same override-with-resume
                // semantics. Composes onto the main-motor result.
                if (_constantTriggerForceScratch == null) _constantTriggerForceScratch = new Vibration();
                effective = ConstantTriggerForceEvaluator.Resolve(effective, devicePs, _constantTriggerForceScratch);

                ScaleRumbleForDevice(effective.LeftMotorSpeed, effective.RightMotorSpeed,
                    devicePs, out ushort scaledL, out ushort scaledR);

                // Trigger rumble routing (#102): route the slot's post-gain
                // main-motor amplitude into the trigger channel when the
                // per-trigger activator is engaged. Computed from the pre-redirect
                // main motor; Redirect then silences the main motor(s) the route
                // drew from on this physical write.
                ApplyTriggerRouting(padIndex, ud.InstanceGuid, scaledL, scaledR,
                    out ushort routedLT, out ushort routedRT,
                    out bool zeroMainL, out bool zeroMainR);
                if (zeroMainL) scaledL = 0;
                if (zeroMainR) scaledR = 0;

                if (scaledL > combinedL) combinedL = scaledL;
                if (scaledR > combinedR) combinedR = scaledR;

                // Impulse triggers: parallel max-combine. Pulls from
                // `effective` (post-constant-trigger-force resolution)
                // so the user-set static trigger pressure layers in.
                ScaleTriggerRumbleForDevice(effective.LeftTriggerMotorSpeed, effective.RightTriggerMotorSpeed,
                    devicePs, out ushort scaledLT, out ushort scaledRT);

                if (scaledLT > combinedLT) combinedLT = scaledLT;
                if (scaledRT > combinedRT) combinedRT = scaledRT;

                // #102 routed contribution layers onto the impulse output via max().
                if (routedLT > combinedLT) combinedLT = routedLT;
                if (routedRT > combinedRT) combinedRT = routedRT;

                // Steering at-lock trigger-vibration pulse (#94 ch.2) for Xbox-style
                // impulse triggers. DualSense routes this through the AT-vibration block in
                // UserEffectsDispatcher (which returns early for Sony pads above); this is
                // the impulse-trigger equivalent, layered onto the slot's trigger output
                // via max(). Injected raw (the pulse already carries its own strength) so
                // the cue is felt at a consistent level rather than scaled by the
                // per-device impulse gain meant for game rumble.
                float steerTrigVib = GetSteeringTrigVib(padIndex);
                if (steerTrigVib > 0f)
                {
                    ushort stv = (ushort)System.Math.Clamp((int)System.Math.Round(steerTrigVib * 65535f), 0, 65535);
                    if (stv > combinedLT) combinedLT = stv;
                    if (stv > combinedRT) combinedRT = stv;
                }

                // #271 item 3: selective adaptive-trigger translation. A
                // game driving this slot's virtual DualSense latches
                // 11-byte trigger programs (UserEffectsDispatcher's
                // external-subsystem mirror); when THIS physical device
                // carries impulse-trigger motors, the vibration-class
                // programs render on them. Resistance-class programs
                // translate to NOTHING, deliberately: a position-dependent
                // resistance has no impulse equivalent. Position-honest via
                // the slot's output trigger axes, scaled through the same
                // per-device impulse chain as game trigger rumble, then
                // max-combined like every other trigger source.
                if (ud.Device != null && ud.Device.HasRumbleTriggers
                    && devicePs != null && devicePs.AtVibrationToImpulseEnabled == "1"
                    && UserEffectsDispatcher.TryGetInboundTriggerEffects(padIndex, atLeftBlock, atRightBlock))
                {
                    var outState = CombinedOutputStates[padIndex];
                    long atNowMs = Environment.TickCount64;
                    // SCALE to the translator's domain, never clamp. Gamepad
                    // triggers are 0..65535 and Evaluate documents 0..255,
                    // deriving both the zone index (pos * 10 / 256) and the
                    // startPos gate from it. A Min() clamp pinned every pull
                    // above 255/65535 (0.4% travel) at zone 9, so start
                    // positions always passed and zone-limited Vibration
                    // programs rendered at the wrong strength.
                    ushort rawAtL = AtToImpulseTranslator.Evaluate(
                        atLeftBlock, (byte)(outState.LeftTrigger >> 8), atNowMs);
                    ushort rawAtR = AtToImpulseTranslator.Evaluate(
                        atRightBlock, (byte)(outState.RightTrigger >> 8), atNowMs);
                    if (rawAtL != 0 || rawAtR != 0)
                    {
                        ScaleTriggerRumbleForDevice(rawAtL, rawAtR, devicePs,
                            out ushort atLT, out ushort atRT);
                        if (atLT > combinedLT) combinedLT = atLT;
                        if (atRT > combinedRT) combinedRT = atRT;
                    }
                }

                // COPY, never alias. `effective` is usually one of the
                // shared per-tick scratches (ConstantForceEvaluator fills
                // its scratch, sets HasDirectionalData, and returns that
                // same object), and the NEXT slot's Resolve overwrites it
                // in place. Holding the reference made the copy-out below
                // emit the LAST resolving slot's force while both the
                // == null guard here and the comment there promise the
                // FIRST, so two slots each running a constant force sent
                // an order-dependent direction to the wheel.
                if (directionalSource == null
                    && (effective.HasDirectionalData || effective.HasConditionData))
                {
                    directionalSource = CaptureDirectional(effective, ref _directionalCaptureScratch);
                    // The gain belongs with the force. Reading it from the
                    // first device PROCESSED rather than the first device with
                    // a force meant a slot whose second device produced the
                    // effect had it scaled by the first device's setting.
                    directionalPadSetting = devicePs;
                }

                if (firstPadSetting == null)
                    firstPadSetting = devicePs;
            }

            if (ud.Device is ProgramDevice programFx && programFx.Shape.TriggerEffects)
                PassTriggerEffects(programFx, _instanceGuidBuffer, slotCount, atLeftBlock, atRightBlock);

            if (firstPadSetting == null)
            {
                // No slot gave a force this pass. A Falcon's haptic thread
                // would play its last one on, so it loses the game's force
                // and keeps its feel (#521).
                if (isFalcon) SilenceFalconGame(ud, falcon);
                // A wheel that centers itself goes on with no game force.
                if (centeringPadSetting == null) return;
                firstPadSetting = centeringPadSetting;
            }

            // Write combined vibration to a scratch Vibration and apply.
            if (_combinedVibration == null) _combinedVibration = new Vibration();
            _combinedVibration.LeftMotorSpeed = combinedL;
            _combinedVibration.RightMotorSpeed = combinedR;
            _combinedVibration.LeftTriggerMotorSpeed = combinedLT;
            _combinedVibration.RightTriggerMotorSpeed = combinedRT;
            // One instance serves every device, so the last wheel's centering goes.
            _combinedVibration.CenteringActive = false;
            _combinedVibration.Centering = default;

            // Copy directional/condition FFB data from the first slot that has it.
            // Without this, HasDirectionalData is always false and the haptic path
            // in SetDeviceForces is never reached (all FFB falls through to scalar rumble).
            if (directionalSource != null)
            {
                _combinedVibration.HasDirectionalData = directionalSource.HasDirectionalData;
                _combinedVibration.EffectType = directionalSource.EffectType;
                _combinedVibration.SignedMagnitude = directionalSource.SignedMagnitude;
                _combinedVibration.Direction = directionalSource.Direction;
                _combinedVibration.Period = directionalSource.Period;
                _combinedVibration.WavePlacement = directionalSource.WavePlacement;
                _combinedVibration.DeviceGain = directionalSource.DeviceGain;
                _combinedVibration.HasConditionData = directionalSource.HasConditionData;
                _combinedVibration.ConditionAxisCount = directionalSource.ConditionAxisCount;
                _combinedVibration.ConditionAxes = directionalSource.ConditionAxes;
                _combinedVibration.Beside = directionalSource.Beside;
            }
            else
            {
                // Clear stale directional data from previous frame. The whole
                // payload goes, not just the two flags: this object is one
                // instance reused for every device on every tick, and the
                // wheel rumble read multiplies by DeviceGain with no flag to
                // gate on, so a previous effect's gain of 128 silently halved
                // the NEXT device's buzz until something else overwrote it.
                // Neutral is 255, which is both the field's own default and
                // what the constant-force evaluator writes.
                _combinedVibration.HasDirectionalData = false;
                _combinedVibration.HasConditionData = false;
                _combinedVibration.DeviceGain = 255;
                _combinedVibration.EffectType = 0;
                _combinedVibration.SignedMagnitude = 0;
                _combinedVibration.Direction = 0;
                _combinedVibration.Period = 0;
                _combinedVibration.WavePlacement = default;
                _combinedVibration.ConditionAxisCount = 0;
                _combinedVibration.Beside = default;
            }

            // A Falcon (#521) takes the first slot's settings and the whole
            // combined force, Trigger Rumble Fold applied as on every direct
            // writer. Its haptic thread renders it, so nothing is written here.
            if (isFalcon)
            {
                HandFalconForce(ud, falcon, firstPadSetting, _combinedVibration, combinedL, combinedR, combinedLT, combinedRT);
                return;
            }

            // Reverse output relay (#138): a "peer://" device lives on another PC.
            // Every config-baked value (post gain / audio-rumble / macro / constant
            // force, plus directional / condition data) is now in _combinedVibration.
            // Ship it to the owner for non-Sony, non-vendor-wheel devices — Xbox impulse
            // pads, generic gamepads, FFB sticks, and Fanatec pedals. Vendor wheels fall
            // through to their branch below, which ships the semantic wheel frame.
            if (RemoteLinkOutputRouter.IsPeerPath(ud.DevicePath)
                && !(isVendorFfb && !isFanatecPedal))
            {
                // A Novint Falcon on the other PC (#521) takes this slot's
                // Falcon settings with the force, Overall among them, which
                // its force model applies to the effect itself.
                bool peerFalcon = ud.Device?.GetInputDeviceType() == InputDeviceType.NovintFalcon;
                // Bake the consumer's Overall Strength into the directional/condition fields
                // before shipping: the owner replays with ForceOverall=100, and unlike the
                // scalar motors (already pre-scaled above) these are copied raw, so the slider
                // would otherwise be lost. DeviceGain stays raw, and the owner applies it once.
                // Scale a COPY of the condition axes so the shared source state isn't mutated (#138 F30).
                if (!peerFalcon && (_combinedVibration.HasDirectionalData || _combinedVibration.HasConditionData))
                {
                    int og = int.TryParse((directionalPadSetting ?? firstPadSetting)?.ForceOverall, out int fg) ? System.Math.Clamp(fg, 0, 100) : 100;
                    if (og != 100)
                    {
                        double s = og / 100.0;
                        short Share(short force) => (short)System.Math.Clamp(force * s, -10000, 10000);
                        WavePlacement ShareOf(WavePlacement wave) => wave with { Offset = Share(wave.Offset) };
                        _combinedVibration.SignedMagnitude = Share(_combinedVibration.SignedMagnitude);
                        _combinedVibration.WavePlacement = ShareOf(_combinedVibration.WavePlacement);
                        var beside = _combinedVibration.Beside.Force;
                        _combinedVibration.Beside = _combinedVibration.Beside with
                        {
                            Force = beside with { SignedMagnitude = Share(beside.SignedMagnitude), WavePlacement = ShareOf(beside.WavePlacement) },
                        };
                        var axes = _combinedVibration.ConditionAxes;
                        if (_combinedVibration.HasConditionData && axes != null && _combinedVibration.ConditionAxisCount > 0)
                        {
                            var scaled = (ConditionAxisData[])axes.Clone();
                            for (int ci = 0; ci < scaled.Length; ci++)
                            {
                                scaled[ci].PositiveCoefficient = (short)System.Math.Clamp(scaled[ci].PositiveCoefficient * s, -10000, 10000);
                                scaled[ci].NegativeCoefficient = (short)System.Math.Clamp(scaled[ci].NegativeCoefficient * s, -10000, 10000);
                                // A limit of 0 is none to the writers, so a small one is rounded up.
                                scaled[ci].PositiveSaturation = (uint)System.Math.Ceiling(scaled[ci].PositiveSaturation * s);
                                scaled[ci].NegativeSaturation = (uint)System.Math.Ceiling(scaled[ci].NegativeSaturation * s);
                            }
                            _combinedVibration.ConditionAxes = scaled;
                        }
                    }
                }
                // Trigger Rumble Fold is this PC's setting, and the owner replays
                // the frame with a neutral one, so a device without trigger
                // motors gets the fold here or not at all, as SetDeviceForces
                // and the direct writers below apply it.
                if (ud.Device?.HasRumbleTriggers != true)
                {
                    ushort foldL = _combinedVibration.LeftMotorSpeed, foldR = _combinedVibration.RightMotorSpeed;
                    ForceFeedbackState.FoldTriggersForDirectWriter(firstPadSetting,
                        _combinedVibration.LeftTriggerMotorSpeed, _combinedVibration.RightTriggerMotorSpeed,
                        ref foldL, ref foldR);
                    _combinedVibration.LeftMotorSpeed = foldL;
                    _combinedVibration.RightMotorSpeed = foldR;
                }
                RemoteLinkOutputRouter.ShipVibration(ud.DevicePath, _combinedVibration,
                    peerFalcon ? PadForge.Common.Input.Falcon.FalconSettings.ToWire(firstPadSetting) : null);
                return;
            }

            // Skip a contested write instead of waiting for another output writer.
            if (!System.Threading.Monitor.TryEnter(ud.OutputSync)) return;
            try
            {
            // Again under the gate the crash sweep takes (#469), so a pass that
            // cleared the check above before the sweep writes nothing after it.
            if (OutputsQuiesced) return;
            // Sole-writer guard (#138): this LOCAL device is also shared out and a remote
            // game is actively driving it (a relayed frame holds the output lease). Skip
            // the owner's local write so the inbound relay is the sole hardware writer.
            // One guard covers every class below — Xbox impulse, generic SDL rumble,
            // vendor FFB, and wheels. Lapses ~3 s after the remote falls quiet.
            if (RemoteLinkOutputRouter.IsClaimedByPeer(ud.DevicePath)) return;
            // Every write below is local: the last writer is no longer the peer.
            RemoteLinkOutputRouter.NoteLocalWrite(ud.DevicePath);

            // A Flydigi Apex pad whose session is up (#586): the session
            // writes the rumble beside the trigger effects, so one writer
            // paces every packet to the pad (an Apex 4 wants its writes 25
            // ms apart, an Apex 5 on its receiver wants rumble 30 ms after a
            // trigger write). SDL's rumble call is not made for it then. An
            // Apex 6 Pro's session takes the rumble only while its stream
            // runs, where the pad's own rumble is off. The trigger levels are
            // not folded into the grips: the dispatcher's Flydigi lane plays
            // them on the triggers. On the pass the writer changes, SDL lets
            // go of the level it held, and when the pad refused that, again
            // after a pause.
            if (PadForge.Common.Input.Flydigi.FlydigiApexService.IsCandidate(ud.VendorId, ud.ProdId))
            {
                bool sessionRumbles = PadForge.Common.Input.Flydigi.FlydigiApexService.TakeRumble(
                    ud, (byte)(combinedL >> 8), (byte)(combinedR >> 8), out bool changedHands);
                if (sessionRumbles && ud.Device != null
                    && (changedHands || ud.ForceFeedbackState.IsActive && !StopRests(ud.InstanceGuid, hapticNow))
                    && !ud.ForceFeedbackState.StopDeviceForces(ud.Device))
                    _stopRefusedAt[ud.InstanceGuid] = hapticNow;
                if (sessionRumbles) return;
            }

            if (isXboxImpulse)
            {
                // Xbox One+ sole-writer path. PadForge writes the HID
                // output report (9-byte BT or 13-byte GIP) directly to
                // the physical controller. SDL_RumbleGamepad /
                // SDL_RumbleGamepadTriggers are NOT called for these
                // devices. Change-detection on ForceFeedbackState avoids
                // CreateFile + WriteFile churn at polling cadence.
                if (ud.ForceFeedbackState.TryRecordXboxImpulseSnapshot(
                        combinedL, combinedR, combinedLT, combinedRT))
                {
                    // Keep a refused write eligible for retry. The snapshot is
                    // taken before the write, so latching it on a failure left
                    // the motors on their last accepted value with every later
                    // identical frame reporting unchanged.
                    if (!XboxImpulseHidWriter.Write(
                            ud, combinedL, combinedR, combinedLT, combinedRT))
                        ud.ForceFeedbackState.MarkDirectWriteFailed();
                }
                return;
            }

            if (isPadixConverter)
            {
                // Padix PSX/USB converter sole-writer path (#440). The 9-byte
                // motor report goes straight to the converter's HID interface,
                // and SetDeviceForces (SDL, and through it Buffalo's DirectInput
                // effect plug-in when installed) is never reached. Change
                // detection keeps the write off the polling cadence.
                // Trigger Rumble Fold, as SDL's path applies it: the converter
                // has no trigger motors.
                ushort padixL = combinedL, padixR = combinedR;
                ForceFeedbackState.FoldTriggersForDirectWriter(firstPadSetting, combinedLT, combinedRT, ref padixL, ref padixR);
                if (ud.ForceFeedbackState.TryRecordMotorSnapshot(padixL, padixR))
                {
                    // Same rule as the impulse path above: the snapshot records
                    // intent, not delivery, so a refused write must re-arm or
                    // the identical next frame never retries.
                    if (!PadixConverterRawHidWriter.Write(ud.DevicePath, padixL, padixR))
                        ud.ForceFeedbackState.MarkDirectWriteFailed();
                }
                return;
            }

            if (isBlissBox)
            {
                // Bliss-Box sole-writer path (#469). The port's worker sends
                // the levels as the controller in the port takes them, each on
                // its own motor or the stronger on command 4 alone, and holds a
                // running motor on itself (BlissBoxSession.WriteMotors), so
                // only a change comes through here. A path no port serves yet
                // refuses, and the snapshot re-arms for the next frame.
                ushort blissL = combinedL, blissR = combinedR;
                ForceFeedbackState.FoldTriggersForDirectWriter(firstPadSetting, combinedLT, combinedRT, ref blissL, ref blissR);
                if (ud.ForceFeedbackState.TryRecordMotorSnapshot(blissL, blissR))
                {
                    if (!BlissBoxRuntime.SetRumble(ud.DevicePath, blissL, blissR))
                        ud.ForceFeedbackState.MarkDirectWriteFailed();
                }
                return;
            }

            if (isPeripheralHaptic)
            {
                // Haptic mice, keyboards and the Razer Sensa row (#494), the
                // Bliss-Box shape: the level is recorded here and a backend
                // worker plays it, a HID++ waveform train, the GameSense
                // tactile handler or the Interhaptics engine. Trigger Rumble
                // Fold applies as on SDL's path, since none of them has
                // trigger motors. An engine silence edge (stop, focus suspend,
                // the crash quiesce) zeroed the level without this pass, so
                // the level a game still asks for is owed again. The level is
                // kept whether or not the path is up, so nothing needs sending
                // twice.
                ushort hapticL = combinedL, hapticR = combinedR;
                ForceFeedbackState.FoldTriggersForDirectWriter(firstPadSetting, combinedLT, combinedRT, ref hapticL, ref hapticR);
                if (PadForge.Common.Input.Peripherals.PeripheralOutputs.ConsumeResend(ud.InstanceGuid))
                    ud.ForceFeedbackState.MarkDirectWriteFailed();
                if (ud.ForceFeedbackState.TryRecordMotorSnapshot(hapticL, hapticR))
                    PadForge.Common.Input.Peripherals.PeripheralOutputs.SetMotors(ud.InstanceGuid, hapticL, hapticR);
                return;
            }

            // Native vendor FFB dispatch. Wheels: project the directional force
            // onto the steering axis (shared ForceFeedbackState helper — same math
            // as the SDL single-axis haptic path) and send a constant force.
            // Fanatec pedals: map the combined L/R motors to the pedal rumble
            // motors. ud.DevicePath is the openable HID interface path.
            if (isVendorFfb)
            {
                // Memoized parse (Step 3's capped invariant cache): these
                // strings change only on user edit but parsed per wheel
                // per poll tick.
                int overallGain = System.Math.Clamp(
                    TryParseIntStatic((directionalPadSetting ?? firstPadSetting)?.ForceOverall, 100), 0, 100);
                if (isFanatecPedal)
                {
                    byte brake    = (byte)(combinedL >> 8); // XInput left  -> brake
                    byte throttle = (byte)(combinedR >> 8); // XInput right -> throttle
                    // Pedals hold a level until the next report, as a wheel holds
                    // its force (hid-ftec.c, ftec_set_rumble writes one once). So
                    // it is written when it changes, and noted, for its stop when
                    // no slot has the pedals or the engine stops.
                    if (string.IsNullOrEmpty(ud.DevicePath)) return;
                    var level = WheelFfbSig.Pedals(throttle, brake);
                    bool known = _appliedWheelFfb.TryGetValue(ud.DevicePath, out var held);
                    if (known && (held.Equals(level)
                        || held.Equals(WheelFfbSig.Unknown) && WheelRests(ud.DevicePath, hapticNow))) return;
                    if (FanatecRawHidWriter.WritePedalRumble(ud.DevicePath, throttle, brake)) _appliedWheelFfb[ud.DevicePath] = level;
                    else WheelRefused(ud.DevicePath, hapticNow);
                }
                else // a wheel — Logitech / Fanatec / Thrustmaster
                {
                    // A wheel's force reports make this a force write in a
                    // problem recording (#600).
                    Recording.RecordingCapture.Active?.CallIs(PadForge.Engine.Recording.RecordingCodec.CallKind.Force);
                    var cv = _combinedVibration;
                    // A game's spring / damper / friction, and beside it a constant
                    // force from the projected steering level. The wheel plays both.
                    bool hasCond = cv.HasConditionData && cv.ConditionAxisCount > 0 && cv.ConditionAxes != null;
                    var ca = hasCond ? cv.ConditionAxes[0] : default; // axis 0 = steering
                    uint condType = hasCond ? cv.Beside.ConditionType : 0;
                    ConditionSet conditions = hasCond ? cv.Beside.Conditions : default;
                    var fv = hasCond ? ForceBesideCondition(cv) : cv;
                    bool peerWheel = RemoteLinkOutputRouter.IsPeerPath(ud.DevicePath);
                    // A Logitech and a Fanatec wheel run no wave themselves, so they
                    // are sent its levels, and no level holds up the pass
                    // (WheelCenteringWriter.StartForce). The pass waits for a
                    // Thrustmaster to take a rumble's, and a frame to another PC has
                    // the wave with it (OutputEffectCodec.WheelFrame.Wave).
                    int levelMs = isThrustmasterWheel || peerWheel ? ForceFeedbackState.HeldLevelMs : ForceFeedbackState.WaveLevelMs;
                    short level = ForceFeedbackState.ComputeWheelSteeringLevel(fv, overallGain, levelMs);
                    // Condition coefficients + clip scale by device gain too, matching the
                    // constant-force helper (ComputeWheelSteeringLevel) and the SDL path.
                    int condGain = overallGain * cv.DeviceGain / 255;
                    // XInput/Xbox targets send rumble (two motor magnitudes, no
                    // direction). A wheel has no rumble motor, so translate rumble into
                    // an oscillating constant force on the steering axis (a buzz),
                    // mirroring the Sine haptic strategy joysticks get in SetHapticForces.
                    // A game that plays a force plays no rumble, also while the
                    // force's part on the steering axis is 0: from the front, and
                    // at a wave's turn from one side to the other. The motor
                    // levels are the force's own there.
                    // ForceOverall is NOT passed again here. The motors in cv
                    // were already scaled by it (the per-device rumble scale
                    // applies leftGain, rightGain and overallGain), and this
                    // helper applies it a second time, so the setting was
                    // squared: 50 percent produced a 25 percent buzz. The
                    // directional twin below is unaffected, because it reads
                    // the signed magnitude, which the rumble scale never
                    // touches, so its gain is the first and only application.
                    // A setting of zero still silences, since the scale
                    // already zeroed the motors.
                    short wheelForce = fv.HasDirectionalData ? level : ForceFeedbackState.ComputeWheelRumbleLevel(fv, 100, levelMs);
                    // Auto-center strength (Wheel group slider). Fanatec has no firmware
                    // autocenter and ftec_set_range's f5 disables its stock spring, so
                    // Fanatec centering is a per-frame software spring (slot 1); Logitech
                    // and Thrustmaster use their firmware spring in the one-shot below.
                    int desAc = System.Math.Clamp(TryParseIntStatic(firstPadSetting.AutoCenterStrength, 0), 0, 100);
                    int acMag = desAc * 0xffff / 100; // 0..100% -> 0..0xffff

                    // Vehicle mode's centering, or a Release Test (#588). The
                    // range it works in is the one PadForge sends the wheel, held
                    // to the model's own, or the Wheel Range setting where the
                    // range is left to the wheel.
                    bool sendsRange = WheelRangeLimits.SendsRange(firstPadSetting);
                    int centeringRange = 0;
                    if (sendsRange)
                    {
                        centeringRange = System.Math.Clamp(TryParseIntStatic(firstPadSetting.RotationRange, 900), 40, 2520);
                        var limits = WheelRangeLimits.For(ud.VendorId, ud.ProdId);
                        if (limits.HasValue) centeringRange = System.Math.Clamp(centeringRange, limits.Value.Min, limits.Value.Max);
                    }
                    var centeringFrame = StepWheelCentering(ud, firstPadSetting, centeringSlot && !IsIdle, centeringRange,
                        WheelCenteringWriter.EffectsBeside(ud.VendorId, ud.ProdId, condType, conditions),
                        WheelCenteringWriter.DamperSteps(ud.VendorId, ud.ProdId), out bool vehicleCentering, out bool wheelTest);
                    if (wheelTest)
                    {
                        // The test owns the wheel while it measures: no game's
                        // force pushes it, and the test's level is the force.
                        hasCond = false;
                        condType = 0;
                        conditions = default;
                        wheelForce = 0;
                    }
                    // The wheel's own centering spring would add to the car's, so
                    // it rests while Vehicle mode centers or a test measures.
                    if (vehicleCentering || wheelTest)
                    {
                        desAc = 0;
                        acMag = 0;
                    }
                    short gameForce = wheelForce;
                    WheelWave wave = wheelTest || isThrustmasterWheel ? default : ForceFeedbackState.WheelWaveOf(fv, overallGain);
                    bool swings = wave.Peak != 0;
                    wheelForce = swings ? WheelCenteringWriter.WaveForce(ud.VendorId, ud.ProdId, gameForce, centeringFrame.Level)
                        : WheelCenteringWriter.MergedForce(ud.VendorId, ud.ProdId, gameForce, centeringFrame.Level);
                    // A peer's frame names one effect, the condition while one plays, so
                    // the waveform beside it goes there as its level.
                    bool gamePeriodic = !wheelTest && isThrustmasterWheel && !(hasCond && peerWheel) && fv.HasDirectionalData && fv.Period > 0
                        && ForceFeedbackState.IsPeriodicEffect(fv.EffectType);

                    // Skip the HID write when the force/condition is identical to last poll.
                    // The wheel holds it, so re-sending is pure per-poll churn (the 1000->500 Hz
                    // drop with a wheel connected). Active FFB changes the signature each tick
                    // and still writes; only a steady force (idle, held spring) is throttled.
                    // The force is compared as it goes on the wire: a wheel that keeps eight
                    // bits of it takes the same report for 256 levels in a row. A waveform that
                    // the wheel runs itself is told by its peak, period, phase and offset, so its level
                    // of the moment counts for nothing (t300rs_update_periodic compares the same).
                    int periodicPeak = gamePeriodic ? ForceFeedbackState.ComputeWheelSteeringPeak(fv, overallGain) : 0;
                    var periodicPlacement = gamePeriodic
                        ? new WavePlacement(fv.WavePlacement.Phase, 0, ForceFeedbackState.ComputeWheelSteeringOffset(fv, overallGain)) : default;
                    var ffbSig = new WheelFfbSig(hasCond, fv.HasDirectionalData,
                        WheelCenteringWriter.WireForce(ud.VendorId, ud.ProdId, gamePeriodic ? (short)0 : wheelForce), periodicPeak, acMag,
                        (int)fv.EffectType, (int)fv.Period, periodicPlacement, (int)condType, conditions,
                        hasCond ? (int)ca.PositiveCoefficient : 0, hasCond ? (int)ca.NegativeCoefficient : 0,
                        hasCond ? (int)ca.Offset : 0, hasCond ? (int)ca.DeadBand : 0,
                        hasCond ? (int)ca.PositiveSaturation : 0, hasCond ? (int)ca.NegativeSaturation : 0, condGain);

                    // Reverse output relay (#138): a "peer://" wheel lives on another PC.
                    // Ship the semantic steering frame (force/condition/periodic + range +
                    // RPM LEDs) and let the owner re-encode for ITS wheel's vendor/PID; the
                    // vendor writers' stateful upload/play caches must stay on the owner.
                    if (peerWheel)
                    {
                        int peerRange = System.Math.Clamp(
                            TryParseIntStatic(firstPadSetting.RotationRange, 900), 40, 2520);
                        bool ledsOn = firstPadSetting.WheelRpmLeds == "1";
                        int ledMask = 0;
                        if (ledsOn)
                        {
                            TelemetryHub.RequestActive();
                            if (TelemetryHub.TryGetCurrent(out var ptel))
                            {
                                bool blinkOn = (Environment.TickCount / 60) % 2 == 0;
                                float frac = ptel.RpmFraction;
                                ledMask = isLogitechWheel ? RpmLedMap.Logitech(frac, blinkOn)
                                    : isFanatecWheel ? RpmLedMap.Fanatec(frac, blinkOn)
                                    : RpmLedMap.Thrustmaster(frac, blinkOn);
                            }
                        }
                        // Levels the wheel takes for one force are one frame to the
                        // other PC. Beside a centering force they are not, since the
                        // two are added there.
                        if (centeringFrame.Level == 0) gameForce = WheelCenteringWriter.StepOf(ud.VendorId, ud.ProdId, gameForce);
                        // The owner adds the centering force to the game's with its own
                        // writers, so the two ride apart (#588).
                        RemoteLinkOutputRouter.ShipWheel(ud.DevicePath,
                            hasCond, fv.HasDirectionalData && !wheelTest, periodicPeak != 0 ? (short)0 : gameForce, (short)periodicPeak, acMag,
                            hasCond ? condType : fv.EffectType, (int)fv.Period,
                            hasCond ? ca.PositiveCoefficient : (short)0, hasCond ? ca.NegativeCoefficient : (short)0,
                            hasCond ? ca.Offset : (short)0, hasCond ? (int)ca.DeadBand : 0,
                            hasCond ? (int)ca.PositiveSaturation : 0, hasCond ? (int)ca.NegativeSaturation : 0, condGain,
                            (ushort)peerRange, (ushort)ledMask, ledsOn,
                            rangeLeftToWheel: !WheelRangeLimits.SendsRange(firstPadSetting), forceBeside: hasCond,
                            placement: periodicPeak != 0 ? periodicPlacement : default,
                            centering: PadForge.Engine.RemoteLink.OutputEffectCodec.CenteringTail.From(centeringFrame), wave: wave);
                        // Recorded, so a slot that lets the wheel go and an engine
                        // that stops send it the stop frame (StopNativeWheel).
                        _appliedWheelFfb[ud.DevicePath] = ffbSig;
                        return;
                    }

                    bool knownFfb = _appliedWheelFfb.TryGetValue(ud.DevicePath, out var prevFfb);
                    // A wheel that refused a report gets nothing for a pause, and
                    // its whole state after it (WheelRefused).
                    if (knownFfb && prevFfb.Equals(WheelFfbSig.Unknown) && WheelRests(ud.DevicePath, hapticNow)) return;
                    // A level that was sent without a wait and did not arrive is
                    // followed by one that is waited for.
                    if (knownFfb && prevFfb.Started && RawHidOutput.StartFailed(ud.DevicePath)) prevFfb = prevFfb.WithoutForce();
                    bool taken = true;
                    if (knownFfb && prevFfb.Equals(ffbSig))
                    {
                        // Unchanged — the wheel already holds this force; skip the HID write.
                        ffbSig = prevFfb;
                    }
                    else if (swings && knownFfb && prevFfb.GoesOnWith(ffbSig))
                    {
                        // The next level of a wave the wheel is in the midst of. While
                        // the one before it is still on its way this one is left out,
                        // and the next pass sends its own.
                        var start = WheelCenteringWriter.StartForce(ud.DevicePath, ud.VendorId, ud.ProdId, wheelForce);
                        taken = start != RawHidOutput.Started.Refused;
                        ffbSig = start == RawHidOutput.Started.Busy ? prevFfb : ffbSig.AsStarted();
                    }
                    else if (isFanatecWheel)
                    {
                        // The game's condition and the constant force play at once, each
                        // in its own slot (WriteFanatecGameForce).
                        taken = WheelCenteringWriter.WriteFanatecGameForce(ud.DevicePath, ud.ProdId, hasCond, condType,
                            ca.PositiveCoefficient, ca.NegativeCoefficient, ca.Offset,
                            (int)ca.DeadBand, (int)ca.PositiveSaturation, (int)ca.NegativeSaturation, condGain,
                            wheelForce, acMag, forceChanged: !knownFfb || !prevFfb.HasCond || prevFfb.Force != ffbSig.Force);
                    }
                    else // Logitech or Thrustmaster wheel
                    {
                        // T300 firmware runs a waveform onboard (higher fidelity than
                        // host sampling). It takes the un-sampled steering peak as the
                        // amplitude, not the sampled level, which crosses zero mid-waveform.
                        // The writer's longest period is the wheel's, 65535 ms.
                        // Beside a condition effect the force goes out when it changed, so
                        // neither of the two sends the other again.
                        taken = WheelCenteringWriter.WriteGameForce(ud.DevicePath, ud.VendorId, ud.ProdId, conditions, condGain,
                            wheelForce, gamePeriodic ? fv.EffectType : 0, periodicPeak, (int)System.Math.Min(fv.Period, ushort.MaxValue),
                            forceChanged: !knownFfb || !(hasCond || prevFfb.HasCond) || !prevFfb.SameForce(ffbSig), periodicPlacement);
                    }
                    // The wheel holds the force only once it took the report.
                    if (!taken)
                    {
                        WheelRefused(ud.DevicePath, hapticNow);
                        return;
                    }
                    _appliedWheelFfb[ud.DevicePath] = ffbSig;

                    // Wheel settings (rotation range and auto-center). One-shot,
                    // re-sent only when the persisted value changes. A range
                    // left to the wheel (#512) is never sent, and 0 stands for
                    // it here so turning the range back on sends it again.
                    bool sendRange = sendsRange;
                    int desRange = sendRange ? System.Math.Clamp(TryParseIntStatic(firstPadSetting.RotationRange, 900), 40, 2520) : 0; // per-wheel max enforced in each writer's WriteRange
                    if (!_appliedWheelSettings.TryGetValue(ud.DevicePath, out var prevWs) || prevWs.range != desRange || prevWs.ac != desAc)
                    {
                        bool applied;
                        if (isLogitechWheel)
                        {
                            applied  = !sendRange || LogitechRawHidWriter.WriteRange(ud.DevicePath, desRange, ud.ProdId);
                            applied &= LogitechRawHidWriter.WriteAutocenter(ud.DevicePath, acMag, LogitechRawHidWriter.IsMomo(ud.ProdId));
                        }
                        else if (isFanatecWheel)
                        {
                            // f5 in the range sequence disables the firmware centering spring,
                            // so a base whose range is left to it keeps its own centering too.
                            applied  = !sendRange || FanatecRawHidWriter.WriteRange(ud.DevicePath, desRange, ud.ProdId);
                            applied &= FanatecRawHidWriter.WriteAutocenter(ud.DevicePath, acMag);          // software centering spring replaces it (slot 1); disables at 0
                            WheelCenteringWriter.SpringSlotWritten(ud.DevicePath);
                            // A game's spring had the slot: it goes back in. The pass skips
                            // an unchanged frame, so the next one would not write it.
                            if (hasCond)
                                applied &= WheelCenteringWriter.WriteFanatecGameForce(ud.DevicePath, ud.ProdId, true, condType,
                                    ca.PositiveCoefficient, ca.NegativeCoefficient, ca.Offset,
                                    (int)ca.DeadBand, (int)ca.PositiveSaturation, (int)ca.NegativeSaturation, condGain,
                                    wheelForce, acMag, forceChanged: false);
                        }
                        else
                        {
                            applied  = !sendRange || ThrustmasterRawHidWriter.WriteRange(ud.DevicePath, desRange, ud.ProdId);
                            applied &= ThrustmasterRawHidWriter.WriteAutocenter(ud.DevicePath, acMag);
                        }
                        // Cache only once the wheel actually accepted the settings.
                        // Latching on a failed write (device not ready on the first
                        // dispatch frame) would never re-send the auto-center disable,
                        // leaving the wheel at its firmware-default centering spring.
                        if (applied) _appliedWheelSettings[ud.DevicePath] = (desRange, desAc);
                        // A peer that drives this wheel later sends its own settings again.
                        RemoteLinkOutputRouter.NoteLocalWheelSettings(ud.DevicePath);
                        if (!applied)
                        {
                            WheelRefused(ud.DevicePath, hapticNow);
                            return;
                        }
                    }

                    // Centering's own effects (#588): the spring, the damper and the
                    // friction the wheel runs itself, written when they change. An
                    // empty frame, Spring mode's, lets go of what the wheel holds. It
                    // comes after the settings above, whose auto-center is a spring in
                    // a Fanatec base's spring slot: turned off there, Vehicle mode's
                    // spring goes in after it, and left on, the slot stays its own.
                    bool centered = WheelCenteringWriter.Apply(ud.DevicePath, ud.VendorId, ud.ProdId, centeringFrame,
                        condType, autoCenterSpring: isFanatecWheel && acMag > 0, conditions);
                    if (!centered)
                    {
                        WheelRefused(ud.DevicePath, hapticNow);
                        return;
                    }

                    // RPM / shift LEDs from the running game's telemetry (Logitech
                    // 5-LED, Fanatec 9-LED rim, Thrustmaster 15-LED rim). Demand-
                    // driven: requesting telemetry starts the hub; it stops itself
                    // when no wheel asks. Re-sent only when the bitmask changes — the
                    // redline blink flips the mask, so it animates without per-tick
                    // HID churn. No telemetry (game closed / not racing) resolves to
                    // mask 0, so the strip clears instead of freezing on last frame.
                    if (firstPadSetting.WheelRpmLeds == "1" && (isLogitechWheel || isFanatecWheel || isThrustmasterWheel))
                    {
                        TelemetryHub.RequestActive();
                        int mask = 0;
                        if (TelemetryHub.TryGetCurrent(out var tel))
                        {
                            bool blinkOn = (Environment.TickCount / 60) % 2 == 0;
                            float frac = tel.RpmFraction;
                            if (isLogitechWheel) mask = RpmLedMap.Logitech(frac, blinkOn);
                            else if (isFanatecWheel) mask = RpmLedMap.Fanatec(frac, blinkOn);
                            else mask = RpmLedMap.Thrustmaster(frac, blinkOn);
                        }
                        if (!_appliedLeds.TryGetValue(ud.DevicePath, out int prevMask) || prevMask != mask)
                        {
                            bool lit = isLogitechWheel ? LogitechRawHidWriter.WriteRpmLeds(ud.DevicePath, (byte)mask)
                                : isFanatecWheel ? FanatecRawHidWriter.WriteRpmLeds(ud.DevicePath, mask)
                                : ThrustmasterRawHidWriter.WriteRpmLeds(ud.DevicePath, mask);
                            _appliedLeds[ud.DevicePath] = mask;
                            RemoteLinkOutputRouter.NoteLocalWheelSettings(ud.DevicePath);
                            if (!lit) WheelRefused(ud.DevicePath, hapticNow);
                        }
                    }
                    else if (_appliedLeds.TryGetValue(ud.DevicePath, out int litMask) && litMask != 0)
                    {
                        // Feature turned off — clear the strip once.
                        bool dark = isLogitechWheel ? LogitechRawHidWriter.WriteRpmLeds(ud.DevicePath, 0)
                            : isFanatecWheel ? FanatecRawHidWriter.WriteRpmLeds(ud.DevicePath, 0)
                            : ThrustmasterRawHidWriter.WriteRpmLeds(ud.DevicePath, 0);
                        _appliedLeds[ud.DevicePath] = 0;
                        if (!dark) WheelRefused(ud.DevicePath, hapticNow);
                    }
                }
                return;
            }

            // HAPTICDIAG (2026-07-24 rumble regression): transition-only probe
            // on the motors that actually reach the device. Distinguishes
            // "nothing is commanding rumble" from "commands arrive but the
            // write is dead", which no existing signal could.
            if (ud.VendorId == 0x057E)
            {
                bool hot = _combinedVibration != null
                    && (_combinedVibration.LeftMotorSpeed > 0 || _combinedVibration.RightMotorSpeed > 0);
                // Per-DEVICE edge state: ApplyForceFeedback runs once per
                // device per tick, so a single shared flag flapped between
                // two Nintendo pads in different rumble states and logged
                // at poll rate (audit 2026-07-24).
                if (!_nintendoRumbleWasHot.TryGetValue(ud.InstanceGuid, out bool wasHot) || hot != wasHot)
                {
                    _nintendoRumbleWasHot[ud.InstanceGuid] = hot;
                    PadForge.Engine.SdlDiagLog.WriteLine(
                        $"HAPTICDIAG motors={(hot ? "HOT" : "cold")} pid={ud.ProdId:X4}"
                        + $" L={_combinedVibration?.LeftMotorSpeed ?? 0} R={_combinedVibration?.RightMotorSpeed ?? 0}"
                        + $" hasRumble={ud.Device?.HasRumble}");
                }
            }

            // Vehicle mode's centering, or a Release Test, on a wheel routed
            // through SDL (#588). PadForge sets no range on these, so the
            // Wheel Range setting says how far the wheel turns.
            if (ForceFeedbackState.IsGenericWheelVehicleCapable(ud.Device))
            {
                var genericFrame = StepWheelCentering(ud, firstPadSetting, centeringSlot && !IsIdle, 0,
                    ud.ForceFeedbackState.CenteringEffectsOf(ud.Device),
                    PadForge.Engine.Steering.WheelCalibration.FineDamperSteps, out bool genericVehicle, out bool genericTest);
                if (genericTest)
                {
                    // The test owns the wheel while it measures.
                    _combinedVibration.LeftMotorSpeed = 0;
                    _combinedVibration.RightMotorSpeed = 0;
                    _combinedVibration.HasDirectionalData = false;
                    _combinedVibration.HasConditionData = false;
                    _combinedVibration.ConditionAxisCount = 0;
                }
                _combinedVibration.CenteringActive = genericVehicle || genericTest;
                _combinedVibration.Centering = genericFrame;
            }

            ud.ForceFeedbackState.SetDeviceForces(ud, ud.Device, firstPadSetting, _combinedVibration);
            }
            finally { System.Threading.Monitor.Exit(ud.OutputSync); }
        }

        /// <summary>
        /// One poll of a wheel's centering (#588): reads the wheel's settings,
        /// the game's speed and grip where the settings ask for them, and the
        /// steering axis, and steps the wheel's runtime. The frame is Vehicle
        /// mode's, or a Release Test's while one runs, or empty in Spring mode.
        /// The steering axis is the device's first, which is the axis every
        /// wheel's force acts on.
        /// </summary>
        /// <param name="active">The wheel is on a slot that is created and
        /// turned on, in the engine's active pass. When it is not, the frame is
        /// empty.</param>
        /// <param name="setRange">The range PadForge sets on the wheel in
        /// degrees, or 0 where it sets none.</param>
        private static PadForge.Engine.Steering.CenteringFrame StepWheelCentering(UserDevice ud, PadSetting ps, bool active,
            double setRange, PadForge.Engine.Steering.CenteringEffects effects, int damperSteps, out bool vehicle, out bool testing)
        {
            // Off an active slot the frame is empty, which lets the wheel go.
            if (!active)
            {
                vehicle = false;
                testing = false;
                return default;
            }
            var settings = PadForge.Engine.Steering.CenteringSettings.From(ps,
                PadForge.Engine.Steering.WheelTorqueList.For(ud.VendorId, ud.ProdId), setRange, effects, damperSteps);
            vehicle = settings.Vehicle;
            double gameSpeed = -1, gameGrip = 0;
            if (settings.Vehicle && (settings.SpeedFromGame || settings.GripChoice == 0))
            {
                TelemetryHub.RequestActive();
                if (TelemetryHub.TryGetCurrent(out var tel))
                {
                    if (tel.HasSpeed) gameSpeed = tel.Speed;
                    gameGrip = tel.Grip;
                }
            }
            return ud.Centering.Step(settings, ud.WheelCalibration, SteeringAxisOf(ud.InputState), gameSpeed, gameGrip,
                PadForge.Engine.Steering.WheelCenteringRuntime.NowMs(), out testing);
        }

        /// <summary>A wheel's steering axis from -1 to 1: its first axis, which
        /// reads 0 to 65535 with 32768 at center.</summary>
        internal static double SteeringAxisOf(CustomInputState state)
        {
            var axes = state?.Axis;
            if (axes == null || axes.Length == 0) return 0.0;
            return System.Math.Clamp((axes[0] - 32768) / 32767.0, -1.0, 1.0);
        }

        private Vibration _wheelForceScratch;

        /// <summary>The force a game plays beside its condition effect, by
        /// itself. The vibration's own magnitude and motor levels can be the
        /// condition's, which pushes the wheel nowhere, so the motors stay at
        /// 0 here.</summary>
        private Vibration ForceBesideCondition(Vibration v)
        {
            var scratch = _wheelForceScratch ??= new Vibration();
            var force = v.Beside.Force;
            // A wave too weak for a level of its own can swing around a
            // steady force, which is then all of the force there is.
            scratch.HasDirectionalData = force.SignedMagnitude != 0 || force.WavePlacement.Offset != 0;
            scratch.EffectType = force.EffectType;
            scratch.SignedMagnitude = force.SignedMagnitude;
            scratch.Direction = force.Direction;
            scratch.Period = force.Period;
            scratch.WavePlacement = force.WavePlacement;
            scratch.DeviceGain = v.DeviceGain;
            return scratch;
        }

        /// <summary>
        /// Stops a Logitech, a Fanatec or a Thrustmaster wheel's forces: the
        /// game's, and Vehicle mode's centering with its spring, its damper and
        /// its friction (#588). The wheel holds each until it is told
        /// otherwise, so a slot that lets the wheel go, an engine that stops
        /// and a process that dies all end here. A wheel on another PC is sent
        /// a frame with no force and no centering. The caller holds the
        /// device's output gate. Returns false when the wheel refused one of
        /// the reports, or the link the frame: the wheel may hold its force
        /// still, so it stays noted for another stop.
        /// </summary>
        private bool StopNativeWheel(UserDevice ud)
        {
            string path = ud.DevicePath;
            if (string.IsNullOrEmpty(path)) return true;
            bool logitech = LogitechRawHidWriter.IsLogitechWheel(ud.VendorId, ud.ProdId);
            bool fanatec = FanatecRawHidWriter.IsFanatecWheel(ud.VendorId, ud.ProdId);
            bool thrustmaster = ThrustmasterRawHidWriter.IsThrustmasterWheel(ud.VendorId, ud.ProdId);
            bool pedals = FanatecRawHidWriter.IsFanatecPedal(ud.VendorId, ud.ProdId);
            if (!logitech && !fanatec && !thrustmaster && !pedals) return true;

            bool taken = true;
            if (RemoteLinkOutputRouter.IsPeerPath(path))
            {
                // The auto-center level last shipped rides on, so the stop
                // changes nothing of the wheel's own centering spring.
                int ac = _appliedWheelFfb.TryGetValue(path, out var last) ? last.Ac : 0;
                taken = RemoteLinkOutputRouter.ShipWheel(path, false, false, 0, 0, ac, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                    0, 0, false, rangeLeftToWheel: true);
            }
            else
            {
                taken = logitech ? LogitechRawHidWriter.WriteStopEffect(path, 0)
                    : fanatec ? FanatecRawHidWriter.WriteWheelConstantForce(path, 0, ud.ProdId)
                    : pedals ? FanatecRawHidWriter.WritePedalRumble(path, 0, 0)
                    : ThrustmasterRawHidWriter.WriteStop(path);
                // Spring mode's centering spring stays on a Fanatec base, as it
                // stays in a Logitech's or a Thrustmaster's firmware. A game's
                // spring has had the same place on the base, so the user's is
                // written into it again.
                bool autoCenter = fanatec && _appliedWheelSettings.TryGetValue(path, out var held) && held.ac > 0;
                if (autoCenter && _appliedWheelSettings.TryGetValue(path, out var own))
                    taken &= FanatecRawHidWriter.WriteAutocenter(path, own.ac * 0xffff / 100);
                taken &= WheelCenteringWriter.Apply(path, ud.VendorId, ud.ProdId, default, 0, autoCenter);
            }
            WheelCenteringWriter.ResetDevice(path);
            _owedRemoteWheel.TryRemove(path, out _);
            if (taken) _appliedWheelFfb.TryRemove(path, out _);
            // A wheel on another PC keeps its note, whose auto-center level
            // the next stop frame needs.
            else if (!RemoteLinkOutputRouter.IsPeerPath(path)) _appliedWheelFfb[path] = WheelFfbSig.Unknown;
            ud.Centering.Reset();
            return taken;
        }

        /// <summary>True while a wheel that refused a report is left alone
        /// (<see cref="WheelRefused"/>).</summary>
        private bool WheelRests(string devicePath, long now)
            => _wheelRefusedAt.TryGetValue(devicePath, out long at) && now - at < WheelRefusedPauseMs;

        /// <summary>A wheel on this PC refused a report, so what it holds is
        /// not what it was sent last. It gets no report for
        /// <see cref="WheelRefusedPauseMs"/>, and then its whole state, as at
        /// the first pass that has it: the force, the range and auto-center,
        /// centering's effects and the lights. It is still noted as holding a
        /// force, so it gets its stop when its slot lets it go and when the
        /// engine stops.</summary>
        private void WheelRefused(string devicePath, long now)
        {
            _appliedWheelFfb[devicePath] = WheelFfbSig.Unknown;
            // The auto-center stays readable for StopNativeWheel.
            if (_appliedWheelSettings.TryGetValue(devicePath, out var held)) _appliedWheelSettings[devicePath] = (-1, held.ac);
            if (_appliedLeds.ContainsKey(devicePath)) _appliedLeds[devicePath] = -1;
            LogitechRawHidWriter.ResetDevice(devicePath);
            ThrustmasterRawHidWriter.ResetDevice(devicePath);
            WheelCenteringWriter.ResetDevice(devicePath);
            _wheelRefusedAt[devicePath] = now;
        }

        /// <summary>A Remote Link peer's wheel frame was just written to a
        /// wheel on this PC (#588). The wheel holds that force and that
        /// centering in firmware, so it is noted as holding something this
        /// engine did not send: the local pass then writes its own force over
        /// it when it takes the wheel back, and stops the wheel when no slot
        /// has it and the peer has let go.</summary>
        public void NoteRemoteWheelWrite(string devicePath)
        {
            if (string.IsNullOrEmpty(devicePath)) return;
            _appliedWheelFfb[devicePath] = WheelFfbSig.Unknown;
            // The peer's frame sets the range, the auto-center and the LEDs too,
            // so the local pass sends its own again when it takes the wheel back.
            _appliedWheelSettings.TryRemove(devicePath, out _);
            _appliedLeds.TryRemove(devicePath, out _);
        }

        /// <summary>Whether a wheel on this PC is left alone after a report it
        /// refused (<see cref="WheelRefused"/>), so that a peer's frame for it
        /// has to wait (<see cref="OweRemoteWheel"/>).</summary>
        internal bool RemoteWheelRests(string devicePath)
            => !string.IsNullOrEmpty(devicePath) && WheelRests(devicePath, Environment.TickCount64);

        /// <summary>A peer's frame the wheel has not taken: it refused a report
        /// of it, or the frame came in the pause after a refusal. The next
        /// frame takes its place. The caller holds the device's output
        /// gate.</summary>
        /// <param name="again">Writes the frame again.</param>
        internal void OweRemoteWheel(string devicePath, Action again, bool refused)
        {
            if (string.IsNullOrEmpty(devicePath)) return;
            if (refused) WheelRefused(devicePath, Environment.TickCount64);
            _owedRemoteWheel[devicePath] = again;
            _remoteWheelOwed = true;
        }

        /// <summary>Writes a peer's frame again once its wheel takes reports,
        /// while that peer still has the wheel. Without the peer the frame is
        /// dropped, and the wheel gets its stop or its slot's force.</summary>
        private void SendOwedRemoteWheel(UserDevice ud)
        {
            string path = ud.DevicePath;
            if (string.IsNullOrEmpty(path) || !_owedRemoteWheel.ContainsKey(path)
                || WheelRests(path, Environment.TickCount64) || !System.Threading.Monitor.TryEnter(ud.OutputSync)) return;
            try
            {
                if (_owedRemoteWheel.TryRemove(path, out var again) && !OutputsQuiesced
                    && RemoteLinkOutputRouter.PeerWroteLast(path)) again();
            }
            finally { System.Threading.Monitor.Exit(ud.OutputSync); }
        }

        /// <summary>A newer frame of the peer is written to the wheel now, so
        /// the one it had yet to take is not written over it. The caller holds
        /// the device's output gate.</summary>
        internal void SettleRemoteWheel(string devicePath)
        {
            if (_remoteWheelOwed && !string.IsNullOrEmpty(devicePath)) _owedRemoteWheel.TryRemove(devicePath, out _);
        }

        /// <summary>Writes a peer's level to Fanatec pedals on this PC. They
        /// hold it until the next report, as with a level of this PC's own
        /// games, so one they have is not written again, and the local pass
        /// writes its own over it once the peer lets go. Returns false when
        /// they refused it. The caller holds the device's output
        /// gate.</summary>
        internal bool WriteRemotePedals(string devicePath, byte throttle, byte brake)
        {
            if (string.IsNullOrEmpty(devicePath)) return true;
            var level = WheelFfbSig.Pedals(throttle, brake);
            if (_appliedWheelFfb.TryGetValue(devicePath, out var held) && held.Equals(level)) return true;
            bool taken = FanatecRawHidWriter.WritePedalRumble(devicePath, throttle, brake);
            _appliedWheelFfb[devicePath] = taken ? level : WheelFfbSig.Unknown;
            return taken;
        }

        /// <summary>True while a device that refused its stop is left alone.
        /// It is asked again <see cref="WheelRefusedPauseMs"/> later, and not
        /// on every pass.</summary>
        private bool StopRests(Guid device, long now)
            => _stopRefusedAt.TryGetValue(device, out long at) && now - at < WheelRefusedPauseMs;

        /// <summary>A peer's frame a pad on this PC refused. The peer sends a
        /// level when it changes, so the pass writes it again after a pause,
        /// until the pad takes it or a newer one is there
        /// (<see cref="SettleRemotePad"/>). The caller holds the device's
        /// output gate.</summary>
        /// <param name="again">Writes the frame again.</param>
        internal void OweRemotePad(string devicePath, Action again)
        {
            if (string.IsNullOrEmpty(devicePath)) return;
            _owedRemotePad[devicePath] = (Environment.TickCount64, again);
            _remotePadOwed = true;
        }

        /// <summary>A peer's wave or rumble that a wheel on this PC plays as one
        /// level after the other: each pass writes the next one, until a newer
        /// frame is there (<see cref="SettleRemotePad"/>) or the peer lets go.
        /// The caller holds the device's output gate.</summary>
        /// <param name="next">Writes the level of the moment.</param>
        internal void StepRemotePad(string devicePath, Action next)
        {
            if (string.IsNullOrEmpty(devicePath)) return;
            _owedRemotePad[devicePath] = (0, next);
            _remotePadOwed = true;
        }

        /// <summary>A newer frame of the peer takes the place of the one the
        /// pad refused, and of the one it plays step by step.</summary>
        internal void SettleRemotePad(string devicePath)
        {
            if (_remotePadOwed && !string.IsNullOrEmpty(devicePath)) _owedRemotePad.TryRemove(devicePath, out _);
        }

        /// <summary>The pad's part of <see cref="SendOwedRemoteWheel"/>: without
        /// the peer the frame is dropped, and the pad gets its stop or its
        /// slot's level. A frame that is played step by step
        /// (<see cref="StepRemotePad"/>) stays for the next pass.</summary>
        private void SendOwedRemotePad(UserDevice ud)
        {
            string path = ud.DevicePath;
            if (string.IsNullOrEmpty(path) || !_owedRemotePad.TryGetValue(path, out var owed)
                || Environment.TickCount64 - owed.At < WheelRefusedPauseMs || !System.Threading.Monitor.TryEnter(ud.OutputSync)) return;
            try
            {
                if (!_owedRemotePad.TryGetValue(path, out owed)) return;
                bool goes = !OutputsQuiesced && RemoteLinkOutputRouter.PeerWroteLast(path);
                if (owed.At != 0 || !goes) _owedRemotePad.TryRemove(path, out _);
                if (goes) owed.Again();
            }
            finally { System.Threading.Monitor.Exit(ud.OutputSync); }
        }

        /// <summary>Stops every native wheel this engine has sent a force
        /// (<see cref="StopNativeWheel"/>), for an engine that stops and a
        /// process that dies.</summary>
        private void StopNativeWheels()
        {
            var devices = SettingsManager.UserDevices?.Items;
            if (devices == null) return;
            lock (SettingsManager.UserDevices.SyncRoot)
            {
                foreach (var ud in devices)
                {
                    if (ud == null || string.IsNullOrEmpty(ud.DevicePath) || !_appliedWheelFfb.ContainsKey(ud.DevicePath))
                        continue;
                    // Under the row's output gate when it comes free within 50
                    // ms, as StopAllForceFeedback takes it.
                    bool gated = false;
                    try
                    {
                        System.Threading.Monitor.TryEnter(ud.OutputSync, 50, ref gated);
                        try { StopNativeWheel(ud); }
                        catch { /* best effort */ }
                    }
                    finally { if (gated) System.Threading.Monitor.Exit(ud.OutputSync); }
                }
            }
        }

        private readonly System.Collections.Generic.Dictionary<Guid, bool> _nintendoRumbleWasHot = new();

        private Vibration _combinedVibration;

        // Per-device last-applied wheel rotation range + auto-center, so those
        // one-shot settings are only re-sent to the wheel when they change.
        // ConcurrentDictionary: the polling thread writes these every tick a
        // wheel is assigned, while MarkDeviceOffline removes entries from a
        // ThreadPool thread (web/overlay disconnect); a plain Dictionary
        // resizing on the poll thread during that removal is undefined behavior.
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (int range, int ac)> _appliedWheelSettings = new();

        // Per-device last-applied RPM LED bitmask, so the strip is only re-sent
        // when it changes (steady RPM = no write; blink/step = write on change).
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _appliedLeds = new();

        // Per-device last-applied wheel FFB force/condition. FFB is stateful — the wheel
        // firmware holds the last force until changed — so re-sending an unchanged force
        // every poll is a blocking HID write that halves the poll rate while a wheel is
        // connected (worst at idle: a steady stop/zero force re-sent every tick). Write the
        // force only when this signature changes. A wave's levels change it each 2 ms, and
        // no pass waits for one of them (WheelCenteringWriter.StartForce).
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, WheelFfbSig> _appliedWheelFfb = new();
        private readonly struct WheelFfbSig : System.IEquatable<WheelFfbSig>
        {
            public readonly bool HasCond, Dir;
            /// <summary>The force as it goes on the wire
            /// (WheelCenteringWriter.WireForce).</summary>
            public readonly int Force;
            public readonly int Peak, Ac, Effect, Period, Cond, Pc, Nc, Off, Db, Ps, Ns, CondGain;
            public readonly WavePlacement Placement;
            public readonly ConditionSet Conditions;
            /// <summary>The force went out without a wait
            /// (WheelCenteringWriter.StartForce), so whether it arrived is asked
            /// later. Two that differ in this alone are equal.</summary>
            public readonly bool Started;
            public WheelFfbSig(bool hasCond, bool dir, int force, int peak, int ac, int effect, int period, WavePlacement placement,
                int cond, in ConditionSet conditions, int pc, int nc, int off, int db, int ps, int ns, int condGain)
            { HasCond = hasCond; Dir = dir; Force = force; Peak = peak; Ac = ac; Effect = effect; Period = period; Placement = placement;
              Cond = cond; Conditions = conditions;
              Pc = pc; Nc = nc; Off = off; Db = db; Ps = ps; Ns = ns; CondGain = condGain; }
            private WheelFfbSig(in WheelFfbSig o, int force, bool started)
            {
                this = o;
                Force = force;
                Started = started;
            }
            public WheelFfbSig AsStarted() => new(this, Force, true);
            /// <summary>The same with a force that no pass sends, for a level
            /// that did not arrive.</summary>
            public WheelFfbSig WithoutForce() => new(this, int.MaxValue, false);
            /// <summary>Whether the wheel plays a force of this pass's, and
            /// <paramref name="next"/> is another one with the same effects
            /// beside it.</summary>
            public bool GoesOnWith(in WheelFfbSig next) => Force is not (int.MinValue or int.MaxValue) && SameBeside(next);
            /// <summary>What a wheel holds after a writer other than this
            /// pass wrote to it, or after it refused a report: no force this
            /// pass sends compares equal.</summary>
            public static readonly WheelFfbSig Unknown = new(false, false, int.MaxValue, 0, 0, 0, 0, default, 0, default, 0, 0, 0, 0, 0, 0, 0);
            /// <summary>What Fanatec pedals hold: a level for each of their
            /// two motors.</summary>
            public static WheelFfbSig Pedals(byte throttle, byte brake)
                => new(false, false, throttle << 8 | brake, 0, 0, 0, 0, default, 0, default, 0, 0, 0, 0, 0, 0, 0);
            /// <summary>The force alone, without the condition effects
            /// beside it.</summary>
            public bool SameForce(in WheelFfbSig o)
                => Force == o.Force && Peak == o.Peak && Effect == o.Effect && Period == o.Period && Placement == o.Placement;
            /// <summary>The condition effects and the auto-center
            /// alone.</summary>
            private bool SameBeside(in WheelFfbSig o)
                => HasCond == o.HasCond && Ac == o.Ac && Cond == o.Cond && Pc == o.Pc && Nc == o.Nc && Off == o.Off
                && Db == o.Db && Ps == o.Ps && Ns == o.Ns && CondGain == o.CondGain && Conditions == o.Conditions;
            public bool Equals(WheelFfbSig o) => Dir == o.Dir && SameForce(o) && SameBeside(o);
            public override bool Equals(object o) => o is WheelFfbSig w && Equals(w);
            public override int GetHashCode() => System.HashCode.Combine(Force, Effect, Period, Pc, Nc, Off, CondGain, Ac);
        }

        // When a wheel last refused a report, and how long it is left alone
        // after that, as is a pad that refused its stop or a peer's frame. A
        // device that takes none then costs a blocking write in each pause and
        // not one on every pass.
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> _wheelRefusedAt = new();
        private const int WheelRefusedPauseMs = 100;

        // The peers' frames that wheels on this PC have yet to take, by path
        // (OweRemoteWheel), and whether there ever was one: until then a pass
        // looks nothing up.
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Action> _owedRemoteWheel
            = new(StringComparer.OrdinalIgnoreCase);
        private volatile bool _remoteWheelOwed;

        // The same for a pad (OweRemotePad), with when it refused the frame, or
        // 0 for one that it plays step by step (StepRemotePad).
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long At, Action Again)> _owedRemotePad
            = new(StringComparer.OrdinalIgnoreCase);
        private volatile bool _remotePadOwed;

        // When a device that no slot has refused its stop (StopRests).
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, long> _stopRefusedAt = new();

        // Per-slot scratch buffer reused across iterations of the
        // ApplyForceFeedback per-slot loop — the evaluator only writes
        // when the override fires, otherwise it returns the raw input
        // unchanged. Populating a fresh Vibration per tick would allocate
        // on every device with multi-slot mappings.
        private Vibration _constantForceScratch;

        // Constant-trigger-force evaluator's scratch. Same shape as
        // _constantForceScratch but composes onto the post-main-constant-
        // force result so both layers can be active simultaneously.
        private Vibration _constantTriggerForceScratch;

        // Holds the FIRST slot's directional/condition payload across the
        // rest of the per-slot loop. It must be a COPY: the evaluators
        // above return the very scratch they filled, so keeping a
        // reference let the next slot's Resolve overwrite the captured
        // force in place.
        private Vibration _directionalCaptureScratch;

        /// <summary>Copies a vibration's force and condition effect, all of
        /// it but the motor levels.</summary>
        private static Vibration CaptureDirectional(Vibration src, ref Vibration scratch)
        {
            if (scratch == null) scratch = new Vibration();
            scratch.HasDirectionalData = src.HasDirectionalData;
            scratch.HasConditionData = src.HasConditionData;
            scratch.EffectType = src.EffectType;
            scratch.SignedMagnitude = src.SignedMagnitude;
            scratch.Direction = src.Direction;
            scratch.Period = src.Period;
            scratch.WavePlacement = src.WavePlacement;
            scratch.DeviceGain = src.DeviceGain;
            scratch.ConditionAxisCount = src.ConditionAxisCount;
            scratch.ConditionAxes = src.ConditionAxes;
            scratch.Beside = src.Beside;
            return scratch;
        }

        // A slot's force without its main motor levels, for a Falcon.
        private Vibration _falconForceScratch;

        // No force and no rumble, for a device in the focus suspension. Never
        // written to.
        private static readonly Vibration StillVibration = new();

        // Same shape as _constantForceScratch but for the macro rumble
        // merge layer that runs ahead of constant-force resolution.
        private Vibration _macroRumbleScratch;

        // The persona haptics layer (discussion #522), which runs ahead of
        // the macro merge: one for ApplyForceFeedback and a meter-path twin
        // for ComputeFinalVibrationStates.
        private Vibration _personaHapticScratch;
        private Vibration _personaHapticMeterScratch;

        /// <summary>Pushes the audio detector's per-tick parameters
        /// (Sensitivity, CutoffHz) from the first audio-rumble-enabled
        /// PadSetting found across all slots. The detector is shared
        /// app-wide; ScaleRumbleForDevice's per-device call sites
        /// previously fought over these properties, racing the WASAPI
        /// callback's read of <c>_sensitivity</c>. One write per tick
        /// matches 3.1.0's contract.</summary>
        private void ApplyDetectorSettingsForTick(AudioBassDetector detector)
        {
            var settings = SettingsManager.UserSettings;
            if (settings == null) return;

            // Two independent walks: first slot with main-motor audio
            // rumble enabled drives the detector's main filter chain;
            // first slot with audio-trigger rumble enabled drives the
            // detector's parallel trigger filter chain. The two paths
            // are decoupled so the Impulse Triggers group does not
            // inherit Force Feedback's bass cutoff / sensitivity.
            bool mainSet = false;
            bool triggerSet = false;
            // A per-SLOT scan sizes from the record count, never from the slot
            // count. _instanceGuidBuffer is one slot per entry because it holds
            // one DEVICE's slots, a slot can carry more devices than there are
            // slots, and the buffer overload truncates silently at the buffer's
            // length, so past the sixteenth device on a slot the detector
            // simply stopped seeing it. Same growth guard the motion sweep uses.
            if (_padIndexBuffer.Length < settings.Count)
                _padIndexBuffer = new UserSetting[settings.Count];
            for (int padIndex = 0; padIndex < MaxPads; padIndex++)
            {
                if (mainSet && triggerSet) break;
                Guid selected = SelectedDeviceGuids[padIndex];
                // Buffer overload: the List-returning FindByPadIndex
                // allocates per call and this loop runs per slot per
                // poll tick while audio features are enabled.
                int slotCount = settings.FindByPadIndex(padIndex, _padIndexBuffer);
                if (slotCount == 0) continue;
                // Every mapped device on the slot is a candidate. Audio rumble
                // is a per-(device, slot) setting, so stopping at the selected
                // device hid a second device's enabled chain and left the shared
                // detector on another slot's sensitivity and cutoff, or on the
                // previous tick's. Pass zero is the selected device alone, so it
                // still wins among the devices that enable a chain; pass one is
                // the rest of the slot in its stable settings order.
                for (int pass = 0; pass < 2 && !(mainSet && triggerSet); pass++)
                {
                    for (int i = 0; i < slotCount; i++)
                    {
                        var usAudio = _padIndexBuffer[i];
                        if (usAudio == null) continue;
                        bool isSelected = selected != Guid.Empty && usAudio.InstanceGuid == selected;
                        if (pass == 0 ? !isSelected : isSelected) continue;
                        var ps = usAudio.GetPadSetting();
                        if (ps == null) continue;

                        if (!mainSet && ps.AudioRumbleEnabled == "1")
                        {
                            detector.Sensitivity = TryParseFloat(ps.AudioRumbleSensitivity, 4f);
                            detector.CutoffHz = TryParseFloat(ps.AudioRumbleCutoffHz, 80f);
                            mainSet = true;
                        }
                        if (!triggerSet && ps.AudioRumbleTriggersEnabled == "1")
                        {
                            detector.TriggerSensitivity = TryParseFloat(ps.AudioRumbleTriggersSensitivity, 4f);
                            detector.TriggerCutoffHz = TryParseFloat(ps.AudioRumbleTriggersCutoffHz, 80f);
                            triggerSet = true;
                        }
                        if (mainSet && triggerSet) break;
                    }
                }
            }
        }

        private static float TryParseFloat(string value, float defaultValue)
        {
            return float.TryParse(value, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out float result)
                && float.IsFinite(result) ? result : defaultValue;
        }

        private static bool TryParseBool(string value)
        {
            return value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Per-slot pre-pass that fills two parallel feeds:
        /// <list type="bullet">
        /// <item><see cref="FinalVibrationStates"/>: the strongest per-motor
        ///   output across every device mapped to the slot, each scaled
        ///   by its OWN PadSetting (gain, motor strengths, audio rumble,
        ///   constant force). The slot-wide "is anything rumbling" value
        ///   the combined Joy-Con pair's tone sink reads
        ///   (HapticToneService.SlotRumbleActiveProvider). Device-filter
        ///   independent, so a force coming through any device on the slot
        ///   counts whichever device the user is editing. No meter reads
        ///   it.</item>
        /// <item><see cref="SelectedDeviceVibrationStates"/>: the
        ///   <see cref="SelectedDeviceGuids"/> device's own scaled output
        ///   (its own gain / audio rumble / constant force applied).
        ///   Drives the Motor Activity bars of the Force Feedback and
        ///   Impulse Triggers groups. Device-specific so the user editing
        ///   one device's settings sees what's actually reaching THAT
        ///   device.</item>
        /// </list>
        ///
        /// <para>Macro rumble and constant force layering match Step 2's
        /// per-device ApplyForceFeedback path so both feeds track what
        /// the firmware actually receives, not just the raw game-driven
        /// values.</para>
        /// </summary>
        public void ComputeFinalVibrationStates()
        {
            var settings = SettingsManager.UserSettings;
            // Per-slot scan, so the buffer sizes from the record count. The
            // slot-length buffer used to serve here and the overload truncates
            // at the buffer's length, so a slot's seventeenth device onward
            // never reached the rumble scale.
            if (settings != null && _padIndexBuffer.Length < settings.Count)
                _padIndexBuffer = new UserSetting[settings.Count];
            long meterNow = Environment.TickCount64;
            for (int padIndex = 0; padIndex < MaxPads; padIndex++)
            {
                // Skip uncreated slots, matching the sibling per-slot loops (Step2
                // poke, Step4 combine, UpdateMotionSnapshots): an uncreated slot has
                // no VC and no mapped devices, so there is nothing to resolve and no
                // consumer reads its FinalVibrationStates. Avoids a needless
                // FindByPadIndex lock+scan for every uncreated slot every tick.
                if (!SettingsManager.SlotCreated[padIndex]) continue;
                var raw = VibrationStates[padIndex];
                var final = FinalVibrationStates[padIndex];
                var selected = SelectedDeviceVibrationStates[padIndex];
                if (raw == null || final == null || selected == null) continue;

                // Macro rumble override is slot-level, and the slot's persona
                // haptics join it as they join each device's rumble below
                // (discussion #522). The per-device loop rebuilds the value
                // for each device from its own row (WithPersonaHaptics, then
                // ResolveUserRumble), so this merge reaches only the branch
                // for a slot with no device.
                if (_macroRumbleScratch == null) _macroRumbleScratch = new Vibration();
                if (_personaHapticMeterScratch == null) _personaHapticMeterScratch = new Vibration();
                var withMacro = MacroRumbleOverride.Merge(
                    PersonaHapticRumble.Merge(raw, PersonaHapticLevel(padIndex, meterNow), _personaHapticMeterScratch),
                    MacroRumbleOverrides[padIndex], _macroRumbleScratch);

                ushort bestL = 0, bestR = 0;
                ushort selL = 0, selR = 0;
                Guid selectedGuid = SelectedDeviceGuids[padIndex];
                int slotCount = settings != null
                    ? settings.FindByPadIndex(padIndex, _padIndexBuffer) : 0;

                if (slotCount == 0)
                {
                    // No devices mapped → the slot-wide value mirrors the
                    // merged raw value, since there is no device's scaling to
                    // apply. Nothing reads it on a slot with no device: the
                    // tone sinks are built from mapped devices only. The
                    // Motor Activity bars show zero (no device == no
                    // per-device output to display).
                    final.LeftMotorSpeed = withMacro.LeftMotorSpeed;
                    final.RightMotorSpeed = withMacro.RightMotorSpeed;
                    final.LeftTriggerMotorSpeed = raw.LeftTriggerMotorSpeed;
                    final.RightTriggerMotorSpeed = raw.RightTriggerMotorSpeed;
                    selected.LeftMotorSpeed = 0;
                    selected.RightMotorSpeed = 0;
                    selected.LeftTriggerMotorSpeed = 0;
                    selected.RightTriggerMotorSpeed = 0;
                    continue;
                }

                ushort bestLT = 0, bestRT = 0;
                ushort selLT = 0, selRT = 0;

                for (int i = 0; i < slotCount; i++)
                {
                    var us = _padIndexBuffer[i];
                    if (us == null) continue;
                    var devicePs = us.GetPadSetting();
                    // The hardware path's persona haptics layer (discussion
                    // #522), so the meters show what each device is sent.
                    var rowRaw = WithPersonaHaptics(padIndex, us.InstanceGuid, raw, _personaHapticMeterScratch, meterNow);
                    // Rebuild from the baseline for each device. The previous device
                    // can have a different axis, strength, or enabled state.
                    withMacro = ResolveUserRumble(padIndex, devicePs, rowRaw, _macroRumbleScratch,
                        devicePs?.SteeringAngleRumbleEnabled == "1"
                        && SupportsSteeringAngleRumble(FindFirstDeviceByInstanceGuid(us.InstanceGuid)));

                    if (_constantForceScratch == null) _constantForceScratch = new Vibration();
                    var effective = ConstantForceEvaluator.Resolve(withMacro, devicePs, _constantForceScratch);
                    // The hardware path runs this second evaluator right after
                    // the first, and the meter did not, so a slot using
                    // Constant Trigger Force drove real trigger actuators while
                    // the Force Feedback group's trigger meters sat at whatever the raw
                    // frame carried. The meter is supposed to show what the
                    // device is being sent.
                    if (_constantTriggerForceScratch == null) _constantTriggerForceScratch = new Vibration();
                    effective = ConstantTriggerForceEvaluator.Resolve(effective, devicePs, _constantTriggerForceScratch);

                    ScaleRumbleForDevice(effective.LeftMotorSpeed, effective.RightMotorSpeed,
                        devicePs, out ushort scaledL, out ushort scaledR);

                    // #102 trigger routing for the motor meters: mirror the
                    // hardware path so the Force Feedback group meter reflects what the user is
                    // tuning the route Scale against.
                    ApplyTriggerRouting(padIndex, us.InstanceGuid, scaledL, scaledR,
                        out ushort routedLT, out ushort routedRT,
                        out bool zeroMainL, out bool zeroMainR);
                    if (zeroMainL) scaledL = 0;
                    if (zeroMainR) scaledR = 0;

                    if (scaledL > bestL) bestL = scaledL;
                    if (scaledR > bestR) bestR = scaledR;

                    // effective, not raw: the hardware path scales the
                    // post-evaluator values, and reading raw here meant the
                    // meter ignored every trigger-force contribution even once
                    // the evaluator above had computed it.
                    ScaleTriggerRumbleForDevice(effective.LeftTriggerMotorSpeed, effective.RightTriggerMotorSpeed,
                        devicePs, out ushort scaledLT, out ushort scaledRT);

                    if (scaledLT > bestLT) bestLT = scaledLT;
                    if (scaledRT > bestRT) bestRT = scaledRT;
                    if (routedLT > bestLT) bestLT = routedLT;
                    if (routedRT > bestRT) bestRT = routedRT;

                    // Capture the selected device's own scaled output for
                    // the Force Feedback group meter.
                    if (selectedGuid != Guid.Empty && us.InstanceGuid == selectedGuid)
                    {
                        selL = scaledL;
                        selR = scaledR;
                        selLT = (ushort)System.Math.Max(scaledLT, routedLT);
                        selRT = (ushort)System.Math.Max(scaledRT, routedRT);
                    }
                }

                final.LeftMotorSpeed = bestL;
                final.RightMotorSpeed = bestR;
                final.LeftTriggerMotorSpeed = bestLT;
                final.RightTriggerMotorSpeed = bestRT;
                selected.LeftMotorSpeed = selL;
                selected.RightMotorSpeed = selR;
                selected.LeftTriggerMotorSpeed = selLT;
                selected.RightTriggerMotorSpeed = selRT;
            }
        }

        /// <summary>
        /// Applies per-device impulse-trigger scaling: per-trigger
        /// strength (<c>ImpulseLeftStrength</c> / <c>ImpulseRightStrength</c>)
        /// × the Impulse Triggers group's overall gain (<c>ImpulseOverallGain</c>) +
        /// <c>ImpulseSwapTriggers</c>. The Impulse Triggers group owns
        /// its own overall-gain slider so it doesn't share the main-motor
        /// gain (<c>ForceOverall</c>). When Audio Rumble on the triggers is
        /// on (<c>AudioRumbleTriggersEnabled</c>), the detector's trigger
        /// chain (<c>TriggerMotorValue</c>) is max-combined into each
        /// trigger before the gains.
        /// </summary>
        public void ScaleTriggerRumbleForDevice(
            ushort rawLeft, ushort rawRight, PadSetting ps,
            out ushort scaledLeft, out ushort scaledRight)
        {
            ushort baseL = rawLeft;
            ushort baseR = rawRight;

            // Audio-trigger rumble: the shared AudioBassDetector's
            // TriggerMotorValue, scaled by the per-trigger
            // AudioRumbleLeftTrigger / AudioRumbleRightTrigger. Detector
            // params are set once per tick by ApplyDetectorSettingsForTick,
            // so this only reads the value.
            var detector = AudioBassDetector;
            if (detector != null && ps != null && ps.AudioRumbleTriggersEnabled == "1")
            {
                // Trigger path reads the detector's parallel filter chain
                // (TriggerMotorValue), driven by AudioRumbleTriggers*
                // settings — independent of the main-motor path.
                ushort motorVal = detector.TriggerMotorValue;
                float leftScale = TryParseFloat(ps.AudioRumbleLeftTrigger, 100f) / 100f;
                float rightScale = TryParseFloat(ps.AudioRumbleRightTrigger, 100f) / 100f;
                ushort audioL = (ushort)(motorVal * leftScale);
                ushort audioR = (ushort)(motorVal * rightScale);
                if (audioL > baseL) baseL = audioL;
                if (audioR > baseR) baseR = audioR;
            }

            int overallGain = 100;
            int leftGain = 100;
            int rightGain = 100;
            bool swap = false;
            if (ps != null)
            {
                overallGain = Math.Clamp(TryParseIntStatic(ps.ImpulseOverallGain, 100), 0, 100);
                leftGain = Math.Clamp(TryParseIntStatic(ps.ImpulseLeftStrength, 100), 0, 100);
                rightGain = Math.Clamp(TryParseIntStatic(ps.ImpulseRightStrength, 100), 0, 100);
                swap = TryParseBool(ps.ImpulseSwapTriggers);
            }
            double sL = baseL * (leftGain / 100.0) * (overallGain / 100.0);
            double sR = baseR * (rightGain / 100.0) * (overallGain / 100.0);
            ushort finalL = (ushort)Math.Clamp(sL, 0, 65535);
            ushort finalR = (ushort)Math.Clamp(sR, 0, 65535);
            if (swap) (finalL, finalR) = (finalR, finalL);
            scaledLeft = finalL;
            scaledRight = finalR;
        }

        /// <summary>
        /// Mixes audio bass rumble into the raw motor values (when the
        /// device's PadSetting has it enabled) and applies ForceOverall ×
        /// LeftMotorStrength / RightMotorStrength × ForceSwapMotor. The
        /// audio detector is shared across slots (one peak source) but
        /// the per-device sensitivity / cutoff / left-right scaling
        /// applied here are per-PadSetting. With <paramref name="ps"/>
        /// null all scaling falls back to identity (raw passthrough at
        /// 100 % gain) so transient pre-init frames still produce sane
        /// rumble.
        /// </summary>
        public void ScaleRumbleForDevice(
            ushort rawLeft, ushort rawRight, PadSetting ps,
            out ushort scaledLeft, out ushort scaledRight)
        {
            ushort baseL = rawLeft;
            ushort baseR = rawRight;

            var detector = AudioBassDetector;
            if (detector != null && ps != null && ps.AudioRumbleEnabled == "1")
            {
                // detector.DecayIfSilent / Sensitivity / CutoffHz are set
                // ONCE per polling tick by UpdateInputStates +
                // ApplyDetectorSettingsForTick. Calling them here would
                // multiply the decay rate and race the WASAPI callback's
                // read of _sensitivity, weakening audio rumble between
                // hits. ScaleRumbleForDevice just consumes MotorValue.
                ushort motorVal = detector.MotorValue;
                float leftScale = TryParseFloat(ps.AudioRumbleLeftMotor, 100f) / 100f;
                float rightScale = TryParseFloat(ps.AudioRumbleRightMotor, 100f) / 100f;
                ushort audioL = (ushort)(motorVal * leftScale);
                ushort audioR = (ushort)(motorVal * rightScale);
                if (audioL > baseL) baseL = audioL;
                if (audioR > baseR) baseR = audioR;
            }
            ScaleMotors(baseL, baseR, ps, out scaledLeft, out scaledRight);
        }

        /// <summary>Two motor levels through a device's Overall Gain, motor
        /// strengths and swap. Unchanged with <paramref name="ps"/>
        /// null.</summary>
        internal static void ScaleMotors(
            ushort left, ushort right, PadSetting ps,
            out ushort scaledLeft, out ushort scaledRight)
        {
            int overallGain = 100;
            int leftGain = 100;
            int rightGain = 100;
            bool swap = false;
            if (ps != null)
            {
                overallGain = Math.Clamp(TryParseIntStatic(ps.ForceOverall, 100), 0, 100);
                leftGain = Math.Clamp(TryParseIntStatic(ps.LeftMotorStrength, 100), 0, 100);
                rightGain = Math.Clamp(TryParseIntStatic(ps.RightMotorStrength, 100), 0, 100);
                swap = TryParseBool(ps.ForceSwapMotor);
            }
            double sL = left * (leftGain / 100.0) * (overallGain / 100.0);
            double sR = right * (rightGain / 100.0) * (overallGain / 100.0);
            ushort finalL = (ushort)Math.Clamp(sL, 0, 65535);
            ushort finalR = (ushort)Math.Clamp(sR, 0, 65535);
            if (swap) (finalL, finalR) = (finalR, finalL);
            scaledLeft = finalL;
            scaledRight = finalR;
        }
    }
}
