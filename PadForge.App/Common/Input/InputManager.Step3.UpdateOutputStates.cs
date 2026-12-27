using System;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;

namespace PadForge.Common.Input
{
    public partial class InputManager
    {
        // ─────────────────────────────────────────────
        //  Step 3: UpdateOutputStates
        //  Maps each device's CustomInputState to a Gamepad struct
        //  based on the PadSetting mapping rules configured for that device.
        //
        //  Each UserSetting links a device (InstanceGuid) to a pad slot (MapTo 0–15)
        //  and references a PadSetting that contains the mapping rules.
        //
        //  PadSetting string fields like "ButtonA", "LeftThumbAxisX", etc. contain
        //  mapping descriptors in the format: "{MapType} {Index}" or "IH{MapType} {Index}"
        //  (IH prefix = inverted/half-axis). Examples:
        //    "Button 0"  → Button index 0
        //    "Axis 1"    → Axis index 1
        //    "IHAxis 2"  → Axis index 2, inverted half
        //    "POV 0 Up"  → POV 0, up direction
        //    "Slider 0"  → Slider index 0
        // ─────────────────────────────────────────────

        /// <summary>
        /// Step 3: For each device with a valid UserSetting + PadSetting, map its
        /// <see cref="CustomInputState"/> to a <see cref="Gamepad"/> and store the
        /// result on the UserSetting for later combination in Step 4.
        /// </summary>
        private void UpdateOutputStates()
        {
            var settings = SettingsManager.UserSettings?.Items;
            if (settings == null) return;

            // A configuration change since Step 2 reads the paused devices
            // now (InputManager.ReadGate.cs). The bench meter times the
            // pieces of the setup (PADFORGE_DIAG).
            if (QuietPassCount.Armed) _quietCount?.SubFrom();
            CheckReadGateLate();
            if (QuietPassCount.Armed) _quietCount?.SubMark(QuietPassCount.Sub.Late);

            // New Step-3 pass: arm the per-pass device-state memo so
            // multi-source foreign-device lookups lock UserDevices once per
            // unique GUID per pass instead of once per source per row.
            BeginDeviceStateMemo();
            if (QuietPassCount.Armed) _quietCount?.SubMark(QuietPassCount.Sub.Memo);

            // Consume-armed macro trigger sources read as released in this
            // pass's row evaluators (the raw/descriptor half of "Consume
            // Trigger Buttons"). Rebuilt before any row eval so the first
            // pressed tick is already suppressed.
            RebuildConsumedTriggerSources();
            if (QuietPassCount.Armed) _quietCount?.SubMark(QuietPassCount.Sub.Consumed);

            // Reset per-slot multi-source row evaluation tracking so
            // the new frame's first device pass triggers fresh cross-
            // device evaluation. Every multi-source row (Sum, Average,
            // AND, XOR, Custom, etc.) evaluates row.Sources once
            // across all devices; subsequent device passes in the
            // same frame skip rows already written.
            BeginFrameMultiSourceTracking();

            // Clear the per-slot raw touchpad-click flags; they're re-OR'd per device below.
            System.Array.Clear(SlotRawTouchpadClick, 0, SlotRawTouchpadClick.Length);
            // The steering resistance each slot's devices feed below.
            BeginSteeringResistancePass();

            // Snapshot settings into pre-allocated buffer (no LINQ allocation).
            int snapshotCount;
            lock (SettingsManager.UserSettings.SyncRoot)
            {
                if (_settingSnapshotBuffer.Length < settings.Count)
                    _settingSnapshotBuffer = new UserSetting[settings.Count];

                snapshotCount = 0;
                for (int i = 0; i < settings.Count; i++)
                    _settingSnapshotBuffer[snapshotCount++] = settings[i];
            }
            if (QuietPassCount.Armed) _quietCount?.SubMark(QuietPassCount.Sub.Frame);
            // The slots whose rows may be reused on this pass
            // (InputManager.SlotQuiet.cs).
            PrepareSlotSkips(snapshotCount);
            if (QuietPassCount.Armed) _quietCount?.SubMark(QuietPassCount.Sub.SlotSkips);

            // The bench meter's parts (PADFORGE_DIAG), compiled out without it.
            if (QuietPassCount.Armed) _quietCount?.Mark(QuietPassCount.Part.RowsSetup);

            for (int si = 0; si < snapshotCount; si++)
            {
                var us = _settingSnapshotBuffer[si];
                // A quiet pure slot keeps what its rows last wrote, which is
                // what they would write again. Under the shadow they run, and
                // what they write is compared with it.
                if ((uint)us.MapTo < MaxPads && _slotSkip[us.MapTo])
                {
                    if (!StillSkips(us)) _slotSkip[us.MapTo] = false;
                    else if (!SlotShadow)
                    {
                        KeepSteeringResistance(us.MapTo);
                        continue;
                    }
                    else KeepForShadow(us);
                }
                try
                {
                    // Find the device for this setting.
                    UserDevice ud = FindFirstDeviceByInstanceGuid(us.InstanceGuid);
                    if (ud == null)
                    {
                        NeutralizeOutputStates(us);
                        continue;
                    }
                    // Device exists but input temporarily unavailable — keep
                    // last valid OutputState to prevent transient zero glitches
                    // (e.g. output controller reading during state refresh).
                    // An online device with no input yet keeps the slot's
                    // steering resistance as it keeps its output states. An
                    // offline one feeds the slot nothing, as a removed one.
                    if (!ud.IsOnline || ud.InputState == null)
                    {
                        if (ud.IsOnline) KeepSteeringResistance(us.MapTo);
                        continue;
                    }

                    // Get the PadSetting with mapping rules.
                    PadSetting ps = us.GetPadSetting();
                    if (ps == null)
                        continue;

                    // Map the input state to a gamepad. Phase 1c-2 routes
                    // descriptor reading through MappingSet when one is
                    // available for this slot; tuning still comes from
                    // PadSetting until Phase 1c-3.
                    int slotIndex = us.MapTo;
                    MappingSet ms = (slotIndex >= 0 && slotIndex < SettingsManager.SlotMappingSets.Length)
                        ? SettingsManager.SlotMappingSets[slotIndex]
                        : null;
                    Gamepad rawMapped;
                    if (QuietPassCount.Armed) _quietCount?.Mark(QuietPassCount.Part.MapRows);
                    if (ms != null && ms.Rows != null && ms.Rows.Count > 0)
                    {
                        us.OutputState = MapInputToGamepadFromMappingSet(
                            ud.InputState, ms, us.InstanceGuidString, ps, slotIndex, out rawMapped);
                    }
                    else
                    {
                        us.OutputState = MapInputToGamepad(ud.InputState, ps,
                            us.InstanceGuidString, slotIndex, out rawMapped);
                    }
                    us.RawMappedState = rawMapped;
                    if (QuietPassCount.Armed) _quietCount?.Mark(QuietPassCount.Part.RowsGamepad);

                    // Raw physical touchpad click (SDL_GAMEPAD_BUTTON_TOUCHPAD = Buttons[16],
                    // or the pad's own click on a program's device whose button 16 is its own),
                    // OR'd into the per-slot flag for the InputReactive lightbar so the press
                    // flashes regardless of virtual-controller type or click mapping. Done here
                    // (not via TouchpadOutputState) because that's only computed for PlayStation
                    // slots and reflects the click's mapping, not the physical press.
                    if (slotIndex >= 0 && slotIndex < MaxPads)
                    {
                        if (ud.InputState.FirstPadClicked)
                            SlotRawTouchpadClick[slotIndex] = true;
                    }

                    // Steering at-lock haptic feedback (#94). The MappingSet eval above
                    // updated this frame's lock state; fire the opt-in channels now.
                    if (ms != null && ms.Rows != null && ms.Rows.Count > 0)
                        ApplySteeringLockFeedback(ms, slotIndex, ps, ud);

                    // All non-gamepad output paths route per-target descriptor
                    // reads through the per-VC MappingSet when a Base-layer row
                    // exists (multi-source, combine-mode, Custom-formula aware).
                    // ps + the legacy single-source PadSetting fields stay live
                    // as the fallback for configs that haven't been resaved
                    // since the multi-source UI shipped.
                    string deviceGuidStr = us.InstanceGuidString;

                    // For custom Extended slots, also produce the raw Extended output state.
                    int slot = slotIndex;
                    if (slot >= 0 && slot < MaxPads &&
                        SlotControllerTypes[slot] is VirtualControllerType.Extended
                            or VirtualControllerType.Nintendo &&
                        SlotRawHidSurface[slot])
                    {
                        var cfg = SlotCustomLayouts[slot];
                        // Build into the poll-owned scratch, publish a fresh
                        // instance only on content change: published arrays
                        // are read cross-thread by the UI (Combined aliases
                        // them), so they must stay immutable after publish.
                        // Idle slots allocate nothing.
                        EnsureRawShape(ref us.RawHidScratch, cfg);
                        MapInputToExtendedRaw(ref us.RawHidScratch,
                            ud.InputState, ps, cfg, ms, deviceGuidStr, slot);
                        if (!RawContentEquals(in us.RawHidScratch, us.RawHidOutputState))
                            us.RawHidOutputState = RawCopyOf(in us.RawHidScratch);
                    }

                    // For MIDI slots, produce the raw MIDI output state.
                    if (slot >= 0 && slot < MaxPads &&
                        SlotControllerTypes[slot] == VirtualControllerType.Midi)
                    {
                        var mc = _midiConfigs[slot];
                        if (mc != null)
                        {
                            // Same scratch/publish-on-change contract as the
                            // Extended raw map above.
                            EnsureMidiShape(ref us.MidiRawScratch, mc.CcCount, mc.NoteCount);
                            MapInputToMidiRaw(ref us.MidiRawScratch,
                                ud.InputState, ps, mc.CcCount, mc.NoteCount,
                                ms, deviceGuidStr, slot);
                            if (!MidiContentEquals(in us.MidiRawScratch, us.MidiRawOutputState))
                                us.MidiRawOutputState = new MidiRawState
                                {
                                    CcValues = (byte[])us.MidiRawScratch.CcValues.Clone(),
                                    Notes = (bool[])us.MidiRawScratch.Notes.Clone(),
                                };
                        }
                    }

                    // For KeyboardMouse slots, produce the raw KBM output state.
                    if (slot >= 0 && slot < MaxPads &&
                        SlotControllerTypes[slot] == VirtualControllerType.KeyboardMouse)
                    {
                        // The slot's surface mode drops the half it does not
                        // drive (#408). Gated here, at the one place the raw
                        // state leaves the mapper, so every mouse lane is
                        // covered and not just the ones in the button loop.
                        var kbmSurfaces = _kbmConfigs[slot];
                        us.KbmRawOutputState = MapInputToKbmRaw(
                            ud.InputState, ps, ms, deviceGuidStr, slot)
                            .WithSurfaces(
                                kbmSurfaces == null || kbmSurfaces.KeyboardEnabled,
                                kbmSurfaces == null || kbmSurfaces.MouseEnabled);
                    }

                    // For Vr slots, produce the raw VR output state.
                    if (slot >= 0 && slot < MaxPads &&
                        SlotControllerTypes[slot] == VirtualControllerType.Vr)
                    {
                        us.VrRawOutputState = MapInputToVrRaw(
                            ud.InputState, ps, ms, deviceGuidStr, slot);
                    }

                    // The Motion Pitch, Yaw and Roll rows (#475), stamped with
                    // this pass so Step 4 drops a device that stops answering.
                    if (slot >= 0 && slot < MaxPads && _motionRowsActive[slot])
                        us.MotionRowsOutputState = EvaluateMotionRows(ud.InputState, ms, deviceGuidStr, slot);

                    // The button pressure rows (discussion #476) on a slot
                    // whose preset carries them.
                    if (PressureRowsActive(slot, ms))
                        us.PressureOutputState = EvaluatePressureRows(ud.InputState, ms, deviceGuidStr, slot);

                    // Touchpad state for every slot whose wire carries a
                    // touch surface: PlayStation, and the Valve frames on
                    // the raw surface (finger 0 rides the left pad, finger 1
                    // the right, the split ValveReportPackers.Pads makes).
                    // Gated on PlayStation alone this left every Valve
                    // packer a zeroed touchpad, so no pad on a virtual Deck
                    // or Steam Controller could ever be touched.
                    if (slot >= 0 && slot < MaxPads && SlotCarriesTouchpad(slot))
                    {
                        us.TouchpadOutputState = MapInputToTouchpad(
                            ud.InputState, ps, us.TouchpadOutputState,
                            ms, deviceGuidStr, slot);
                    }
                    if (QuietPassCount.Armed) _quietCount?.Mark(QuietPassCount.Part.RowsLanes);
                }
                catch (Exception ex)
                {
                    // Don't zero OutputState. Keep last valid state to prevent
                    // transient glitches from propagating through the pipeline.
                    // The steering resistance keeps its value the same way.
                    KeepSteeringResistance(us.MapTo);
                    RaiseDeviceError($"Error mapping device {us.InstanceGuid}", ex);
                }
            }

            FinishSlotSkips(snapshotCount);
            PublishSteeringResistance();

            // Disarm the memo so nothing that runs on this thread after the
            // pass (Step 4 macros, SOCD, tests driving eval helpers directly)
            // can observe entries from a finished pass. The only path that
            // skips this is an uncaught throw above, and the next pass's
            // BeginDeviceStateMemo clears before arming anyway.
            EndDeviceStateMemo();
        }

        // ─────────────────────────────────────────────
        //  Mapping engine
        // ─────────────────────────────────────────────

        /// <summary>
        /// Maps a <see cref="CustomInputState"/> to a <see cref="Gamepad"/> using
        /// the mapping rules defined in a <see cref="PadSetting"/>.
        /// </summary>
        /// <param name="state">The device's current input state.</param>
        /// <param name="ps">The PadSetting containing mapping rules.</param>
        /// <param name="deviceGuid">Instance GUID of the device being mapped;
        /// stamped on the synthetic sources the engine-owned delegation
        /// builds so per-device tuning / debounce state keys correctly.</param>
        /// <param name="slotIndex">Slot the mapping evaluates for; carries
        /// per-(device, slot) tuning into the engine-owned evaluators.</param>
        /// <returns>A populated Gamepad struct.</returns>
        private static Gamepad MapInputToGamepad(CustomInputState state, PadSetting ps,
            string deviceGuid, int slotIndex, out Gamepad rawMapped)
        {
            rawMapped = default;
            var gp = new Gamepad();
            int gt = TryParseIntStatic(ps.AxisToButtonThreshold, 50);

            // ── Buttons ──
            if (MapToButtonPressed(state, ps.ButtonA, deviceGuid, slotIndex, TryParseIntStatic(ps.GetMappingDeadZone("ButtonA"), 0), gt, ps.GetMappingBidirectional("ButtonA") == "1"))
                gp.SetButton(Gamepad.A, true);
            if (MapToButtonPressed(state, ps.ButtonB, deviceGuid, slotIndex, TryParseIntStatic(ps.GetMappingDeadZone("ButtonB"), 0), gt, ps.GetMappingBidirectional("ButtonB") == "1"))
                gp.SetButton(Gamepad.B, true);
            if (MapToButtonPressed(state, ps.ButtonX, deviceGuid, slotIndex, TryParseIntStatic(ps.GetMappingDeadZone("ButtonX"), 0), gt, ps.GetMappingBidirectional("ButtonX") == "1"))
                gp.SetButton(Gamepad.X, true);
            if (MapToButtonPressed(state, ps.ButtonY, deviceGuid, slotIndex, TryParseIntStatic(ps.GetMappingDeadZone("ButtonY"), 0), gt, ps.GetMappingBidirectional("ButtonY") == "1"))
                gp.SetButton(Gamepad.Y, true);

            if (MapToButtonPressed(state, ps.LeftShoulder, deviceGuid, slotIndex, TryParseIntStatic(ps.GetMappingDeadZone("LeftShoulder"), 0), gt, ps.GetMappingBidirectional("LeftShoulder") == "1"))
                gp.SetButton(Gamepad.LEFT_SHOULDER, true);
            if (MapToButtonPressed(state, ps.RightShoulder, deviceGuid, slotIndex, TryParseIntStatic(ps.GetMappingDeadZone("RightShoulder"), 0), gt, ps.GetMappingBidirectional("RightShoulder") == "1"))
                gp.SetButton(Gamepad.RIGHT_SHOULDER, true);

            if (MapToButtonPressed(state, ps.ButtonBack, deviceGuid, slotIndex, TryParseIntStatic(ps.GetMappingDeadZone("ButtonBack"), 0), gt, ps.GetMappingBidirectional("ButtonBack") == "1"))
                gp.SetButton(Gamepad.BACK, true);
            if (MapToButtonPressed(state, ps.ButtonStart, deviceGuid, slotIndex, TryParseIntStatic(ps.GetMappingDeadZone("ButtonStart"), 0), gt, ps.GetMappingBidirectional("ButtonStart") == "1"))
                gp.SetButton(Gamepad.START, true);

            if (MapToButtonPressed(state, ps.LeftThumbButton, deviceGuid, slotIndex, TryParseIntStatic(ps.GetMappingDeadZone("LeftThumbButton"), 0), gt, ps.GetMappingBidirectional("LeftThumbButton") == "1"))
                gp.SetButton(Gamepad.LEFT_THUMB, true);
            if (MapToButtonPressed(state, ps.RightThumbButton, deviceGuid, slotIndex, TryParseIntStatic(ps.GetMappingDeadZone("RightThumbButton"), 0), gt, ps.GetMappingBidirectional("RightThumbButton") == "1"))
                gp.SetButton(Gamepad.RIGHT_THUMB, true);

            if (MapToButtonPressed(state, ps.ButtonGuide, deviceGuid, slotIndex, TryParseIntStatic(ps.GetMappingDeadZone("ButtonGuide"), 0), gt, ps.GetMappingBidirectional("ButtonGuide") == "1"))
                gp.SetButton(Gamepad.GUIDE, true);

            // Xbox Series Share button — sits outside the 16-bit Buttons
            // mask. HM drops the bit on profiles whose descriptor doesn't
            // declare button 13, so always-mapping is safe even if the
            // active profile isn't Xbox Series.
            if (MapToButtonPressed(state, ps.ButtonShare, deviceGuid, slotIndex, TryParseIntStatic(ps.GetMappingDeadZone("ButtonShare"), 0), gt, ps.GetMappingBidirectional("ButtonShare") == "1"))
                gp.Share = true;

            // DualSense mic mute + Edge paddles / Fn, same posture as
            // Share: outside the 16-bit mask, mapped unconditionally
            // because the packers only raise wire bits that exist on the
            // active profile's report and HM drops undeclared bits.
            if (MapToButtonPressed(state, ps.ButtonMute, deviceGuid, slotIndex, TryParseIntStatic(ps.GetMappingDeadZone("ButtonMute"), 0), gt, ps.GetMappingBidirectional("ButtonMute") == "1"))
                gp.MicMute = true;
            if (MapToButtonPressed(state, ps.LeftPaddle, deviceGuid, slotIndex, TryParseIntStatic(ps.GetMappingDeadZone("LeftPaddle"), 0), gt, ps.GetMappingBidirectional("LeftPaddle") == "1"))
                gp.LeftPaddle = true;
            if (MapToButtonPressed(state, ps.RightPaddle, deviceGuid, slotIndex, TryParseIntStatic(ps.GetMappingDeadZone("RightPaddle"), 0), gt, ps.GetMappingBidirectional("RightPaddle") == "1"))
                gp.RightPaddle = true;
            if (MapToButtonPressed(state, ps.LeftFunction, deviceGuid, slotIndex, TryParseIntStatic(ps.GetMappingDeadZone("LeftFunction"), 0), gt, ps.GetMappingBidirectional("LeftFunction") == "1"))
                gp.LeftFunction = true;
            if (MapToButtonPressed(state, ps.RightFunction, deviceGuid, slotIndex, TryParseIntStatic(ps.GetMappingDeadZone("RightFunction"), 0), gt, ps.GetMappingBidirectional("RightFunction") == "1"))
                gp.RightFunction = true;

            // ── D-Pad ──
            // Individual direction mappings take priority. Only fall back to
            // the combined DPad descriptor if no individual directions are set.
            bool hasIndividualDPad = !string.IsNullOrEmpty(ps.DPadUp)
                                 || !string.IsNullOrEmpty(ps.DPadDown)
                                 || !string.IsNullOrEmpty(ps.DPadLeft)
                                 || !string.IsNullOrEmpty(ps.DPadRight);

            if (hasIndividualDPad)
            {
                if (MapToButtonPressed(state, ps.DPadUp, deviceGuid, slotIndex, TryParseIntStatic(ps.GetMappingDeadZone("DPadUp"), 0), gt, ps.GetMappingBidirectional("DPadUp") == "1"))
                    gp.SetButton(Gamepad.DPAD_UP, true);
                if (MapToButtonPressed(state, ps.DPadDown, deviceGuid, slotIndex, TryParseIntStatic(ps.GetMappingDeadZone("DPadDown"), 0), gt, ps.GetMappingBidirectional("DPadDown") == "1"))
                    gp.SetButton(Gamepad.DPAD_DOWN, true);
                if (MapToButtonPressed(state, ps.DPadLeft, deviceGuid, slotIndex, TryParseIntStatic(ps.GetMappingDeadZone("DPadLeft"), 0), gt, ps.GetMappingBidirectional("DPadLeft") == "1"))
                    gp.SetButton(Gamepad.DPAD_LEFT, true);
                if (MapToButtonPressed(state, ps.DPadRight, deviceGuid, slotIndex, TryParseIntStatic(ps.GetMappingDeadZone("DPadRight"), 0), gt, ps.GetMappingBidirectional("DPadRight") == "1"))
                    gp.SetButton(Gamepad.DPAD_RIGHT, true);
            }
            else
            {
                // Legacy/combined: extract all 4 directions from a single POV hat.
                MapDPadFromPov(state, ps.DPad, ref gp, deviceGuid, slotIndex);
            }

            // ── Triggers ──
            gp.LeftTrigger = MapToTrigger(state, ps.LeftTrigger, deviceGuid, slotIndex);
            gp.RightTrigger = MapToTrigger(state, ps.RightTrigger, deviceGuid, slotIndex);

            // ── Thumbsticks ──
            gp.ThumbLX = MapToThumbAxisWithNeg(state, ps.LeftThumbAxisX, ps.LeftThumbAxisXNeg, deviceGuid, slotIndex);
            gp.ThumbLY = NegateAxis(MapToThumbAxisWithNeg(state, ps.LeftThumbAxisY, ps.LeftThumbAxisYNeg, deviceGuid, slotIndex));
            gp.ThumbRX = MapToThumbAxisWithNeg(state, ps.RightThumbAxisX, ps.RightThumbAxisXNeg, deviceGuid, slotIndex);
            gp.ThumbRY = NegateAxis(MapToThumbAxisWithNeg(state, ps.RightThumbAxisY, ps.RightThumbAxisYNeg, deviceGuid, slotIndex));

            // Snapshot raw mapped state (after axis selection, before DZ processing)
            // for the UI preview so it can apply its own pipeline without double-processing.
            rawMapped = gp;

            ApplyPadSettingTuning(ref gp, ps, slotIndex);
            return gp;
        }

        /// <summary>
        /// Issue #61 multi-source/shift Phase 1c-2 entry point. Reads
        /// descriptors from a per-VC <see cref="MappingSet"/> instead of
        /// the legacy per-(VC × Device) <see cref="PadSetting"/> mapping
        /// fields. Per-source <c>DeviceGuid</c> filters which row sources
        /// contribute on this pass; sources for other devices are ignored
        /// here and contribute via Step 4's cross-device combine. Tuning
        /// (deadzones, curves, center offsets) still comes from
        /// <paramref name="ps"/> until Phase 1c-3 moves them to
        /// <see cref="DeviceTuning"/>.
        /// </summary>
        private static Gamepad MapInputToGamepadFromMappingSet(
            CustomInputState state,
            MappingSet mappingSet,
            string thisDeviceGuid,
            PadSetting ps,
            int slotIndex,
            out Gamepad rawMapped)
        {
            rawMapped = default;
            var gp = new Gamepad();

            int gt = TryParseIntStatic(ps?.AxisToButtonThreshold, 50);
            ApplyMappingSetToGamepad(state, mappingSet, thisDeviceGuid, gt, slotIndex, ref gp);

            rawMapped = gp;
            ApplyPadSettingTuning(ref gp, ps, slotIndex);
            return gp;
        }



        /// <summary>
        /// Applies the per-(VC × Device) tuning shared by both Step 3
        /// paths: trigger deadzones / curves, stick center offsets,
        /// stick deadzones / curves / shape. Today these read from
        /// <see cref="PadSetting"/>; Phase 1c-3 will move them to
        /// <see cref="DeviceTuning"/> while keeping this signature.
        /// <paramref name="slotIndex"/> keys the Workshop deadzone-shape
        /// overlay (v18); -1 keeps the plain PadSetting read.
        /// </summary>
        private static void ApplyPadSettingTuning(ref Gamepad gp, PadSetting ps, int slotIndex = -1)
        {
            if (ps == null) return;

            // ── Trigger deadzones ──
            gp.LeftTrigger = ApplyTriggerDeadZone(gp.LeftTrigger,
                TryParseDoubleStatic(ps.LeftTriggerDeadZone, 0),
                TryParseDoubleStatic(ps.LeftTriggerAntiDeadZone, 0),
                TryParseDoubleStatic(ps.LeftTriggerMaxRange, 100),
                Common.CurveLut.GetOrBuild(ps.LeftTriggerSensitivityCurve));
            gp.RightTrigger = ApplyTriggerDeadZone(gp.RightTrigger,
                TryParseDoubleStatic(ps.RightTriggerDeadZone, 0),
                TryParseDoubleStatic(ps.RightTriggerAntiDeadZone, 0),
                TryParseDoubleStatic(ps.RightTriggerMaxRange, 100),
                Common.CurveLut.GetOrBuild(ps.RightTriggerSensitivityCurve));

            // ── Center offsets (applied before deadzone) ──
            int offLX = CenterOffsetRaw(TryParseDoubleStatic(ps.LeftThumbCenterOffsetX, 0));
            int offLY = CenterOffsetRaw(TryParseDoubleStatic(ps.LeftThumbCenterOffsetY, 0));
            int offRX = CenterOffsetRaw(TryParseDoubleStatic(ps.RightThumbCenterOffsetX, 0));
            int offRY = CenterOffsetRaw(TryParseDoubleStatic(ps.RightThumbCenterOffsetY, 0));
            gp.ThumbLX = ApplyCenterOffset(gp.ThumbLX, offLX);
            gp.ThumbLY = ApplyCenterOffset(gp.ThumbLY, offLY);
            gp.ThumbRX = ApplyCenterOffset(gp.ThumbRX, offRX);
            gp.ThumbRY = ApplyCenterOffset(gp.ThumbRY, offRY);

            // ── Circular reshaping (#174): warp the measured boundary, seen
            //    from the offset center, onto a unit circle BEFORE the dead
            //    zone, so the dead-zone and curve chain below operates on
            //    circle-true values at every angle. Null LUT (no calibration)
            //    is a no-op. ──
            Common.StickBoundary.Reshape(ref gp.ThumbLX, ref gp.ThumbLY,
                Common.StickBoundary.GetOrBuild(ps.LeftThumbBoundaryMap, offLX, offLY));
            Common.StickBoundary.Reshape(ref gp.ThumbRX, ref gp.ThumbRY,
                Common.StickBoundary.GetOrBuild(ps.RightThumbBoundaryMap, offRX, offRY));


            // ── Dead zones ──
            ApplyDeadZone(ref gp.ThumbLX, ref gp.ThumbLY,
                TryParseDoubleStatic(ps.LeftThumbDeadZoneX, 0),
                TryParseDoubleStatic(ps.LeftThumbDeadZoneY, 0),
                TryParseDoubleStatic(ps.LeftThumbAntiDeadZoneX, 0),
                TryParseDoubleStatic(ps.LeftThumbAntiDeadZoneY, 0),
                TryParseDoubleStatic(ps.LeftThumbLinear, 0),
                TryParseDoubleStatic(ps.LeftThumbMaxRangeX, 100),
                TryParseDoubleStatic(ps.LeftThumbMaxRangeY, 100),
                TryParseDoubleStatic(ps.LeftThumbMaxRangeXNeg, TryParseDoubleStatic(ps.LeftThumbMaxRangeX, 100)),
                TryParseDoubleStatic(ps.LeftThumbMaxRangeYNeg, TryParseDoubleStatic(ps.LeftThumbMaxRangeY, 100)),
                Common.CurveLut.GetOrBuild(ps.LeftThumbSensitivityCurveX),
                Common.CurveLut.GetOrBuild(ps.LeftThumbSensitivityCurveY),
                ResolveThumbDeadZoneShape(slotIndex, left: true, ps));

            ApplyDeadZone(ref gp.ThumbRX, ref gp.ThumbRY,
                TryParseDoubleStatic(ps.RightThumbDeadZoneX, 0),
                TryParseDoubleStatic(ps.RightThumbDeadZoneY, 0),
                TryParseDoubleStatic(ps.RightThumbAntiDeadZoneX, 0),
                TryParseDoubleStatic(ps.RightThumbAntiDeadZoneY, 0),
                TryParseDoubleStatic(ps.RightThumbLinear, 0),
                TryParseDoubleStatic(ps.RightThumbMaxRangeX, 100),
                TryParseDoubleStatic(ps.RightThumbMaxRangeY, 100),
                TryParseDoubleStatic(ps.RightThumbMaxRangeXNeg, TryParseDoubleStatic(ps.RightThumbMaxRangeX, 100)),
                TryParseDoubleStatic(ps.RightThumbMaxRangeYNeg, TryParseDoubleStatic(ps.RightThumbMaxRangeY, 100)),
                Common.CurveLut.GetOrBuild(ps.RightThumbSensitivityCurveX),
                Common.CurveLut.GetOrBuild(ps.RightThumbSensitivityCurveY),
                ResolveThumbDeadZoneShape(slotIndex, left: false, ps));
        }

        /// <summary>Test seam for <see cref="EnsureRawShape"/>, so a guard
        /// test can size a RawHidState the way Step 3 does.</summary>
        internal static void EnsureRawShapeForTest(ref RawHidState raw, CustomControllerLayout cfg)
            => EnsureRawShape(ref raw, cfg);

        /// <summary>The highest Speed the Mouse Movement and Scroll Wheel
        /// cards take (<see cref="PadForge.ViewModels.StickConfigItem.Sensitivity"/>).
        /// A higher one in an edited file counts as this.</summary>
        internal const double MaxKbmStickSpeed = 5.0;

        /// <summary>Per-stick speed multiplier for the KEYBOARD AND MOUSE
        /// lane only, called from <see cref="MapInputToKbmRaw"/>: stick 0 is
        /// mouse movement (MouseDeltaX/Y) and stick 1 is the scroll wheel
        /// (ScrollDelta, ScrollDeltaH). Both are rate outputs, so a multiplier
        /// is the natural control: a full push at Speed 2 is 65534, and the
        /// mouse moves twice as fast as at Speed 1. A gamepad stick has a
        /// fixed full scale instead, and its per-axis response curves own the
        /// shaping.
        ///
        /// <para>Deliberately NOT called from MapInputToExtendedRaw. That
        /// function serves Extended and Nintendo raw-HID slots, whose sticks
        /// are absolute-position gamepad sticks. A first cut of this change
        /// put the call there by mistake, which scaled exactly the sticks the
        /// owner had ruled out while still leaving the KBM rate outputs
        /// untouched.</para></summary>
        internal static int ApplyKbmStickSpeed(short value, double sens)
            => sens <= 0 || Math.Abs(sens - 1.0) < 1e-6 ? value : (int)(value * Math.Min(sens, MaxKbmStickSpeed));

        /// <summary>Effective per-thumb deadzone shape: the device
        /// PadSetting's own shape, which the Dead Zone Shape control
        /// edits.</summary>
        private static DeadZoneShape ResolveThumbDeadZoneShape(int slotIndex, bool left, PadSetting ps)
        {
            // No Workshop overlay here any more. An import's deadzone
            // shape is folded into this PadSetting when the device is
            // assigned (WorkshopTuningApplier), so the user's own Dead
            // Zone Shape control is the single source of truth. Reading
            // the slot stamp first meant editing that control did
            // nothing on an imported profile, silently.
            return ParseDeadZoneShape(left ? ps.LeftThumbDeadZoneShape : ps.RightThumbDeadZoneShape);
        }

        /// <summary>
        /// Negates a signed short axis value. Clamps short.MinValue to short.MaxValue
        /// to avoid overflow (since -(-32768) overflows short).
        /// Used to correct Y-axis orientation: the unsigned pipeline produces 0=up
        /// which maps to negative signed values, but XInput convention is positive Y = up.
        /// </summary>
        private static short NegateAxis(short value)
            => value == short.MinValue ? short.MaxValue : (short)-value;

        // ─────────────────────────────────────────────
        //  Mapping descriptor parser
        // ─────────────────────────────────────────────

        /// <summary>
        /// Parsing result for a PadSetting mapping descriptor string.
        /// </summary>
        private struct MappingDescriptor
        {
            public MapType Type;
            public int Index;
            public bool Inverted;
            public bool HalfAxis;
            public string PovDirection; // "Up", "Down", "Left", "Right" (for POV)
            public bool IsValid;
        }

        /// <summary>
        /// Parses a mapping descriptor string like "Button 0", "Axis 1", "IHAxis 2",
        /// "POV 0 Up", "Slider 0" into its components. Memoized: descriptors
        /// are immutable config vocabulary, so the parse is a pure function
        /// of the string, and the legacy grid re-parses ~30 fields per
        /// device per poll on un-resaved configs. Capped so a pathological
        /// config cannot grow the cache unbounded; past the cap the parse
        /// runs uncached.
        /// </summary>
        private const int DescriptorCacheCap = 4096;
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<
            string, MappingDescriptor> _descriptorCache = new();

        private static MappingDescriptor ParseDescriptor(string descriptor)
        {
            if (string.IsNullOrWhiteSpace(descriptor) || descriptor == "0")
                return default;
            if (_descriptorCache.TryGetValue(descriptor, out var cached))
                return cached;
            var result = ParseDescriptorCore(descriptor);
            if (_descriptorCache.Count < DescriptorCacheCap)
                _descriptorCache[descriptor] = result;
            return result;
        }

        /// <summary>'|' OR-descriptor split memo: legacy composed
        /// descriptors re-split per poll on un-resaved configs. Parts are
        /// pre-trimmed (every consumer immediately Trim()ed the raw
        /// parts); empties are KEPT so "A||B" evaluates the same three
        /// legs it always has. Same cap discipline as the descriptor
        /// cache above.</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<
            string, string[]> _pipePartsCache = new();

        private static string[] PipePartsCached(string descriptor)
        {
            if (_pipePartsCache.TryGetValue(descriptor, out var parts)) return parts;
            parts = descriptor.Split('|');
            for (int i = 0; i < parts.Length; i++) parts[i] = parts[i].Trim();
            if (_pipePartsCache.Count < DescriptorCacheCap)
                _pipePartsCache[descriptor] = parts;
            return parts;
        }

        private static MappingDescriptor ParseDescriptorCore(string descriptor)
        {
            var result = new MappingDescriptor();

            string s = PadForge.Engine.Common.Mapping.SourceCoercion.StripLegacyPrefix(descriptor.Trim(), out bool inverted, out bool halfAxis);
            result.Inverted = inverted;
            result.HalfAxis = halfAxis;

            // Split remaining into parts.
            string[] parts = s.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
                return result;

            // Parse type.
            string typeName = parts[0].ToLowerInvariant();
            switch (typeName)
            {
                case "axis":
                    result.Type = MapType.Axis;
                    break;
                case "button":
                    result.Type = MapType.Button;
                    break;
                case "slider":
                    result.Type = MapType.Slider;
                    break;
                case "pov":
                    result.Type = MapType.POV;
                    break;
                default:
                    return result;
            }

            // Parse index.
            if (!int.TryParse(parts[1], out int index))
                return result;

            result.Index = index;

            // Parse POV direction if present.
            if (result.Type == MapType.POV && parts.Length >= 3)
            {
                result.PovDirection = parts[2];
            }

            result.IsValid = true;
            return result;
        }

        // ─────────────────────────────────────────────
        //  Button mapping
        // ─────────────────────────────────────────────

        /// <summary>
        /// Maps a descriptor (or pipe-separated list of descriptors) to a boolean button press.
        /// Multiple descriptors are OR'd: if ANY source is active, the button is pressed.
        /// 
        /// For buttons: returns true if the button is pressed.
        /// For axes: returns true if the axis exceeds a threshold (75%).
        /// For POV: returns true if the POV matches the specified direction.
        /// 
        /// Examples:
        ///   "Button 0"             → single source
        ///   "Button 0|Button 5"    → pressed if either Button 0 OR Button 5 is pressed
        ///   "Button 3|Axis 2"      → pressed if Button 3 is pressed OR Axis 2 exceeds threshold
        /// </summary>
        private static bool MapToButtonPressed(CustomInputState state, string descriptor,
            string deviceGuid, int slotIndex,
            int deadZonePercent = 0, int globalThresholdPercent = 50, bool bidirectional = false)
        {
            if (string.IsNullOrWhiteSpace(descriptor))
                return false;

            // Support multiple descriptors separated by '|' (OR logic).
            if (descriptor.Contains('|'))
            {
                foreach (string part in PipePartsCached(descriptor))
                {
                    if (MapToButtonPressedSingle(state, part, deviceGuid, slotIndex, deadZonePercent, globalThresholdPercent, bidirectional))
                        return true;
                }
                return false;
            }

            return MapToButtonPressedSingle(state, descriptor, deviceGuid, slotIndex, deadZonePercent, globalThresholdPercent, bidirectional);
        }

        // ── Wii pointer modes (issue #203) ──────────────

        // FPS Mouse constants, grounded in the Touchmote lineage
        // (Suegrini-4IR MouseHandler.cs): circular deadzone 0.021 of the
        // margin half-range = 0.042 in the [-1..+1] aim range, and the
        // three-segment response curve 0.65x / x-0.14 / 1.56x-0.56 with
        // breakpoints 0.4 and 0.75 (continuous, reaches 1 at 1). The
        // delta-accel and region-easing stacks are deliberate v2 tuning.
        private const float FpsAimDeadzone = 0.042f;

        /// <summary>The lineage's three-segment fpsmouse response curve on a
        /// deadzone-normalized magnitude in [0..1]. Shared with the unit
        /// tests.</summary>
        internal static float FpsResponseCurve(float n)
        {
            if (n <= 0f) return 0f;
            if (n <= 0.4f) return 0.65f * n;
            if (n <= 0.75f) return n - 0.14f;
            return Math.Min(1f, 1.56f * n - 0.56f);
        }

        /// <summary>Aspect-region half-extents for a border mode on a screen
        /// (Ryochan7 ScreenPositionCalculator.cs:760-797): pillarbox when the
        /// screen is wider than the target (dead band on X), letterbox when
        /// narrower (dead band on Y), full extent on the matching axis.
        /// Returned in normalized [0..1] screen space. Shared with the unit
        /// tests.</summary>
        internal static (float HalfW, float HalfH) ComputeAspectRegion(
            float screenW, float screenH, float targetAspect)
        {
            float sourceAspect = screenW / screenH;
            if (sourceAspect > targetAspect)
            {
                float dead = (1f - targetAspect / sourceAspect) * 0.5f;
                return (0.5f - dead, 0.5f);
            }
            else
            {
                float dead = (1f - sourceAspect / targetAspect) * 0.5f;
                return (0.5f, 0.5f - dead);
            }
        }

        /// <summary>Border-mode transform on one region-space aim point
        /// (region space: [-1..+1] per axis spans the region). Inside the
        /// region the point passes through; outside it pins to the border
        /// along the ray from the region center through the aim point
        /// (max-norm scale, equivalent to the lineage's atan2 edge
        /// intersection). Shared with the unit tests.</summary>
        internal static (float Rx, float Ry, bool Inside) TransformBorderAim(float rx, float ry)
        {
            float m = Math.Max(Math.Abs(rx), Math.Abs(ry));
            if (m <= 1f) return (rx, ry, true);
            float s = 1f / m;
            return (rx * s, ry * s, false);
        }

        /// <summary>Applies the per-(device, slot) Wii pointer mode (issue
        /// #203) to the KBM pointer lanes after Step 3 evaluated them.
        /// Mouse (0) is a no-op. FpsMouse (1) converts the absolute aim
        /// into relative velocity on the existing delta lane. Mouse43 /
        /// Mouse169 (2/3) confine the absolute cursor to an aspect region
        /// of the primary screen, pinning to the region border along the
        /// aim direction while tracked aim is outside the region. Sight
        /// loss drives nothing, so the cursor freezes at its last driven
        /// position: the same Touchmote lastPos idiom plain Mouse mode
        /// ships (ScreenPositionCalculator.cs:153-160 returns lastPos on
        /// !foundMidpoint; KeyboardMouseVirtualController.cs:112-124). A
        /// deliberate off-screen flick still parks the cursor ON the
        /// border, because live samples ride it there through
        /// TransformBorderAim before tracking dies. The rejected
        /// alternative (project the remembered aim to the border on loss,
        /// Ryochan7 lightbar MouseHandler.cs:1069-1130) assumes lightgun
        /// geometry where tracking outlives the calibrated bounds; on this
        /// hardware it snapped the cursor border-ward whenever tracking
        /// ended inside the region, and oscillated on boundary dot flicker
        /// (owner bench, 2026-07-11).</summary>
        internal static void ApplyPointerMode(ref KbmRawState raw,
            string thisDeviceGuid, int slotIndex, bool irPointerDrivesMouse,
            bool irDroveMouseX, bool irDroveMouseY)
        {
            if (!irPointerDrivesMouse)
                return;

            var pm = PadForge.Engine.Common.Mapping.SourceCoercion.IrPointerModeProvider?
                .Invoke(thisDeviceGuid ?? "", slotIndex);
            int mode = pm?.mode ?? 0;
            if (mode == 0)
                return;

            if (mode == 1)
            {
                // FPS Mouse: aim offset from center becomes velocity on the
                // relative lane. The evaluated aim already carries the
                // Pointer group smoothing and per-source sensitivity (the
                // slot-scoped tuned read), and the KBM VC's sub-pixel
                // accumulator provides the lineage's remainder carry. The
                // speed knob is the lineage's pixels per 10 ms report, 35 by
                // default. What it comes to here is worked out below, where
                // the deflection is scaled.
                float ax = raw.MouseAbsValid && irDroveMouseX ? raw.MouseAbsX : 0f;
                float ay = raw.MouseAbsValid && irDroveMouseY ? raw.MouseAbsY : 0f;
                raw.MouseAbsX = 0f; raw.MouseAbsY = 0f; raw.MouseAbsValid = false;
                raw.MouseAbsXValid = raw.MouseAbsYValid = false;

                float mag = MathF.Sqrt(ax * ax + ay * ay);
                if (mag <= FpsAimDeadzone)
                {
                    // Only silence the axes IR owns: a mixed mapping (IR on
                    // one mouse axis, a stick on the other) keeps its
                    // stick-driven delta.
                    if (irDroveMouseX) raw.MouseDeltaX = 0;
                    if (irDroveMouseY) raw.MouseDeltaY = 0;
                    return;
                }
                float norm = Math.Min(1f, (mag - FpsAimDeadzone) / (1f - FpsAimDeadzone));
                float outMag = FpsResponseCurve(norm);
                float speed = Math.Clamp(pm?.fpsSpeed ?? 35f, 1f, 200f);
                // The deflection is a speed. The controller spends it over
                // its own pass length, 1200 px/s at full scale
                // (KeyboardMouseVirtualController.MouseStickPixels), so it
                // takes no pass length here: full scale times
                // (speed * 100 / 15) times the 1 ms reference pass, a form
                // written for a controller that moved 15 px a submit. Full
                // aim asks for 8 px/s for each unit of the speed knob at
                // every rate. Scaled by this pass's length as well, the
                // cursor's speed followed the rate: twice as fast at 500
                // passes a second as at 1000. Above a speed of 150 full aim
                // is past full scale, which this lane carries as it does for
                // a stick's Speed (ApplyKbmStickSpeed).
                float scale = outMag * 32767f * (speed * 100f / 15f)
                    * (float)PadForge.Engine.Common.Mapping.SourceCoercion.ReferencePassSeconds / mag;
                if (irDroveMouseX)
                    raw.MouseDeltaX = (int)(ax * scale);
                // The VC negates MouseDeltaY into screen-Y (positive = up
                // convention on the lane); aim Y is screen-aligned
                // (positive = down), so negate here for aim-down = cursor-down.
                if (irDroveMouseY)
                    raw.MouseDeltaY = -(int)(ay * scale);
                return;
            }

            // Border modes: confine the absolute cursor to the aspect region.
            // Sight loss = no drive = the cursor freezes where it was (see
            // the summary above). Checked before the screen query so the
            // freeze path stays pure.
            if (!raw.MouseAbsValid)
                return;

            float targetAspect = mode == 2 ? 4f / 3f : 16f / 9f;
            if (!PadForge.Services.CursorControlService.TryGetPrimarySize(out int scrW, out int scrH)
                || scrW <= 0 || scrH <= 0)
                return;
            var (halfW, halfH) = ComputeAspectRegion(scrW, scrH, targetAspect);
            if (halfW <= 0f || halfH <= 0f) return;

            // Screen-normalized aim [0..1] -> region space [-1..+1].
            float u = raw.MouseAbsX * 0.5f + 0.5f;
            float v = raw.MouseAbsY * 0.5f + 0.5f;
            float rx = (u - 0.5f) / halfW;
            float ry = (v - 0.5f) / halfH;

            var (px, py, _) = TransformBorderAim(rx, ry);
            float outU = 0.5f + px * halfW;
            float outV = 0.5f + py * halfH;
            raw.MouseAbsX = outU * 2f - 1f;
            raw.MouseAbsY = outV * 2f - 1f;
            raw.MouseAbsValid = true;
        }

        /// <summary>The mouse target's deflection combine, with gyro sources
        /// reading zero. They are counted once, on the rate lane, and a row
        /// mixing gyro with a stick still sums the stick here exactly as
        /// before.</summary>
        private static bool EvaluateMouseAxisWithoutGyro(
            CustomInputState state, MappingSet mappingSet, string thisDeviceGuid,
            int slotIndex, string targetName, out short value)
        {
            using (new PadForge.Engine.Common.Mapping.SourceCoercion.GyroMouseLaneScope(true))
            using (new PadForge.Engine.Common.Mapping.SourceCoercion.TouchMouseLaneScope(true))
                return TryEvaluateMappingSetBipolarAxis(
                    state, mappingSet, thisDeviceGuid, slotIndex, targetName, out value);
        }

        /// <summary>True while the row's Invert on Hold modifier flips it,
        /// read as EvaluateBipolarAxisRow reads it for the same mouse row: a
        /// row of several sources, or one whose value ignores the pass, takes
        /// an "(Any Device)" modifier across the slot. The rate lanes carry
        /// part of that row's value, so the flip reaches them too.</summary>
        private static bool LaneRowInverted(MappingRow row, CustomInputState state, string thisDeviceGuid, int slotIndex)
            => IsInvertOnHoldActive(row, state, thisDeviceGuid, slotIndex,
                CountContributingSources(row) > 1 || RowValueIgnoresThePass(row));

        /// <summary>One frame of a mouse row whose Average or formula reads
        /// motion: the gyro, a finger, a flick stick.</summary>
        private sealed class MouseRowMotion
        {
            public long Frame = -1;
            public MappingRow Row;
            /// <summary>The device whose pass read the row and sends
            /// <see cref="Counts"/>.</summary>
            public string Pass;
            /// <summary>Whether anything moved. With no motion the row is read
            /// as every other row is.</summary>
            public bool Moved;
            /// <summary>What the row sends as a deflection, where 1 is a stick
            /// at its end.</summary>
            public float Stick;
            /// <summary>What it sends as mouse counts, right and down
            /// positive.</summary>
            public float Counts;
            /// <summary>The value of each source without the motion, and the
            /// motion of each, where 1 is a gyro's turn of 500 degrees a
            /// second.</summary>
            public readonly System.Collections.Generic.List<float> Others = new(8), Motion = new(8);
            public readonly System.Collections.Generic.List<float> Values = new(8);
        }

        /// <summary>By slot, the Mouse X row and the Mouse Y row.</summary>
        private static readonly MouseRowMotion[,] _mouseRowMotion = new MouseRowMotion[MaxPads, 2];

        /// <summary>True for a mouse row that reads its motion beside its
        /// other sources. Strongest and Combined do not: their motion goes out
        /// on the lanes below and adds to what the other sources give, so the
        /// gyro aims while the stick turns.</summary>
        private static bool CombinesMotion(MappingRow row)
            => row.CombineMode is "Custom" or "Average" && CountContributingSources(row) > 1;

        /// <summary><para>Reads a mouse row whose Average or formula takes the
        /// motion in (<see cref="CombinesMotion"/>), and returns the counts it
        /// sends, right and down positive. In the row 1 is a stick at its end,
        /// or a gyro's turn of 500 degrees a second as on a stick row, and a
        /// faster turn reads above it.</para>
        /// <para>A stick at its end does not move the pointer at the speed of
        /// that turn. So the row's value goes out in two shares, each in the
        /// unit of the sources it came from (<see cref="SplitMouseRow"/>), and
        /// the sticks' share takes the row's place on the deflection lane
        /// (<see cref="MouseRowStick"/>).</para>
        /// <para>The first pass that comes to the row in a frame reads it with
        /// the motion of every device it names, which a formula compares side
        /// by side. That pass sends the counts, since the lanes sum the
        /// passes.</para></summary>
        private static float TickCombinedMouseRow(bool forX, CustomInputState state, MappingRow row,
            string thisDeviceGuid, int slotIndex)
        {
            if ((uint)slotIndex >= MaxPads) return 0f;
            var read = _mouseRowMotion[slotIndex, forX ? 0 : 1] ??= new MouseRowMotion();
            if (read.Frame != _stickTrimFrameSeq || !ReferenceEquals(read.Row, row))
            {
                read.Frame = _stickTrimFrameSeq;
                read.Row = row;
                read.Pass = thisDeviceGuid;
                read.Moved = ReadMouseRowMotion(read, forX, state, thisDeviceGuid, slotIndex);
            }
            return read.Moved && string.Equals(read.Pass, thisDeviceGuid, StringComparison.OrdinalIgnoreCase) ? read.Counts : 0f;
        }

        /// <summary>Fills in this frame's shares. False on a frame without
        /// motion.</summary>
        private static bool ReadMouseRowMotion(MouseRowMotion read, bool forX, CustomInputState state,
            string thisDeviceGuid, int slotIndex)
        {
            float dt = (float)CurrentFrameDelta(slotIndex);
            float unit = SourceCoercion.MouseCountsPerUnit(dt);
            if (unit <= 0f) return false;

            var row = read.Row;
            var sources = row.Sources;
            bool moved = false;
            read.Motion.Clear();
            for (int i = 0; i < sources.Count; i++)
            {
                // The builder below leaves modifiers out of the values too.
                if (IsRowModifierSource(sources[i])) continue;
                float counts = MouseMotionCounts(sources[i], i, row, forX, state, thisDeviceGuid, slotIndex, dt);
                moved |= counts != 0f;
                read.Motion.Add(counts / unit);
            }
            if (!moved) return false;

            bool inverted = LaneRowInverted(row, state, thisDeviceGuid, slotIndex);
            read.Others.Clear();
            using (new SourceCoercion.GyroMouseLaneScope(true))
            using (new SourceCoercion.TouchMouseLaneScope(true))
                read.Others.AddRange(BuildCustomContribsForBipolarAxis(row, slotIndex, dt, state, thisDeviceGuid,
                    inverted ? -1.0 : 1.0));
            // The editor swapped the sources between the two walks.
            if (read.Others.Count != read.Motion.Count) return false;

            (read.Stick, float motion) = SplitMouseRow(read);
            // A layer row turning the cursor is that layer's output
            // (#206 auto-cancel), the mark the row evaluators stamp.
            if (motion != 0f) StampLayerActivity(slotIndex, row);
            read.Counts = (inverted ? -motion : motion) * unit;
            return true;
        }

        /// <summary>The counts one source of a combined mouse row moves by on
        /// this frame, right and down positive. A pinned source is read on its
        /// own device, and an "(Any Device)" one on every device of the slot
        /// that has the input, whose motion adds up as the lanes add it. 0 for
        /// a source that gives no motion.</summary>
        private static float MouseMotionCounts(PadForge.Engine.Data.MappingSource src, int index, MappingRow row, bool forX,
            CustomInputState state, string thisDeviceGuid, int slotIndex, float dt)
        {
            // The three lanes' own tests.
            if (src == null || string.IsNullOrEmpty(src.Descriptor) || !KindReadsDescriptor(src.Kind, stickRead: true)) return 0f;
            bool gyro = src.Descriptor.StartsWith("Gyro ", StringComparison.Ordinal);
            bool finger = SourceCoercion.IsTouchpadFingerAxisDescriptor(src.Descriptor);
            bool flick = forX && SourceCoercion.IsFlickStickDescriptor(src.Descriptor);
            if ((!gyro && !finger && !flick) || IsSourceSuppressedPostpone(slotIndex, src, stickRead: true)) return 0f;

            float Counts(CustomInputState device, string guid)
            {
                if (flick)
                    return _slotSourceKindRuntime[slotIndex] is { } runtime
                        ? FlickCounts(runtime, row, index, src, device, slotIndex, dt) : 0f;
                if (gyro)
                {
                    // Nose left and nose up count up here, and the screen
                    // counts right and down.
                    var (yaw, pitch) = SourceCoercion.ReadGyroMouseCounts(device, src, slotIndex, guid, dt, forX);
                    return forX ? -yaw : -pitch;
                }
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                long freq = System.Diagnostics.Stopwatch.Frequency;
                var (x, y) = SourceCoercion.ReadTouchpadMouseCounts(device, src, slotIndex, guid, dt, forX, now, freq);
                // A finger down inside the source's window is output whatever
                // it does, as on the touchpad lane.
                if (SourceCoercion.TouchpadMouseFingerEngaged(device, src.Descriptor)) StampLayerActivity(slotIndex, row);
                return forX ? x : y;
            }

            if (!string.IsNullOrEmpty(src.DeviceGuid))
                return LookupDeviceState(src.DeviceGuid) is { } own ? Counts(own, src.DeviceGuid) : 0f;

            float sum = 0f;
            var states = GetSlotDeviceStates(slotIndex, state, thisDeviceGuid, out var owners);
            for (int i = 0; i < states.Count; i++)
            {
                if (!AnswersAnyDeviceRead(owners[i], src, states[i])) continue;
                sum += Counts(states[i], owners[i]);
                // A flick stick ticks once a frame, on the first stick that
                // answers.
                if (flick) break;
            }
            return sum;
        }

        /// <summary><para>The two shares of a combined mouse row's value: the
        /// deflection its sticks, keys and buttons send, and the motion. An
        /// Average gives the motion what it adds to the rest.</para>
        /// <para>A formula can add the two, take one in place of the other, or
        /// let one change the other. So its value is held against the value it
        /// has without the motion and the one it has with the motion alone. A
        /// value that one of them gives goes out as that one, a sum goes out
        /// as its parts, and a value that is neither goes out in the
        /// proportion of the two.</para></summary>
        private static (float Stick, float Motion) SplitMouseRow(MouseRowMotion read)
        {
            float value = MouseRowValue(read, 1f);
            float stick = MouseRowValue(read, 0f);
            if (read.Row.CombineMode != "Custom") return (stick, value - stick);

            const float Near = 1e-6f;
            static bool Same(float a, float b) => MathF.Abs(a - b) <= Near;
            static bool PartOf(float part, float whole) => part * whole >= 0f && MathF.Abs(part) <= MathF.Abs(whole) + Near;
            // Whether the value grows with the motion: read again with the
            // motion a little smaller, a fixed value stays what it is.
            bool Follows() => value != MouseRowValue(read, 63f / 64f);

            float motion = MouseRowValue(read, 1f, others: false);
            if (Same(motion, 0f))
                return Same(stick, 0f) && Follows() ? (0f, value) : (value, 0f);
            if (Same(stick, 0f)) return (0f, value);
            if (Same(value, stick)) return (stick, 0f);
            if (Same(value, motion) && Follows()) return (0f, motion);
            if (PartOf(value - stick, motion)) return (stick, value - stick);
            if (PartOf(value - motion, stick)) return (value - motion, motion);
            if (stick * motion > 0f) return (value * (stick / (stick + motion)), value * (motion / (stick + motion)));
            return value * stick > 0f ? (value, 0f) : (0f, value);
        }

        /// <summary>The row's value with <paramref name="scale"/> of its
        /// motion, and with its other sources as they stand or at
        /// rest.</summary>
        private static float MouseRowValue(MouseRowMotion read, float scale, bool others = true)
        {
            read.Values.Clear();
            for (int i = 0; i < read.Motion.Count; i++)
                read.Values.Add((others ? read.Others[i] : 0f) + read.Motion[i] * scale);
            float v = read.Row.CombineMode == "Custom"
                ? EvaluateCustomFloat(read.Row, read.Values)
                : CombineHelper.CombineAxis(read.Row.CombineMode, read.Values);
            return float.IsFinite(v) ? v : 0f;
        }

        /// <summary>The deflection a mouse row sends on a frame that read its
        /// motion (<see cref="TickCombinedMouseRow"/>), on any device's pass.
        /// False for every other row and frame.</summary>
        private static bool MouseRowStick(MappingRow row, int slotIndex, out float stick)
        {
            stick = 0f;
            if ((uint)slotIndex >= MaxPads) return false;
            for (int axis = 0; axis < 2; axis++)
            {
                if (_mouseRowMotion[slotIndex, axis] is not { Moved: true } read
                    || !ReferenceEquals(read.Row, row) || read.Frame != _stickTrimFrameSeq) continue;
                stick = read.Stick;
                return true;
            }
            return false;
        }

        /// <summary>Sums the gyro rate lane for both mouse axes. Mirrors
        /// <see cref="TickFlickStickSources"/>: walks the active row for each
        /// mouse target and takes only the sources whose output is calibrated
        /// counts rather than a deflection. A row that combines its motion
        /// sends all of it on this lane
        /// (<see cref="TickCombinedMouseRow"/>).</summary>
        private static (float X, float Y) TickGyroMouseSources(
            CustomInputState state, MappingSet mappingSet, string thisDeviceGuid, int slotIndex)
        {
            float gx = 0f, gy = 0f;
            // dt is the poll's own measured delta. CurrentFrameDelta is
            // a pure read of the once-per-poll cache, so calling it for both
            // axes is safe and gives them the same frame time.
            float dt = (float)CurrentFrameDelta(slotIndex);
            if (dt <= 0f) return (0f, 0f);

            for (int axis = 0; axis < 2; axis++)
            {
                bool forX = axis == 0;
                var row = FindActiveRowForTarget(mappingSet, forX ? "KbmMouseX" : "KbmMouseY",
                    slotIndex, out bool shiftSuppressed);
                if (shiftSuppressed) continue;
                var sources = row?.Sources;
                if (sources == null) continue;
                if (CombinesMotion(row))
                {
                    // This lane counts left and up.
                    float counts = TickCombinedMouseRow(forX, state, row, thisDeviceGuid, slotIndex);
                    if (forX) gx -= counts;
                    else gy -= counts;
                    continue;
                }
                bool flip = LaneRowInverted(row, state, thisDeviceGuid, slotIndex);

                for (int i = 0; i < sources.Count; i++)
                {
                    var src = sources[i];
                    // A row modifier (Invert on Hold) is no source, whatever
                    // its descriptor names, the row evaluators' rule. Nor is
                    // a source whose kind reads no Descriptor on a stick:
                    // the one an Incremental or Ramp source kept is no
                    // input, and a motion kind reads gravity.
                    if (src == null || IsRowModifierSource(src) || !KindReadsDescriptor(src.Kind, stickRead: true)) continue;
                    var d = src.Descriptor;
                    if (string.IsNullOrEmpty(d) || !d.StartsWith("Gyro ", StringComparison.Ordinal))
                        continue;
                    // Consume/postpone parity with the row evaluators: a
                    // suppressed source must not keep driving the cursor
                    // while its press is being eaten.
                    if (IsSourceSuppressedPostpone(slotIndex, src, stickRead: true))
                        continue;

                    var devState = LaneDeviceState(src, state, thisDeviceGuid);
                    if (devState == null) continue;

                    var (cx, cy) = PadForge.Engine.Common.Mapping.SourceCoercion
                        .ReadGyroMouseCounts(devState, src, slotIndex,
                            string.IsNullOrEmpty(src.DeviceGuid) ? thisDeviceGuid : src.DeviceGuid,
                            dt, forX);
                    // A layer row turning the cursor is that layer's output
                    // (#206 auto-cancel), the mark the row evaluators stamp.
                    if (cx != 0f || cy != 0f) StampLayerActivity(slotIndex, row);
                    if (flip) { cx = -cx; cy = -cy; }
                    gx += cx; gy += cy;
                }
            }
            return (gx, gy);
        }

        /// <summary>Sums the touchpad rate lane for both mouse axes. The
        /// gyro ticker's twin; the difference is the wall clock, because the
        /// engine read measures the interval BETWEEN device reports to turn
        /// a delta into a velocity.</summary>
        private static (float X, float Y) TickTouchpadMouseSources(
            CustomInputState state, MappingSet mappingSet, string thisDeviceGuid, int slotIndex)
        {
            float tx = 0f, ty = 0f;
            float dt = (float)CurrentFrameDelta(slotIndex);
            if (dt <= 0f) return (0f, 0f);
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            long freq = System.Diagnostics.Stopwatch.Frequency;

            for (int axis = 0; axis < 2; axis++)
            {
                bool forX = axis == 0;
                var row = FindActiveRowForTarget(mappingSet, forX ? "KbmMouseX" : "KbmMouseY",
                    slotIndex, out bool shiftSuppressed);
                if (shiftSuppressed) continue;
                var sources = row?.Sources;
                if (sources == null || CombinesMotion(row)) continue;
                bool flip = LaneRowInverted(row, state, thisDeviceGuid, slotIndex);

                for (int i = 0; i < sources.Count; i++)
                {
                    var src = sources[i];
                    // No modifier, and no Descriptor its kind does not read
                    // (KindReadsDescriptor), as on the gyro lane.
                    if (src == null || IsRowModifierSource(src) || !KindReadsDescriptor(src.Kind, stickRead: true)) continue;
                    if (!PadForge.Engine.Common.Mapping.SourceCoercion
                            .IsTouchpadFingerAxisDescriptor(src.Descriptor))
                        continue;
                    if (IsSourceSuppressedPostpone(slotIndex, src, stickRead: true))
                        continue;

                    var devState = LaneDeviceState(src, state, thisDeviceGuid);
                    if (devState == null) continue;

                    var (cx, cy) = PadForge.Engine.Common.Mapping.SourceCoercion
                        .ReadTouchpadMouseCounts(devState, src, slotIndex,
                            string.IsNullOrEmpty(src.DeviceGuid) ? thisDeviceGuid : src.DeviceGuid,
                            dt, forX, now, freq);
                    // A finger down inside the source's window is output
                    // whatever it does, the touchpad rows' own mark for #206
                    // auto-cancel. Outside it the source reads nothing, so a
                    // finger resting there keeps no layer on.
                    if (cx != 0f || cy != 0f
                        || PadForge.Engine.Common.Mapping.SourceCoercion.TouchpadMouseFingerEngaged(devState, src.Descriptor))
                        StampLayerActivity(slotIndex, row);
                    if (flip) { cx = -cx; cy = -cy; }
                    tx += cx; ty += cy;
                }
            }
            return (tx, ty);
        }

        /// <summary>The state a mouse rate lane reads a source from on this
        /// device's pass, or null when the pass takes nothing from it: the
        /// row evaluators' rule (SourceMatchesDevice). An empty guid reads
        /// this pass's device when it answers "(Any Device)" (#431), so a
        /// pen tablet's touchpad 0 never drives an "(Any Device)" trackpad
        /// row. A source pinned to a device reads on that device's own pass
        /// only, since the lanes sum every pass and a pinned gyro read on a
        /// keyboard's pass too turned the cursor twice. An offline device
        /// contributes nothing.</summary>
        private static CustomInputState LaneDeviceState(PadForge.Engine.Data.MappingSource src,
            CustomInputState state, string thisDeviceGuid)
        {
            if (string.IsNullOrEmpty(src.DeviceGuid))
                return AnswersAnyDeviceRead(thisDeviceGuid, src, state) ? state : null;
            if (!string.Equals(src.DeviceGuid, thisDeviceGuid, StringComparison.OrdinalIgnoreCase))
                return null;
            return LookupDeviceState(src.DeviceGuid);
        }

        /// <summary>
        /// Flick stick (#225): ticks every "Flick Stick ..." source on the
        /// ACTIVE KbmMouseX row and returns the summed mouse X counts for
        /// this frame. Layer-aware, as <see cref="FindIrPointerSource"/> is:
        /// #225's headline is flick stick hosted on a shift layer, so the row
        /// resolution must ride <see cref="FindActiveRowForTarget"/>. While
        /// the hosting layer is off the row never evaluates, the tick's
        /// frame-sequence gap detection re-arms on the next engage, and no
        /// residual counts are emitted. No legacy per-key descriptor leg:
        /// the family is newer than the MappingSet grid, so no pre-grid
        /// config can carry it. A row that combines its motion sends it from
        /// <see cref="TickCombinedMouseRow"/>.
        /// </summary>
        private static int TickFlickStickSources(
            CustomInputState state, MappingSet mappingSet, string thisDeviceGuid, int slotIndex)
        {
            var row = FindActiveRowForTarget(mappingSet, "KbmMouseX", slotIndex, out _);
            var sources = row?.Sources;
            if (sources == null || sources.Count == 0 || CombinesMotion(row)) return 0;

            var runtime = (slotIndex >= 0 && slotIndex < _slotSourceKindRuntime.Length)
                ? _slotSourceKindRuntime[slotIndex] : null;
            if (runtime == null) return 0;
            double dt = CurrentFrameDelta(slotIndex);

            int counts = 0;
            for (int i = 0; i < sources.Count; i++)
            {
                var src = sources[i];
                // No modifier, and no Descriptor its kind does not read
                // (KindReadsDescriptor), as on the mouse rate lanes.
                if (src == null || IsRowModifierSource(src) || !KindReadsDescriptor(src.Kind, stickRead: true)
                    || !PadForge.Engine.Common.Mapping.SourceCoercion.IsFlickStickDescriptor(src.Descriptor))
                    continue;
                // Consume/postpone parity with the row evaluators
                // (2026-07-25 audit): a suppressed flick source must not
                // keep ticking flick state while its press is being eaten.
                if (IsSourceSuppressedPostpone(slotIndex, src, stickRead: true))
                    continue;
                // Same cross-device resolution the per-target evaluators use:
                // the source's own DeviceGuid wins. An empty one is this
                // pass's device, when it answers "(Any Device)" and has the
                // stick's axes (#431). A touchpad's or keyboard's zeroed axes
                // read as a full flick, and a head tracker's pose as a stick.
                CustomInputState devState;
                if (string.IsNullOrEmpty(src.DeviceGuid))
                {
                    if (!AnswersAnyDeviceRead(thisDeviceGuid, src, state)) continue;
                    devState = state;
                }
                else
                {
                    devState = LookupDeviceState(src.DeviceGuid);
                    // Offline-contributes-zero: don't tick flick state
                    // from another device's axes.
                    if (devState == null) continue;
                }
                counts += FlickCounts(runtime, row, i, src, devState, slotIndex, dt);
            }
            // The row's Invert on Hold flips the flick part with the rest of
            // the row.
            if (LaneRowInverted(row, state, thisDeviceGuid, slotIndex)) counts = -counts;
            return counts;
        }

        /// <summary>One flick stick source's counts on this frame. A second
        /// read in the frame gets the first one's answer
        /// (TickFlickStick).</summary>
        private static int FlickCounts(SourceKindRuntime runtime, MappingRow row, int index,
            PadForge.Engine.Data.MappingSource src, CustomInputState devState, int slotIndex, double dt)
        {
            int flicked = runtime.TickFlickStick(slotIndex, "KbmMouseX", index, src, devState,
                dt, _stickTrimFrameSeq, row.LayerMask);
            // The source's own direction, as the bipolar evaluator turns
            // every other source and the gyro and touch lanes theirs.
            if (PadForge.Engine.Common.Mapping.SourceCoercion.InvertConsumedByHalfAxisRead(src)
                    ? src.InvertOutput : src.Invert)
                flicked = -flicked;
            // A flick or a turn is the layer's output (#206 auto-cancel),
            // and so is a stick held past the flick threshold between
            // them, the way a touchpad row counts a resting finger.
            if (flicked != 0 || runtime.IsFlickEngaged(slotIndex, "KbmMouseX", index, row.LayerMask))
                StampLayerActivity(slotIndex, row);
            return flicked;
        }

        /// <summary>Finds the "IR Pointer" source feeding a KBM mouse target, so
        /// the Wii pointer can be routed as an ABSOLUTE cursor position
        /// (Touchmote-style) instead of a velocity delta (issue #146). Reads
        /// the slot's ACTIVE row, as the touchpad-pointer finder and flick
        /// stick do: an IR source on a shift layer's row is that layer's
        /// cursor. A Base-only walk missed it, and the velocity lane below
        /// read it as a speed, which the held aim (#485) kept above zero after
        /// the remote lost the bar, so the cursor drifted on. Only sources
        /// owned by <paramref name="thisDeviceGuid"/> count, since Step 3 runs
        /// per assigned device and state.Ir belongs to that device. The legacy
        /// per-key descriptor counts only when the row leaves the target to
        /// it, the row evaluators' rule. Returns null when the target is not
        /// IR-driven, which keeps the existing delta path untouched for every
        /// other source.</summary>
        private static PadForge.Engine.Data.MappingSource FindIrPointerSource(
            CustomInputState state, MappingSet mappingSet, string targetName, string legacyDesc,
            string thisDeviceGuid, int slotIndex)
        {
            var row = FindActiveRowForTarget(mappingSet, targetName, slotIndex, out bool suppressed);
            // A layer forcing the target off owns it: the evaluator below
            // holds it at rest, and no legacy descriptor may route around it.
            if (suppressed) return null;
            if (CountContributingSources(row) > 0)
            {
                foreach (var src in row.Sources)
                {
                    if (src?.Descriptor == null) continue;
                    // A row modifier (Invert on Hold) is no source, whatever
                    // its descriptor names, the row evaluators' rule, and
                    // neither is a Descriptor its kind does not read.
                    if (IsRowModifierSource(src) || !KindReadsDescriptor(src.Kind, stickRead: true)) continue;
                    if (!src.Descriptor.StartsWith("IR Pointer ", StringComparison.Ordinal)) continue;
                    if (!string.IsNullOrEmpty(src.DeviceGuid)
                        && !string.Equals(src.DeviceGuid, thisDeviceGuid, StringComparison.OrdinalIgnoreCase))
                        continue;
                    // (#431) An "(Any Device)" source reads only a device
                    // that answers the wildcard, as the row evaluators do.
                    if (string.IsNullOrEmpty(src.DeviceGuid) && !AnswersAnyDevice(thisDeviceGuid))
                        continue;
                    // Consume/postpone parity with the row evaluators
                    // (2026-07-25 audit): a suppressed pointer source must
                    // not keep steering the absolute cursor lane.
                    if (IsSourceSuppressedPostpone(slotIndex, src, stickRead: true))
                        continue;
                    // An aiming pointer is its layer's output (#206), as an
                    // engaged touchpad pointer is.
                    if (state != null && state.Ir.Detected) StampLayerActivity(slotIndex, row);
                    return src;
                }
                // The row owns the target with its other sources.
                return null;
            }
            // No row, or one of only modifiers, leaves the target to the
            // legacy per-key descriptor, as TryEvaluateMappingSetBipolarAxis
            // falls back. Parse it through the engine-owned
            // grammar so the I/IH/H prefix forms a legacy invert toggle
            // persists ("IIR Pointer X") still route to the absolute-aim
            // lane instead of diverging onto the velocity path. DeviceGuid
            // is stamped so the slot-scoped tuned read (bar offset,
            // smoothing, EMA key) attributes to this device rather than "".
            if (!string.IsNullOrEmpty(legacyDesc)
                && TryGetEngineOwnedSource(legacyDesc, out string legacyClean, out bool legacyInv, out bool legacyHalf)
                && legacyClean.StartsWith("IR Pointer ", StringComparison.Ordinal)
                && !IsSourceSuppressedPostpone(slotIndex, thisDeviceGuid, legacyClean))
                return LegacyIrPointerSource(legacyClean, legacyInv, legacyHalf, thisDeviceGuid);
            return null;
        }

        // The sources built from legacy "IR Pointer" entries, per thread.
        // What the evaluator keeps on a source is drawn from that source's
        // own fields, and the aim's state is kept by device, slot and axis,
        // so a source handed out again reads as a new one would.
        [ThreadStatic] private static System.Collections.Generic.List<PadForge.Engine.Data.MappingSource> _legacyIrPointerSources;

        /// <summary>The source a legacy "IR Pointer" entry reads through,
        /// built once per descriptor, invert, half axis and device and handed
        /// out again after that.</summary>
        private static PadForge.Engine.Data.MappingSource LegacyIrPointerSource(string descriptor, bool invert, bool half, string device)
        {
            var kept = _legacyIrPointerSources ??= new System.Collections.Generic.List<PadForge.Engine.Data.MappingSource>(4);
            for (int i = 0; i < kept.Count; i++)
            {
                var s = kept[i];
                if (s.Invert == invert && s.HalfAxis == half && string.Equals(s.Descriptor, descriptor, StringComparison.Ordinal)
                    && string.Equals(s.DeviceGuid, device, StringComparison.Ordinal))
                    return s;
            }
            // Devices come and go over a long run, so the oldest gives way.
            if (kept.Count == 32) kept.RemoveAt(0);
            var made = new PadForge.Engine.Data.MappingSource
            {
                Descriptor = descriptor,
                Invert = invert,
                HalfAxis = half,
                DeviceGuid = device,
            };
            kept.Add(made);
            return made;
        }

        /// <summary>Finds an ENGAGED "Touchpad N Pointer ..." source feeding
        /// a KBM mouse target (#9 B-15), so the absolute touchpad pointer
        /// routes to the absolute cursor channel (KbmRawState.MouseAbs*)
        /// exactly like the Wii IR pointer above. LAYER-AWARE on purpose,
        /// as FindIrPointerSource is: the Workshop
        /// translator hosts mouse_region groups on action-set and
        /// mode-shift layers, so the row resolution must ride
        /// FindActiveRowForTarget (the flick-stick precedent).
        /// <para>ENGAGEMENT-GATED, unlike the IR finder: a corpus row can
        /// mix relative sources with pointer sources (gyro + stick + a
        /// mouse_region pad summed onto KbmMouseX, fixture 3456927474), and
        /// an unconditional absolute claim would silence the relative
        /// sources even with no finger on the pad. While no pointer source
        /// is engaged the caller falls through to the delta lane, where the
        /// pointer family reads 0 (a position is not a delta), so gyro aim
        /// stays live; the moment a finger lands in a source's window the
        /// row routes absolute and warps the cursor, Steam's mouse_region
        /// behavior. First engaged source wins when several pads' regions
        /// share the row. A lifted finger leaves MouseAbsValid unset and
        /// contributes no delta, so the cursor freezes either way.</para>
        /// Same cross-device discipline as the IR finder: only sources
        /// owned by <paramref name="thisDeviceGuid"/> (or the empty "device
        /// on this slot" guid, on a device that answers "(Any Device)")
        /// match, because the engagement gate reads THIS device's touchpad
        /// state. No legacy per-key leg: the family
        /// is newer than the MappingSet grid, so no pre-grid config can
        /// carry it.</summary>
        private static PadForge.Engine.Data.MappingSource FindEngagedTouchpadPointerSource(
            CustomInputState state, MappingSet mappingSet, string targetName,
            int slotIndex, string thisDeviceGuid)
        {
            var row = FindActiveRowForTarget(mappingSet, targetName, slotIndex, out _);
            if (row?.Sources == null) return null;
            foreach (var src in row.Sources)
            {
                if (src?.Descriptor == null || IsRowModifierSource(src)
                    || !KindReadsDescriptor(src.Kind, stickRead: true)) continue;
                if (!PadForge.Engine.Common.Mapping.SourceCoercion
                        .IsTouchpadPointerDescriptor(src.Descriptor)) continue;
                if (!string.IsNullOrEmpty(src.DeviceGuid)
                    && !string.Equals(src.DeviceGuid, thisDeviceGuid, StringComparison.OrdinalIgnoreCase))
                    continue;
                // (#431) An "(Any Device)" source reads only a device that
                // answers the wildcard: a pen tablet publishes its pen as
                // touchpad 0 and must not steer an "(Any Device)" pointer.
                if (string.IsNullOrEmpty(src.DeviceGuid) && !AnswersAnyDevice(thisDeviceGuid))
                    continue;
                // Consume/postpone parity with the row evaluators
                // (2026-07-25 audit): a suppressed pointer source reads
                // disengaged, so the caller falls through to the delta
                // lane exactly as it does with no finger in the window.
                if (IsSourceSuppressedPostpone(slotIndex, src, stickRead: true))
                    continue;
                if (!PadForge.Engine.Common.Mapping.SourceCoercion
                        .IsTouchpadPointerEngaged(state, src.Descriptor)) continue;
                // An engaged pointer is its layer's output (#206).
                StampLayerActivity(slotIndex, row);
                return src;
            }
            return null;
        }

        /// <summary>
        /// Engine-evaluated source families ("IR Pointer X/Y", "IR Brightness",
        /// "Ring-Con Squeeze/Pull", "Balance ...", "Mouse Position X/Y",
        /// "Midi ...", "Analog Key N") are owned by
        /// SourceCoercion and are not part of the legacy Axis/Button/Slider/POV
        /// grammar, so ParseDescriptor silently drops them. Found on first Wii IR
        /// hardware contact (2026-07-01): "IR Pointer X" assigned to KbmMouseX
        /// tracked perfectly at the driver yet the mouse never moved, because the
        /// per-key KBM path fell through to ParseDescriptor. Same pre-parse
        /// delegation shape as the Touchpad branch in MapToButtonPressedSingle.
        /// Per-slot-tuned families (gyro, touchpad gestures) stay on the
        /// mapping-set path, which carries the slot context they need.
        /// SIBLING: SourceCoercion.IsPrefixExemptDescriptor is the OTHER
        /// grammar guarding the same I/H collision (the migrator + settings
        /// prefix-strip sites). A new engine-owned family added here must
        /// also join that allow-list if its name is 'I'/'H'-leading, or the
        /// migrator will mangle a descriptor this path accepts.
        /// </summary>
        private static bool IsEngineOwnedDescriptor(string s) =>
            s.StartsWith("IR Pointer ", StringComparison.Ordinal) ||
            s.Equals("IR Offscreen", StringComparison.Ordinal) ||
            s.Equals("IR Brightness", StringComparison.Ordinal) ||
            PadForge.Engine.Common.Mapping.SourceCoercion.IsRingConDescriptor(s) ||
            s.StartsWith("Balance ", StringComparison.Ordinal) ||
            s.StartsWith("Mouse Position ", StringComparison.Ordinal) ||
            s.StartsWith("Mouse Motion ", StringComparison.Ordinal) ||
            s.StartsWith("Midi ", StringComparison.Ordinal) ||
            PadForge.Engine.Common.Mapping.SourceCoercion.IsAnalogKeyDescriptor(s);

        /// <summary>
        /// Recognizes an engine-owned descriptor including its legacy I/IH/H
        /// invert/half-axis prefix form. A legacy row's invert toggle rebuilds
        /// the descriptor as "IMouse Motion X" (MappingItem.RebuildDescriptor),
        /// which fails the plain IsEngineOwnedDescriptor check AND the legacy
        /// Axis/Button grammar, so the row silently evaluated dead. The strip
        /// is REMAINDER-GATED: a prefix letter comes off only when what remains
        /// is itself engine-owned, which makes the parse self-exempting for the
        /// 'I'-leading families ("IR Pointer X" keeps its I because "R Pointer
        /// X" is not engine-owned) with no reliance on the exemption predicate.
        /// </summary>
        private static bool TryGetEngineOwnedSource(string descriptor,
            out string clean, out bool inverted, out bool halfAxis)
        {
            inverted = false;
            halfAxis = false;
            clean = descriptor?.Trim() ?? "";
            if (clean.Length == 0) return false;

            if (clean.StartsWith("IH", StringComparison.OrdinalIgnoreCase)
                && IsEngineOwnedDescriptor(clean.Substring(2)))
            {
                inverted = true; halfAxis = true; clean = clean.Substring(2);
            }
            else if (clean.StartsWith("I", StringComparison.OrdinalIgnoreCase)
                && clean.Length > 1 && IsEngineOwnedDescriptor(clean.Substring(1)))
            {
                inverted = true; clean = clean.Substring(1);
            }
            else if (clean.StartsWith("H", StringComparison.OrdinalIgnoreCase)
                && clean.Length > 1 && IsEngineOwnedDescriptor(clean.Substring(1)))
            {
                halfAxis = true; clean = clean.Substring(1);
            }

            return IsEngineOwnedDescriptor(clean);
        }

        /// <summary>
        /// Maps a single descriptor to a boolean button press.
        /// </summary>
        private static bool MapToButtonPressedSingle(CustomInputState state, string descriptor,
            string deviceGuid, int slotIndex,
            int deadZonePercent = 0, int globalThresholdPercent = 50, bool bidirectional = false)
        {
            // Suppression parity for the legacy per-key path (audit
            // 2026-07-25, C14): the mapping-set evaluators and the legacy
            // IR-pointer fallback all consult the consume/postpone set;
            // these singles were the remaining unguarded readers. Gate on
            // the raw spelling: legacy I/H-prefixed strings miss the clean
            // key and stay unsuppressed, an accepted residual of a
            // migrated-away config shape.
            if (IsSourceSuppressedPostpone(slotIndex, deviceGuid, descriptor)) return false;
            // Touchpad-typed descriptors that resolve to a bool. Parallel to the
            // "Touchpad N Finger M X/Y/Down" descriptors consumed by Step 3's
            // touchpad output path; here we recognize:
            //   "Touchpad N Click"          → state.FirstPadClicked (Buttons[16], SDL_GAMEPAD_BUTTON_TOUCHPAD;
            //                                  N>0 returns false until a per-device
            //                                  multi-touchpad-click extension lands)
            //   "Touchpad N Finger M Down"  → state.TouchpadDown[M] for finger M
            // Resolved BEFORE ParseDescriptor because that parser only knows
            // Axis / Button / Slider / POV — adding a fifth MapType would touch
            // many call sites, but bool-yielding touchpad descriptors only
            // need to flow through MapToButtonPressed.
            if (!string.IsNullOrEmpty(descriptor)
                && descriptor.StartsWith("Touchpad ", StringComparison.Ordinal))
            {
                return MapTouchpadButton(state, descriptor.Trim());
            }

            // Engine-owned families (IR Pointer / IR Brightness / Balance /
            // Mouse Position / Mouse Motion / Midi): threshold like the mapping
            // grid does. Accepts the legacy I/IH/H prefix form so an inverted
            // legacy row still evaluates.
            if (!string.IsNullOrEmpty(descriptor)
                && TryGetEngineOwnedSource(descriptor, out string engClean, out bool engInv, out bool engHalf))
            {
                var engineSrc = new PadForge.Engine.Data.MappingSource
                {
                    Descriptor = engClean,
                    DeviceGuid = deviceGuid,
                    DeadZone = deadZonePercent,
                    Invert = engInv,
                    HalfAxis = engHalf,
                };
                return PadForge.Engine.Common.Mapping.SourceCoercion.EvaluateForButtonTarget(
                    state, engineSrc, globalThresholdPercent, slotIndex);
            }

            var desc = ParseDescriptor(descriptor);
            if (!desc.IsValid)
                return false;

            switch (desc.Type)
            {
                case MapType.Button:
                    if (desc.Index >= 0 && desc.Index < state.Buttons.Length)
                        return state.Buttons[desc.Index];
                    return false;

                case MapType.Axis:
                    if (desc.Index >= 0 && desc.Index < CustomInputState.MaxAxis)
                    {
                        int value = state.Axis[desc.Index];
                        // Floor 0, not 1: zero = strictly-positive
                        // detection (any nonzero), the DS4/DualSense
                        // digital trigger-follower contract. See the
                        // trigger-click activation default below.
                        double t = Math.Max(deadZonePercent > 0 ? deadZonePercent : globalThresholdPercent, 0) / 100.0;
                        if (desc.HalfAxis)
                        {
                            if (bidirectional)
                            {
                                // Either side of center past deadzone counts.
                                int delta = value - 32768;
                                if (delta < 0) delta = -delta;
                                return delta > (int)(32767 * t);
                            }
                            if (desc.Inverted)
                                return value < (int)(32767 * (1.0 - t));
                            else
                                return value > (int)(32768 + 32767 * t);
                        }
                        int hi = (int)(t * 65535);
                        if (desc.Inverted)
                            return value < 65535 - hi;
                        else
                            return value > hi;
                    }
                    return false;

                case MapType.Slider:
                    if (desc.Index >= 0 && desc.Index < CustomInputState.MaxSliders)
                    {
                        int value = state.Sliders[desc.Index];
                        // Floor 0, not 1: zero = strictly-positive
                        // detection (any nonzero), the DS4/DualSense
                        // digital trigger-follower contract. See the
                        // trigger-click activation default below.
                        double t = Math.Max(deadZonePercent > 0 ? deadZonePercent : globalThresholdPercent, 0) / 100.0;
                        if (desc.HalfAxis)
                        {
                            if (bidirectional)
                            {
                                int delta = value - 32768;
                                if (delta < 0) delta = -delta;
                                return delta > (int)(32767 * t);
                            }
                            if (desc.Inverted)
                                return value < (int)(32767 * (1.0 - t));
                            else
                                return value > (int)(32768 + 32767 * t);
                        }
                        int hi = (int)(t * 65535);
                        if (desc.Inverted)
                            return value < 65535 - hi;
                        else
                            return value > hi;
                    }
                    return false;

                case MapType.POV:
                    if (desc.Index >= 0 && desc.Index < state.Povs.Length)
                    {
                        // Grip (#392): the hat reads in the held frame.
                        return IsPovDirectionActive(
                            SourceCoercion.GripPov(deviceGuid, slotIndex, state.Povs[desc.Index]), desc.PovDirection);
                    }
                    return false;

                default:
                    return false;
            }
        }

        /// <summary>
        /// Checks if a POV value matches a specified direction string.
        /// </summary>
        private static bool IsPovDirectionActive(int povValue, string direction)
        {
            if (povValue < 0) return false; // Centered
            if (string.IsNullOrEmpty(direction)) return povValue >= 0; // Any direction

            // Centidegrees: 0=Up, 4500=UpRight, 9000=Right, 13500=DownRight,
            // 18000=Down, 22500=DownLeft, 27000=Left, 31500=UpLeft.
            // Cardinals use ±67.5° tolerance; diagonals use ±22.5° (exact sector).
            // OrdinalIgnoreCase compares: ToLowerInvariant allocated a
            // string per call on the poll path (4x per combined-DPad
            // config per device per tick).
            const System.StringComparison IC = System.StringComparison.OrdinalIgnoreCase;
            if (direction.Equals("up", IC)) return povValue >= 29250 || povValue <= 6750;
            if (direction.Equals("right", IC)) return povValue >= 2250 && povValue <= 15750;
            if (direction.Equals("down", IC)) return povValue >= 11250 && povValue <= 24750;
            if (direction.Equals("left", IC)) return povValue >= 20250 && povValue <= 33750;
            if (direction.Equals("upright", IC)) return povValue >= 2250 && povValue <= 6750;
            if (direction.Equals("downright", IC)) return povValue >= 11250 && povValue <= 15750;
            if (direction.Equals("downleft", IC)) return povValue >= 20250 && povValue <= 24750;
            if (direction.Equals("upleft", IC)) return povValue >= 29250 && povValue <= 33750;
            return false;
        }

        // ─────────────────────────────────────────────
        //  D-Pad from POV mapping
        // ─────────────────────────────────────────────

        /// <summary>
        /// If the DPad mapping descriptor points to a POV hat (or pipe-separated list),
        /// extracts the directional components and sets the corresponding D-pad button flags.
        /// </summary>
        private static void MapDPadFromPov(CustomInputState state, string descriptor, ref Gamepad gp,
            string deviceGuid, int slotIndex)
        {
            if (string.IsNullOrWhiteSpace(descriptor))
                return;

            // Support multiple descriptors separated by '|'.
            if (descriptor.Contains('|'))
            {
                foreach (string part in PipePartsCached(descriptor))
                {
                    MapDPadFromPovSingle(state, part, ref gp, deviceGuid, slotIndex);
                }
                return;
            }

            MapDPadFromPovSingle(state, descriptor, ref gp, deviceGuid, slotIndex);
        }

        /// <summary>
        /// Maps a single POV descriptor to D-pad button flags, read in the
        /// held frame (#392).
        /// </summary>
        private static void MapDPadFromPovSingle(CustomInputState state, string descriptor, ref Gamepad gp,
            string deviceGuid, int slotIndex)
        {
            var desc = ParseDescriptor(descriptor);
            if (!desc.IsValid || desc.Type != MapType.POV)
                return;

            if (desc.Index < 0 || desc.Index >= state.Povs.Length)
                return;

            int pov = SourceCoercion.GripPov(deviceGuid, slotIndex, state.Povs[desc.Index]);
            if (pov < 0) return; // Centered

            if (IsPovDirectionActive(pov, "Up"))
                gp.SetButton(Gamepad.DPAD_UP, true);
            if (IsPovDirectionActive(pov, "Down"))
                gp.SetButton(Gamepad.DPAD_DOWN, true);
            if (IsPovDirectionActive(pov, "Left"))
                gp.SetButton(Gamepad.DPAD_LEFT, true);
            if (IsPovDirectionActive(pov, "Right"))
                gp.SetButton(Gamepad.DPAD_RIGHT, true);
        }

        // ─────────────────────────────────────────────
        //  Trigger mapping
        // ─────────────────────────────────────────────

        /// <summary>
        /// Maps a descriptor (or pipe-separated list) to a trigger value (0–65535).
        /// Multiple descriptors: the highest value wins.
        ///
        /// Examples:
        ///   "Axis 4"               → single source
        ///   "Axis 4|Button 8"      → max of axis value or button (0 or 65535)
        /// </summary>
        private static ushort MapToTrigger(CustomInputState state, string descriptor,
            string deviceGuid, int slotIndex)
        {
            if (string.IsNullOrWhiteSpace(descriptor))
                return 0;

            // Support multiple descriptors separated by '|' (max value wins).
            if (descriptor.Contains('|'))
            {
                ushort best = 0;
                foreach (string part in PipePartsCached(descriptor))
                {
                    ushort val = MapToTriggerSingle(state, part, deviceGuid, slotIndex);
                    if (val > best)
                        best = val;
                }
                return best;
            }

            return MapToTriggerSingle(state, descriptor, deviceGuid, slotIndex);
        }

        /// <summary>
        /// Maps a single descriptor to a trigger value (0–65535).
        /// </summary>
        private static ushort MapToTriggerSingle(CustomInputState state, string descriptor,
            string deviceGuid, int slotIndex)
        {
            // Suppression parity with MapToButtonPressedSingle and
            // MapToThumbAxisSingle. This was the ONE legacy per-key reader that
            // never consulted the postpone/consume set, so "Consume Trigger
            // Buttons" was inert for anything mapped to an analog trigger while
            // it worked on every other target family.
            if (IsSourceSuppressedPostpone(slotIndex, deviceGuid, descriptor)) return 0;

            // Engine-owned families (IR Pointer / IR Brightness / Balance /
            // Mouse Position / Midi), the other half of the parity with
            // MapToThumbAxisSingle. ParseDescriptor does not recognize these,
            // so without this they fell straight to the invalid return and any
            // engine-owned source mapped to an analog TRIGGER read a flat zero,
            // while the identical descriptor on a thumb axis worked.
            //
            // EvaluateForTriggerTarget, not the bipolar evaluator the axis twin
            // uses: a trigger is unipolar, and running it through the [-1..+1]
            // path would put rest at mid-pull.
            if (!string.IsNullOrWhiteSpace(descriptor)
                && TryGetEngineOwnedSource(descriptor, out string engClean, out bool engInv, out bool engHalf))
            {
                float v = PadForge.Engine.Common.Mapping.SourceCoercion.EvaluateForTriggerTarget(
                    state,
                    new PadForge.Engine.Data.MappingSource { Descriptor = engClean, DeviceGuid = deviceGuid, Invert = engInv, HalfAxis = engHalf },
                    slotIndex);
                return (ushort)Math.Clamp((int)(v * ushort.MaxValue), 0, ushort.MaxValue);
            }

            var desc = ParseDescriptor(descriptor);
            if (!desc.IsValid)
                return 0;

            // POV → trigger needs digital semantics, not the axis-style
            // 32767-at-rest baseline GetRawValue uses for stick mapping.
            // A POV mapped to a trigger should sit at 0 when the POV is
            // centered and at 65535 when the configured direction is
            // active; without this, a centered POV reports ~50% trigger
            // pull at rest.
            if (desc.Type == MapType.POV
                && desc.Index >= 0 && desc.Index < state.Povs.Length)
            {
                bool active = IsPovDirectionActive(
                    SourceCoercion.GripPov(deviceGuid, slotIndex, state.Povs[desc.Index]), desc.PovDirection);
                if (desc.Inverted) active = !active;
                return active ? (ushort)65535 : (ushort)0;
            }

            int rawValue = GetRawValue(state, desc, deviceGuid, slotIndex);

            // Keep full unsigned 16-bit range (0–65535) for trigger precision.
            if (desc.Inverted)
                rawValue = 65535 - rawValue;

            if (desc.HalfAxis)
            {
                // Half-axis: only use the upper half (32768–65535 → 0–65535).
                rawValue = Math.Max(0, rawValue - 32768);
                return (ushort)Math.Clamp(rawValue * 65535 / 32767, 0, 65535);
            }

            // Full axis: already 0–65535.
            return (ushort)Math.Clamp(rawValue, 0, 65535);
        }

        // ─────────────────────────────────────────────
        //  Thumbstick axis mapping
        // ─────────────────────────────────────────────

        /// <summary>
        /// Maps a descriptor (or pipe-separated list) to a signed thumbstick axis value (-32768 to 32767).
        /// Multiple descriptors: the source with the largest absolute magnitude wins.
        /// 
        /// Examples:
        ///   "Axis 1"           → single source
        ///   "Axis 1|Axis 3"    → whichever axis has larger magnitude
        /// </summary>
        private static short MapToThumbAxis(CustomInputState state, string descriptor,
            string deviceGuid, int slotIndex)
        {
            if (string.IsNullOrWhiteSpace(descriptor))
                return 0;

            // Support multiple descriptors separated by '|' (largest magnitude wins).
            if (descriptor.Contains('|'))
            {
                short best = 0;
                foreach (string part in PipePartsCached(descriptor))
                {
                    short val = MapToThumbAxisSingle(state, part, deviceGuid, slotIndex);
                    if (Math.Abs(val) > Math.Abs(best))
                        best = val;
                }
                return best;
            }

            return MapToThumbAxisSingle(state, descriptor, deviceGuid, slotIndex);
        }

        /// <summary>
        /// Maps a single descriptor to a signed thumbstick axis value.
        /// </summary>
        private static short MapToThumbAxisSingle(CustomInputState state, string descriptor,
            string deviceGuid, int slotIndex)
        {
            // Suppression parity (audit 2026-07-25, C14), see
            // MapToButtonPressedSingle.
            if (IsSourceSuppressedPostpone(slotIndex, deviceGuid, descriptor)) return 0;
            // Engine-owned families (IR Pointer / IR Brightness / Balance /
            // Mouse Position / Midi): bipolar [-1..+1] scaled to the signed
            // axis range, same evaluator the mapping grid uses.
            if (!string.IsNullOrWhiteSpace(descriptor)
                && TryGetEngineOwnedSource(descriptor, out string engClean, out bool engInv, out bool engHalf))
            {
                float v = PadForge.Engine.Common.Mapping.SourceCoercion.EvaluateForBipolarAxisTarget(
                    state,
                    new PadForge.Engine.Data.MappingSource { Descriptor = engClean, DeviceGuid = deviceGuid, Invert = engInv, HalfAxis = engHalf },
                    slotIndex);
                return (short)Math.Clamp((int)(v * short.MaxValue), short.MinValue, short.MaxValue);
            }

            var desc = ParseDescriptor(descriptor);
            if (!desc.IsValid)
                return 0;

            int rawValue = GetRawValue(state, desc, deviceGuid, slotIndex);

            // Convert unsigned (0–65535) to signed (-32768 to 32767).
            int signed = rawValue - 32768;

            if (desc.Inverted)
                signed = -signed;

            // Clamp to short range.
            return (short)Math.Clamp(signed, short.MinValue, short.MaxValue);
        }

        /// <summary>
        /// Maps a thumbstick axis using both positive and negative descriptors.
        /// When negDescriptor is empty, delegates to MapToThumbAxis (existing behavior).
        /// When both are set (typically buttons), pos pressed → +32767, neg pressed → -32768,
        /// both pressed → 0 (cancel out).
        /// </summary>
        private static short MapToThumbAxisWithNeg(CustomInputState state, string posDescriptor, string negDescriptor,
            string deviceGuid, int slotIndex)
        {
            if (string.IsNullOrWhiteSpace(negDescriptor))
                return MapToThumbAxis(state, posDescriptor, deviceGuid, slotIndex);

            // Both descriptors exist. Treat as digital directions.
            bool posActive = MapToButtonPressed(state, posDescriptor, deviceGuid, slotIndex);
            bool negActive = MapToButtonPressed(state, negDescriptor, deviceGuid, slotIndex);

            if (posActive && negActive) return 0;
            if (posActive) return short.MaxValue;
            if (negActive) return short.MinValue;
            return 0;
        }

        /// <summary>
        /// Maps a Custom Extended trigger-axis input descriptor pair to a
        /// signed short suitable for a trigger slot in
        /// <see cref="RawHidState.Axes"/>. The companion to
        /// <see cref="MapToThumbAxisWithNeg"/> for the trigger half of the
        /// dispatch in <see cref="MapInputToExtendedRaw"/>.
        ///
        /// <para><b>Why a separate mapper.</b> The signed-short axis
        /// representation puts the unsigned 16-bit zero point at
        /// <c>short.MinValue</c> (-32768). A stick with no input rests at
        /// signed <c>0</c> (= wire 50%, centered) — that's the correct rest
        /// for a stick. A trigger with no input rests at signed
        /// <c>short.MinValue</c> (= wire 0%, released) — that's the correct
        /// rest for a trigger. The thumbstick mapper inherits "0 = rest"
        /// from <see cref="MapToThumbAxisSingle"/>'s
        /// <c>if (!desc.IsValid) return 0;</c> guard, which is wrong for
        /// trigger slots; an unmapped Custom Extended trigger axis routed
        /// through the stick mapper paints the wire at 50% (centered)
        /// instead of 0% (released). This mapper substitutes
        /// <see cref="short.MinValue"/> in every "no measurable input" path
        /// so a trigger slot rests at released regardless of how the user
        /// configured (or didn't configure) the descriptor pair.</para>
        ///
        /// <para><b>Valid-descriptor paths are unchanged.</b> A mapped
        /// physical trigger axis goes through the same
        /// <c>MapToThumbAxis</c> codepath the stick mapper uses (raw 0..65535
        /// shifted to signed -32768..+32767), which the trigger slot already
        /// expects: released physical trigger (raw 0) lands at
        /// short.MinValue, fully pressed (raw 65535) at short.MaxValue.
        /// Buttons mapped to a trigger axis behave identically — released
        /// button (raw 0) → short.MinValue, pressed (raw 65535) →
        /// short.MaxValue. Only the rest-when-empty fallback differs.</para>
        ///
        /// <para><b>Pos+neg digital pair.</b> Trigger Mappings don't expose
        /// a negative-direction descriptor (triggers are unidirectional),
        /// so the pair branch shouldn't fire in normal use. Handled defensively
        /// for users who set both via XML edit or a future feature: only
        /// posActive presses the trigger; negActive alone or neither active
        /// reads as released. There's no "negative trigger" to push the
        /// value below released, unlike a stick's left/right pair.</para>
        /// </summary>
        private static short MapToRawTriggerAxis(CustomInputState state, string posDescriptor, string negDescriptor,
            string deviceGuid, int slotIndex)
        {
            // Suppression parity (audit 2026-07-25, C14), see
            // MapToButtonPressedSingle. Trigger rest is short.MinValue.
            if (IsSourceSuppressedPostpone(slotIndex, deviceGuid, posDescriptor)
                && (string.IsNullOrWhiteSpace(negDescriptor)
                    || IsSourceSuppressedPostpone(slotIndex, deviceGuid, negDescriptor)))
                return short.MinValue;
            if (string.IsNullOrWhiteSpace(negDescriptor))
            {
                // Single descriptor: empty → released; valid → analog read;
                // invalid → released (the stick mapper would have returned
                // 0 here, which is wrong for trigger rest).
                if (string.IsNullOrWhiteSpace(posDescriptor))
                    return short.MinValue;
                // Engine-owned families read unipolar [0..1] for a trigger
                // target and map to the wire range (rest = short.MinValue).
                if (TryGetEngineOwnedSource(posDescriptor, out string engClean, out bool engInv, out bool engHalf))
                {
                    float t = PadForge.Engine.Common.Mapping.SourceCoercion.EvaluateForTriggerTarget(
                        state,
                        new PadForge.Engine.Data.MappingSource { Descriptor = engClean, DeviceGuid = deviceGuid, Invert = engInv, HalfAxis = engHalf },
                        slotIndex);
                    return (short)Math.Clamp((int)(t * 65535f) - 32768, short.MinValue, short.MaxValue);
                }
                var desc = ParseDescriptor(posDescriptor);
                if (!desc.IsValid)
                    return short.MinValue;
                return MapToThumbAxis(state, posDescriptor, deviceGuid, slotIndex);
            }

            // Pos+neg digital pair. Triggers are unidirectional, so neg
            // doesn't push below released; it only fails to press.
            bool posActive = MapToButtonPressed(state, posDescriptor, deviceGuid, slotIndex);
            if (posActive) return short.MaxValue;
            return short.MinValue;
        }

        // ─────────────────────────────────────────────
        //  Raw value extraction
        // ─────────────────────────────────────────────

        /// <summary>
        /// Gets the raw unsigned value (0–65535) from the input state based
        /// on the mapping descriptor's type and index.
        /// For buttons, returns 0 or 65535.
        /// For POV, returns axis-equivalent based on direction.
        /// </summary>
        private static int GetRawValue(CustomInputState state, MappingDescriptor desc, string deviceGuid, int slotIndex)
        {
            switch (desc.Type)
            {
                case MapType.Axis:
                    if (desc.Index >= 0 && desc.Index < CustomInputState.MaxAxis)
                        return state.Axis[desc.Index];
                    return 0;

                case MapType.Slider:
                    if (desc.Index >= 0 && desc.Index < CustomInputState.MaxSliders)
                        return state.Sliders[desc.Index];
                    return 0;

                case MapType.Button:
                    if (desc.Index >= 0 && desc.Index < state.Buttons.Length)
                        return state.Buttons[desc.Index] ? 65535 : 0;
                    return 0;

                case MapType.POV:
                    // Map POV direction to axis value, in the held frame (#392).
                    if (desc.Index >= 0 && desc.Index < state.Povs.Length)
                    {
                        int pov = SourceCoercion.GripPov(deviceGuid, slotIndex, state.Povs[desc.Index]);
                        return PovDirectionToAxisValue(pov, desc.PovDirection);
                    }
                    return 32767; // Center

                default:
                    return 0;
            }
        }

        /// <summary>
        /// Converts a POV direction to an axis-equivalent value (0–65535).
        /// For Up/Left directions: active → 0, inactive → 32767.
        /// For Down/Right directions: active → 65535, inactive → 32767.
        /// </summary>
        private static int PovDirectionToAxisValue(int povValue, string direction)
        {
            if (string.IsNullOrEmpty(direction))
                return 32767;

            bool active = IsPovDirectionActive(povValue, direction);

            const System.StringComparison IC = System.StringComparison.OrdinalIgnoreCase;
            if (direction.Equals("up", IC) || direction.Equals("left", IC))
                return active ? 0 : 32767;
            if (direction.Equals("down", IC) || direction.Equals("right", IC))
                return active ? 65535 : 32767;
            return 32767;
        }

        // ─────────────────────────────────────────────
        //  Dead zone processing
        // ─────────────────────────────────────────────

        /// <summary>Test seam for <see cref="ApplyDeadZone"/>. Same
        /// arguments, no behavior of its own.</summary>
        internal static void ApplyDeadZoneForTest(ref short axisX, ref short axisY,
            double deadZoneX, double deadZoneY,
            double antiDeadZoneX, double antiDeadZoneY, double linear,
            double maxRangeX, double maxRangeY,
            double maxRangeXNeg, double maxRangeYNeg,
            double[] lutX, double[] lutY,
            DeadZoneShape shape)
            => ApplyDeadZone(ref axisX, ref axisY, deadZoneX, deadZoneY,
                antiDeadZoneX, antiDeadZoneY, linear, maxRangeX, maxRangeY,
                maxRangeXNeg, maxRangeYNeg, lutX, lutY, shape);

        /// <summary>
        /// Applies deadzone, anti-deadzone, and linear scaling to a pair
        /// of thumbstick axes (X and Y) using the specified deadzone shape algorithm.
        /// </summary>
        private static void ApplyDeadZone(ref short axisX, ref short axisY,
            double deadZoneX, double deadZoneY,
            double antiDeadZoneX, double antiDeadZoneY, double linear,
            double maxRangeX, double maxRangeY,
            double maxRangeXNeg, double maxRangeYNeg,
            double[] lutX, double[] lutY,
            DeadZoneShape shape)
        {
            // Axial: existing independent per-axis behavior.
            if (shape == DeadZoneShape.Axial)
            {
                axisX = ApplySingleDeadZone(axisX, deadZoneX, antiDeadZoneX, linear, maxRangeX, maxRangeXNeg, lutX);
                axisY = ApplySingleDeadZone(axisY, deadZoneY, antiDeadZoneY, linear, maxRangeY, maxRangeYNeg, lutY);
                return;
            }

            // ── Common normalization to [-1, 1] ──
            double nx = axisX / 32768.0;
            double ny = axisY / 32768.0;
            double signX = Math.Sign(nx), signY = Math.Sign(ny);
            double magX = Math.Abs(nx), magY = Math.Abs(ny);
            double dzXn = deadZoneX / 100.0, dzYn = deadZoneY / 100.0;
            // Pick max range based on direction of input.
            double mrXn = (nx >= 0 ? maxRangeX : maxRangeXNeg) / 100.0;
            double mrYn = (ny >= 0 ? maxRangeY : maxRangeYNeg) / 100.0;
            if (mrXn <= dzXn) mrXn = Math.Min(dzXn + 0.01, 1.0);
            if (mrYn <= dzYn) mrYn = Math.Min(dzYn + 0.01, 1.0);

            double remX, remY;

            switch (shape)
            {
                case DeadZoneShape.Radial:
                    ComputeRadial(nx, ny, magX, magY, dzXn, dzYn, mrXn, mrYn,
                        rescale: false, out remX, out remY);
                    break;
                case DeadZoneShape.ScaledRadial:
                    ComputeRadial(nx, ny, magX, magY, dzXn, dzYn, mrXn, mrYn,
                        rescale: true, out remX, out remY);
                    break;
                case DeadZoneShape.SlopedAxial:
                    ComputeSloped(magX, magY, dzXn, dzYn, mrXn, mrYn,
                        rescale: false, out remX, out remY);
                    break;
                case DeadZoneShape.SlopedScaledAxial:
                    ComputeSloped(magX, magY, dzXn, dzYn, mrXn, mrYn,
                        rescale: true, out remX, out remY);
                    break;
                case DeadZoneShape.Hybrid:
                    ComputeHybrid(nx, ny, magX, magY, dzXn, dzYn, mrXn, mrYn,
                        out remX, out remY, out signX, out signY);
                    break;
                default:
                    remX = magX; remY = magY;
                    break;
            }

            // ── Post-DZ pipeline: curve → pair-radial anti-DZ → linear → output ──
            // The curves apply per axis, then the anti-deadzone floors the
            // PAIR: the shapes above already computed remX/remY together, and
            // flooring each axis alone forbade the band (0, anti) per axis,
            // which cut wedge-shaped gaps out of a slow circle at every
            // cardinal (#330: the minor axis jumped from -anti to +anti as it
            // crossed zero). The pair magnitude is taken post-curve so the
            // floor stays exact at every curve, matching the scalar formula's
            // ordering.
            //
            // The curve applies only PAST the deadzone gate (rem > 0): the
            // round-34 rest guard tests the PRE-curve remap, because an
            // authored curve may start above zero (CurveLut keeps a user
            // point at x=0 with y > 0), and looking such a curve up at rest
            // would re-open the rest drift the guard exists to stop.
            double remLutX = remX > 0 && lutX != null
                ? Common.CurveLut.Lookup(lutX, Math.Clamp(remX, 0, 1)) : remX;
            double remLutY = remY > 0 && lutY != null
                ? Common.CurveLut.Lookup(lutY, Math.Clamp(remY, 0, 1)) : remY;
            double pairMag = Math.Sqrt(remLutX * remLutX + remLutY * remLutY);
            // The floor RAMPS in over the configured deadzone ellipse instead
            // of switching at its boundary: rampFactor is the raw pair's
            // elliptical distance (the same measure ComputeRadial's inside
            // test uses), clamped at 1. Outside the ellipse the floor is
            // bit-identical to the plain radial floor. Inside, it scales down
            // linearly, which serves both shape families at once: the radial
            // shapes zero everything inside anyway (the ramp is a no-op), and
            // the Sloped shapes pass center values through by design, where a
            // binary gate produced a 20%-of-range output SNAP the moment a
            // deliberate pull crossed the ellipse, and no gate at all
            // amplified ~2% rest noise into a +/-anti sign-flipping swing.
            // The ramp keeps rest noise at noise scale and full deflection at
            // the full floor, continuously. Axes with a zero deadzone ramp at
            // full strength, the documented dz=0 semantics (any deflection is
            // deliberate by configuration).
            double rampFactor;
            if (dzXn <= 0 && dzYn <= 0)
                rampFactor = 1.0;
            else
            {
                const double dzEps = 1e-10;
                double gx = nx / Math.Max(dzXn, dzEps);
                double gy = ny / Math.Max(dzYn, dzEps);
                rampFactor = Math.Min(1.0, Math.Sqrt(gx * gx + gy * gy));
            }
            axisX = ApplyPostDeadZone(remLutX, signX, antiDeadZoneX * rampFactor, linear, pairMag);
            axisY = ApplyPostDeadZone(remLutY, signY, antiDeadZoneY * rampFactor, linear, pairMag);
        }

        /// <summary>
        /// Post-deadzone processing: anti-deadzone floored over the pair
        /// magnitude, then linear. Input remapped is [0,1] post-curve, sign is
        /// ±1, pairMag is the post-curve magnitude of the (X, Y) pair.
        /// </summary>
        private static short ApplyPostDeadZone(double remapped, double sign,
            double antiDeadZone, double linear, double pairMag)
        {
            // No deflection means no output, anti-deadzone or not. The
            // shaped paths hand back remapped == 0 for a stick inside its
            // deadzone, and the old guard only short-circuited when the
            // anti-deadzone was also zero: with one configured, a resting
            // stick emitted +/-antiDeadZone%, and since the sign comes from
            // the raw reading it flipped with sensor noise, so the axis
            // oscillated between the two at rest. ApplySingleDeadZone, the
            // Axial sibling of this pipeline, returns 0 inside the deadzone
            // unconditionally; this now matches it.
            if (remapped <= 0)
                return 0;

            // Clamped: the field is parsed from persisted text with no upper
            // bound, and a value past 100 would make the radial branch's
            // rescale diverge as pairMag shrinks.
            double adzNorm = Math.Clamp(antiDeadZone / 100.0, 0.0, 1.0);
            // Radial floor (#330): scale the axis so the VECTOR magnitude
            // maps pairMag -> adz + pairMag*(1-adz), direction preserved.
            // On-axis (pairMag == remapped) this is the scalar legacy
            // formula, computed directly so single-axis output is
            // bit-identical to the pre-#330 pipeline. At or past full
            // deflection the floor has nothing to add.
            double floored;
            if (adzNorm <= 0)
                floored = remapped;
            else if (pairMag <= remapped)
                floored = adzNorm + remapped * (1.0 - adzNorm);
            else if (pairMag >= 1.0)
                floored = remapped;
            else
                floored = remapped * ((adzNorm + pairMag * (1.0 - adzNorm)) / pairMag);

            double output = floored;
            if (linear > 0)
            {
                double linearFactor = linear / 100.0;
                output = remapped * linearFactor + floored * (1.0 - linearFactor);
            }

            double result = sign * output * 32767.0;
            return (short)Math.Clamp(result, short.MinValue, short.MaxValue);
        }

        /// <summary>
        /// Radial / Scaled Radial deadzone with elliptical support.
        /// </summary>
        internal static void ComputeRadial(double nx, double ny,
            double magX, double magY,
            double dzXn, double dzYn, double mrXn, double mrYn,
            bool rescale, out double remX, out double remY)
        {
            // If both DZs are zero, no deadzone gating needed.
            if (dzXn <= 0 && dzYn <= 0)
            {
                remX = Math.Min(magX / mrXn, 1.0);
                remY = Math.Min(magY / mrYn, 1.0);
                return;
            }

            // Elliptical distance: (nx/dzX)² + (ny/dzY)² < 1 means inside DZ.
            const double eps = 1e-10;
            double effDzX = Math.Max(dzXn, eps);
            double effDzY = Math.Max(dzYn, eps);
            double edx = nx / effDzX;
            double edy = ny / effDzY;
            double ellipDist = Math.Sqrt(edx * edx + edy * edy);

            if (ellipDist < 1.0)
            {
                remX = 0; remY = 0;
                return;
            }

            if (!rescale)
            {
                // Radial (no rescale): pass through raw magnitudes, clamped at max range.
                remX = Math.Min(magX / mrXn, 1.0);
                remY = Math.Min(magY / mrYn, 1.0);
                return;
            }

            // Scaled Radial: rescale magnitude from [dzR, mrR] to [0, 1].
            double rawMag = Math.Sqrt(nx * nx + ny * ny);
            if (rawMag < eps) { remX = 0; remY = 0; return; }

            double ux = nx / rawMag, uy = ny / rawMag; // unit direction

            // DZ ellipse radius in this direction.
            double dxu = ux / effDzX, dyu = uy / effDzY;
            double dzR = 1.0 / Math.Sqrt(dxu * dxu + dyu * dyu);

            // Max-range ellipse radius in this direction.
            double mxu = ux / mrXn, myu = uy / mrYn;
            double mrR = 1.0 / Math.Sqrt(mxu * mxu + myu * myu);
            if (mrR <= dzR) mrR = dzR + 0.01;

            double scaledMag = Math.Clamp((rawMag - dzR) / (mrR - dzR), 0, 1);

            // Project back to per-axis, maintaining direction.
            remX = scaledMag * Math.Abs(ux);
            remY = scaledMag * Math.Abs(uy);
        }

        /// <summary>
        /// Sloped Axial / Sloped Scaled Axial deadzone.
        /// DZ on each axis scales with the other axis magnitude.
        /// </summary>
        internal static void ComputeSloped(double magX, double magY,
            double dzXn, double dzYn, double mrXn, double mrYn,
            bool rescale, out double remX, out double remY)
        {
            // Effective DZ: when other axis is large, DZ grows → easier cardinal lock.
            // When both are small (near center), DZ shrinks → less center filtering.
            double effDzX = dzXn * magY;
            double effDzY = dzYn * magX;

            if (magX < effDzX)
                remX = 0;
            else if (rescale)
            {
                double range = mrXn - effDzX;
                remX = range > 0 ? Math.Min((magX - effDzX) / range, 1.0) : 0;
            }
            else
                remX = Math.Min(magX / mrXn, 1.0);

            if (magY < effDzY)
                remY = 0;
            else if (rescale)
            {
                double range = mrYn - effDzY;
                remY = range > 0 ? Math.Min((magY - effDzY) / range, 1.0) : 0;
            }
            else
                remY = Math.Min(magY / mrYn, 1.0);
        }

        /// <summary>
        /// Hybrid: Scaled Radial first (center noise), then Sloped Scaled Axial (cardinal precision).
        /// </summary>
        internal static void ComputeHybrid(double nx, double ny,
            double magX, double magY,
            double dzXn, double dzYn, double mrXn, double mrYn,
            out double remX, out double remY, out double signX, out double signY)
        {
            // Stage 1: Scaled Radial
            ComputeRadial(nx, ny, magX, magY, dzXn, dzYn, mrXn, mrYn,
                rescale: true, out double srX, out double srY);

            // Stage 2: Sloped Scaled Axial on the radial output
            // Signs are from the original input.
            signX = Math.Sign(nx);
            signY = Math.Sign(ny);
            ComputeSloped(srX, srY, dzXn, dzYn, 1.0, 1.0,
                rescale: true, out remX, out remY);
        }

        /// <summary>
        /// Parses a DeadZoneShape from a string. Returns ScaledRadial for null/empty/invalid.
        /// </summary>
        private static readonly int s_maxDeadZoneShape =
            System.Linq.Enumerable.Max(
                (int[])Enum.GetValues(typeof(DeadZoneShape)));

        internal static DeadZoneShape ParseDeadZoneShape(string value)
        {
            if (string.IsNullOrEmpty(value)) return DeadZoneShape.ScaledRadial;
            // Range check instead of non-generic Enum.IsDefined, which
            // boxes the int per call on the tuning path (per device per
            // poll tick).
            if (int.TryParse(value, out int v)
                && v >= 0 && v <= s_maxDeadZoneShape)
                return (DeadZoneShape)v;
            return DeadZoneShape.ScaledRadial;
        }

        /// <summary>
        /// A center offset in raw axis counts. The setting is a percentage of the
        /// full axis range (-100 to 100). The live view asks here too.
        /// </summary>
        internal static int CenterOffsetRaw(double offsetPercent) => (int)(offsetPercent / 100.0 * 32768);

        /// <summary>
        /// Applies a center offset, from <see cref="CenterOffsetRaw"/>, to a single axis.
        /// Applied before deadzone processing.
        /// </summary>
        private static short ApplyCenterOffset(short value, int offsetRaw)
            => (short)Math.Clamp(value + offsetRaw, short.MinValue, short.MaxValue);

        /// <summary>
        /// Applies the scroll wheel's center offset to one of its two ways. A way
        /// at exactly 0 stays there: nothing is mapped to it, or a button that is
        /// not pressed. The scroll wheel has no dead zone until the user sets
        /// one, so an offset alone would keep it turning.
        /// </summary>
        private static short ApplyScrollOffset(short value, int offsetRaw)
            => value == 0 ? value : ApplyCenterOffset(value, offsetRaw);

        /// <summary>
        /// Applies deadzone processing to a single axis.
        /// </summary>
        private static short ApplySingleDeadZone(short value, double deadZone, double antiDeadZone, double linear, double maxRangePos = 100, double maxRangeNeg = 100, double[] lut = null)
        {
            if (deadZone <= 0 && antiDeadZone <= 0 && maxRangePos >= 100 && maxRangeNeg >= 100 && lut == null)
                return value;

            // Normalize to float (-1.0 to 1.0).
            double norm = value / 32768.0;
            double sign = Math.Sign(norm);
            double magnitude = Math.Abs(norm);

            // Deadzone: values within the deadzone are zeroed. The explicit
            // zero-deflection guard is belt-and-suspenders here: at exact
            // zero, Math.Sign(0) already zeroed the result at the tail, so
            // this early-out documents the contract rather than changing it.
            // The lane that genuinely had the dz=0 rest hole was the trigger
            // pipeline (ApplyTriggerDeadZone), which has its own guard now.
            if (magnitude <= 0)
                return 0;
            double dzNorm = deadZone / 100.0;
            if (magnitude < dzNorm)
                return 0;

            // Max range: cap the input ceiling so full output is reached at this %.
            // Pick positive or negative direction max range based on input sign.
            double maxNorm = (norm >= 0 ? maxRangePos : maxRangeNeg) / 100.0;
            if (maxNorm <= dzNorm)
                maxNorm = Math.Min(dzNorm + 0.01, 1.0);

            // Remap from [dzNorm, maxNorm] to [0, 1].
            double remapped = Math.Min((magnitude - dzNorm) / (maxNorm - dzNorm), 1.0);

            // Sensitivity curve: spline LUT lookup.
            if (lut != null)
                remapped = Common.CurveLut.Lookup(lut, remapped);

            // Anti-deadzone: offset the output minimum.
            double adzNorm = antiDeadZone / 100.0;
            double output = adzNorm + remapped * (1.0 - adzNorm);

            // Linear adjustment (simplified: 0 = default curve, 100 = fully linear).
            if (linear > 0)
            {
                double linearFactor = linear / 100.0;
                output = remapped * linearFactor + output * (1.0 - linearFactor);
            }

            // Apply sign and clamp to short range.
            double result = sign * output * 32767.0;
            return (short)Math.Clamp(result, short.MinValue, short.MaxValue);
        }

        /// <summary>
        /// Applies deadzone, anti-deadzone, and max range processing to a trigger value (0–65535).
        /// Deadzone: values below the threshold percentage are zeroed.
        /// Max range: caps the input so full physical press maps to this percentage ceiling.
        /// Anti-deadzone: remaps the output so small presses register past the game's deadzone.
        /// </summary>
        // Internal for the trigger-rest lock (#330 audit): the dz=0 phantom
        // pull lived here and the guard needs a direct test.
        internal static ushort ApplyTriggerDeadZone(ushort value, double deadZone, double antiDeadZone, double maxRange, double[] lut = null)
        {
            if (deadZone <= 0 && antiDeadZone <= 0 && maxRange >= 100 && lut == null)
                return value;

            // Normalize to 0.0–1.0.
            double norm = value / 65535.0;

            // Dead zone: values below threshold are zeroed. The explicit
            // zero-deflection check closes the round-34 family's trigger
            // hole (#330 audit): with deadZone == 0 (the shipped default)
            // the strict < below never fired, so a fully released trigger
            // fell through and the anti-deadzone shipped a permanent
            // phantom pull of adz% while the preview showed zero.
            if (norm <= 0)
                return 0;
            double dzNorm = deadZone / 100.0;
            if (norm < dzNorm)
                return 0;

            // Max range: cap the input ceiling.
            double maxNorm = maxRange / 100.0;
            if (maxNorm <= dzNorm)
                maxNorm = dzNorm + 0.01;

            // Remap from [dzNorm, maxNorm] to [0, 1].
            double remapped = Math.Clamp((norm - dzNorm) / (maxNorm - dzNorm), 0.0, 1.0);

            // Sensitivity curve: spline LUT lookup.
            if (lut != null)
                remapped = Common.CurveLut.Lookup(lut, remapped);

            // Anti-deadzone: offset the output minimum.
            double adzNorm = antiDeadZone / 100.0;
            double output = adzNorm + remapped * (1.0 - adzNorm);

            return (ushort)Math.Clamp((int)(output * 65535.0), 0, 65535);
        }

        // Poll-hot parse memo: ApplyPadSettingTuning re-parses ~26 tuning
        // strings per device per tick, and the profiler put
        // System.Number.TryParseFloat on the poll thread inside it. The
        // distinct-string population is tiny (user-entered tuning values), so
        // cache the parse outcome per string. Same shape as the shipped
        // SourceCoercion.s_typeIndexCache. The null sentinel marks an
        // unparseable string, so each call site still gets ITS OWN default.
        //
        // Capped: profile imports deserialize arbitrary strings into these
        // fields, and an uncapped cache would root every distinct key until
        // process exit. Past the cap, values still parse; they just stop
        // being remembered. Ints parse invariant to match the double policy
        // (memoizing a CurrentCulture-sensitive parse would make the first
        // culture win globally).
        private const int ParseCacheCap = 4096;
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, double?>
            s_doubleParseCache = new(StringComparer.Ordinal);
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int?>
            s_intParseCache = new(StringComparer.Ordinal);

        private static double TryParseDoubleStatic(string value, double defaultValue)
        {
            if (string.IsNullOrEmpty(value))
                return defaultValue;
            if (!s_doubleParseCache.TryGetValue(value, out var parsed))
            {
                parsed = double.TryParse(value, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double result)
                    && double.IsFinite(result) ? result : (double?)null;
                if (s_doubleParseCache.Count < ParseCacheCap)
                    s_doubleParseCache[value] = parsed;
            }
            return parsed ?? defaultValue;
        }

        private static int TryParseIntStatic(string value, int defaultValue)
        {
            if (string.IsNullOrEmpty(value))
                return defaultValue;
            if (!s_intParseCache.TryGetValue(value, out var parsed))
            {
                parsed = int.TryParse(value, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out int result)
                    ? result : (int?)null;
                if (s_intParseCache.Count < ParseCacheCap)
                    s_intParseCache[value] = parsed;
            }
            return parsed ?? defaultValue;
        }

        // ─────────────────────────────────────────────
        //  Extended Custom mapping engine
        // ─────────────────────────────────────────────

        /// <summary>Ensures the scratch state's arrays match the layout
        /// shape (reallocates only on a layout edit).</summary>
        private static void EnsureRawShape(ref RawHidState raw, CustomControllerLayout cfg)
        {
            int nAxes = Math.Min(cfg.Axes, 8);
            int nBtnWords = (Math.Min(cfg.Buttons, 128) + 31) / 32;
            int nPovs = Math.Min(cfg.Povs, 4);
            if (raw.Axes == null || raw.Axes.Length != nAxes) raw.Axes = new short[nAxes];
            if (raw.Buttons == null || raw.Buttons.Length != nBtnWords) raw.Buttons = new uint[nBtnWords];
            if (raw.Povs == null || raw.Povs.Length != nPovs) raw.Povs = new int[nPovs];
            if (raw.HardwareAxes == null || raw.HardwareAxes.Length != nAxes) raw.HardwareAxes = new short[nAxes];
        }

        private static bool RawContentEquals(in RawHidState a, RawHidState b)
        {
            static bool Eq(short[] x, short[] y)
            {
                if (x == null || y == null || x.Length != y.Length) return false;
                for (int i = 0; i < x.Length; i++) if (x[i] != y[i]) return false;
                return true;
            }
            if (b.Axes == null && b.Buttons == null && b.Povs == null) return false;
            if (!Eq(a.Axes, b.Axes) || !Eq(a.HardwareAxes, b.HardwareAxes)) return false;
            if (a.Buttons == null || b.Buttons == null || a.Buttons.Length != b.Buttons.Length) return false;
            for (int i = 0; i < a.Buttons.Length; i++) if (a.Buttons[i] != b.Buttons[i]) return false;
            if (a.Povs == null || b.Povs == null || a.Povs.Length != b.Povs.Length) return false;
            for (int i = 0; i < a.Povs.Length; i++) if (a.Povs[i] != b.Povs[i]) return false;
            return true;
        }

        private static RawHidState RawCopyOf(in RawHidState src)
        {
            var dst = new RawHidState
            {
                Axes = (short[])src.Axes.Clone(),
                Buttons = (uint[])src.Buttons.Clone(),
                Povs = (int[])src.Povs.Clone(),
                HardwareAxes = (short[])src.HardwareAxes.Clone(),
            };
            return dst;
        }

        /// <summary>Activation threshold for a physical trigger AXIS
        /// feeding a digital trigger-click button (ZL/ZR): ZERO, meaning
        /// strictly-positive detection. DS4/DualSense hardware asserts
        /// the digital trigger follower on ANY nonzero analog value, and
        /// HIDMaestro's own virtual DS4/DualSense derives the bit the
        /// same way (HidReportBuilder trigger-to-button derivation:
        /// "any nonzero trigger value automatically engages the
        /// corresponding descriptor button", value &gt; 0). The eval
        /// floors treat a zero effective threshold as value &gt; 0.</summary>
        private const int TriggerClickActivationPercent = 0;

        /// <summary>
        /// Maps a CustomInputState to a RawHidState using the PadSetting's Extended
        /// dictionary-based mappings. Used for custom Extended configurations with
        /// arbitrary numbers of axes, buttons, and POVs.
        /// </summary>
        internal static void MapInputToExtendedRaw(ref RawHidState raw,
            CustomInputState state, PadSetting ps,
            CustomControllerLayout cfg,
            MappingSet mappingSet, string thisDeviceGuid, int slotIndex)
        {
            raw.Clear(); // POVs need to start centered
            int vgt = TryParseIntStatic(ps.AxisToButtonThreshold, 50);

            // ── Axes ── (MappingSet-first; fall back to legacy single-source)
            // Raw Extended axes use signed short internally. Each submit path
            // converts them to its own wire range (SubmitRawHidState shifts by
            // 32768 and divides by 65535 into HIDMaestro's 0..1 range), and
            // every path keeps the natural direction: signed negative is the
            // low end (up/left), signed positive the high end (down/right).
            // Stick slots rest at signed 0 (= wire 50%); trigger slots rest at
            // short.MinValue (= wire 0%). Different MappingSet evaluator per slot
            // type so an unmapped trigger doesn't sit at 50% on the wire.
            for (int i = 0; i < cfg.Axes && i < raw.Axes.Length; i++)
            {
                string axisKey = CachedName(ref _extAxisNames, i, "RawAxis");
                bool isTrigger = cfg.IsTriggerSlot(i);
                short axisValue;
                if (isTrigger
                    ? TryEvaluateMappingSetRawTrigger(state, mappingSet, thisDeviceGuid, slotIndex, axisKey, out axisValue)
                    : TryEvaluateMappingSetBipolarAxis(state, mappingSet, thisDeviceGuid, slotIndex, axisKey, out axisValue,
                        stickX: cfg.IsStickX(i)))
                {
                    raw.Axes[i] = axisValue;
                }
                else
                {
                    string posDesc = ps.GetRawMapping(axisKey);
                    string negDesc = ps.GetRawMapping(CachedName(ref _extAxisNegNames, i, "RawAxis", "Neg"));
                    raw.Axes[i] = isTrigger
                        ? MapToRawTriggerAxis(state, posDesc, negDesc, thisDeviceGuid, slotIndex)
                        : MapToThumbAxisWithNeg(state, posDesc, negDesc, thisDeviceGuid, slotIndex);
                }
            }

            // ── Buttons ──
            for (int i = 0; i < cfg.Buttons; i++)
            {
                string key = CachedName(ref _extBtnNames, i, "RawBtn");
                // Trigger-click buttons (the profile layout's
                // LeftTriggerClick / RightTriggerClick roles, e.g. ZL/ZR
                // on the Switch Pro) fed by a physical trigger axis must
                // fire at press DETECTION, the way PlayStation pads
                // assert their digital trigger followers, not at the
                // generic 50% axis-to-button midpoint. An explicit
                // per-row threshold still wins; only the unset default
                // changes.
                int tgt = (cfg.TriggerClickButtonMask & (1 << i)) != 0
                    ? TriggerClickActivationPercent : vgt;
                bool pressed;
                if (TryEvaluateMappingSetButton(state, mappingSet, thisDeviceGuid,
                        slotIndex, key, tgt, out pressed))
                {
                    if (pressed) raw.SetButton(i, true);
                }
                else
                {
                    string desc = ps.GetRawMapping(key);
                    if (MapToButtonPressed(state, desc, thisDeviceGuid, slotIndex, TryParseIntStatic(ps.GetMappingDeadZone(key), 0), tgt, ps.GetMappingBidirectional(key) == "1"))
                        raw.SetButton(i, true);
                }
            }

            // ── POVs ──
            for (int p = 0; p < cfg.Povs && p < raw.Povs.Length; p++)
            {
                string upKey = CachedName(ref _extPovUpNames, p, "RawPov", "Up"),
                       downKey = CachedName(ref _extPovDownNames, p, "RawPov", "Down");
                string leftKey = CachedName(ref _extPovLeftNames, p, "RawPov", "Left"),
                       rightKey = CachedName(ref _extPovRightNames, p, "RawPov", "Right");
                bool up = EvalRawDirection(state, ps, mappingSet, thisDeviceGuid, slotIndex, upKey, vgt);
                bool down = EvalRawDirection(state, ps, mappingSet, thisDeviceGuid, slotIndex, downKey, vgt);
                bool left = EvalRawDirection(state, ps, mappingSet, thisDeviceGuid, slotIndex, leftKey, vgt);
                bool right = EvalRawDirection(state, ps, mappingSet, thisDeviceGuid, slotIndex, rightKey, vgt);

                raw.Povs[p] = DirectionToContinuousPov(up, down, left, right);
            }

            // Pre-tuning frame for calibration capture / preview cold dot:
            // everything below mutates raw.Axes in place. Copy into the
            // scratch's own buffer (EnsureRawShape sized it).
            Array.Copy(raw.Axes, raw.HardwareAxes, raw.Axes.Length);

            // ── Deadzones ──
            // Apply stick/trigger deadzones using the same axis layout as
            // ExtendedSlotConfig.ComputeAxisLayout (interleaved groups of X,Y,T).
            int interleave = Math.Min(cfg.Sticks, cfg.Triggers);
            for (int g = 0; g < cfg.Sticks; g++)
            {
                int xi = g < interleave ? g * 3 : interleave * 3 + (g - interleave) * 2;
                int yi = xi + 1;
                if (xi >= raw.Axes.Length || yi >= raw.Axes.Length) break;

                double dzX, dzY, adzX, adzY, lin, cofX = 0, cofY = 0, mrX = 100, mrY = 100, mrXN = 100, mrYN = 100;
                double[] lutX = null, lutY = null;
                string boundaryMap = null; // #174: sticks 0/1 only; custom sticks deferred.
                DeadZoneShape dzShape;
                switch (g)
                {
                    case 0:
                        dzShape = ParseDeadZoneShape(ps.LeftThumbDeadZoneShape);
                        boundaryMap = ps.LeftThumbBoundaryMap;
                        dzX = TryParseDoubleStatic(ps.LeftThumbDeadZoneX, 0);
                        dzY = TryParseDoubleStatic(ps.LeftThumbDeadZoneY, 0);
                        adzX = TryParseDoubleStatic(ps.LeftThumbAntiDeadZoneX, 0);
                        adzY = TryParseDoubleStatic(ps.LeftThumbAntiDeadZoneY, 0);
                        lin = TryParseDoubleStatic(ps.LeftThumbLinear, 0);
                        lutX = Common.CurveLut.GetOrBuild(ps.LeftThumbSensitivityCurveX);
                        lutY = Common.CurveLut.GetOrBuild(ps.LeftThumbSensitivityCurveY);
                        cofX = TryParseDoubleStatic(ps.LeftThumbCenterOffsetX, 0);
                        cofY = TryParseDoubleStatic(ps.LeftThumbCenterOffsetY, 0);
                        mrX = TryParseDoubleStatic(ps.LeftThumbMaxRangeX, 100);
                        mrY = TryParseDoubleStatic(ps.LeftThumbMaxRangeY, 100);
                        mrXN = TryParseDoubleStatic(ps.LeftThumbMaxRangeXNeg, mrX);
                        mrYN = TryParseDoubleStatic(ps.LeftThumbMaxRangeYNeg, mrY);
                        break;
                    case 1:
                        dzShape = ParseDeadZoneShape(ps.RightThumbDeadZoneShape);
                        boundaryMap = ps.RightThumbBoundaryMap;
                        dzX = TryParseDoubleStatic(ps.RightThumbDeadZoneX, 0);
                        dzY = TryParseDoubleStatic(ps.RightThumbDeadZoneY, 0);
                        adzX = TryParseDoubleStatic(ps.RightThumbAntiDeadZoneX, 0);
                        adzY = TryParseDoubleStatic(ps.RightThumbAntiDeadZoneY, 0);
                        lin = TryParseDoubleStatic(ps.RightThumbLinear, 0);
                        lutX = Common.CurveLut.GetOrBuild(ps.RightThumbSensitivityCurveX);
                        lutY = Common.CurveLut.GetOrBuild(ps.RightThumbSensitivityCurveY);
                        cofX = TryParseDoubleStatic(ps.RightThumbCenterOffsetX, 0);
                        cofY = TryParseDoubleStatic(ps.RightThumbCenterOffsetY, 0);
                        mrX = TryParseDoubleStatic(ps.RightThumbMaxRangeX, 100);
                        mrY = TryParseDoubleStatic(ps.RightThumbMaxRangeY, 100);
                        mrXN = TryParseDoubleStatic(ps.RightThumbMaxRangeXNeg, mrX);
                        mrYN = TryParseDoubleStatic(ps.RightThumbMaxRangeYNeg, mrY);
                        break;
                    default:
                        // Custom Extended sticks 2+: read all settings from
                        // Extended dictionary (key order documented at
                        // ExtStickKeys).
                        var sk = ExtStickKeys(g);
                        dzShape = ParseDeadZoneShape(ps.GetRawMapping(sk[0]));
                        dzX = TryParseDoubleStatic(ps.GetRawMapping(sk[1]), 0);
                        dzY = TryParseDoubleStatic(ps.GetRawMapping(sk[2]), 0);
                        adzX = TryParseDoubleStatic(ps.GetRawMapping(sk[3]), 0);
                        adzY = TryParseDoubleStatic(ps.GetRawMapping(sk[4]), 0);
                        lin = TryParseDoubleStatic(ps.GetRawMapping(sk[5]), 0);
                        lutX = Common.CurveLut.GetOrBuild(ps.GetRawMapping(sk[6]));
                        lutY = Common.CurveLut.GetOrBuild(ps.GetRawMapping(sk[7]));
                        cofX = TryParseDoubleStatic(ps.GetRawMapping(sk[8]), 0);
                        cofY = TryParseDoubleStatic(ps.GetRawMapping(sk[9]), 0);
                        mrX = TryParseDoubleStatic(ps.GetRawMapping(sk[10]), 100);
                        mrY = TryParseDoubleStatic(ps.GetRawMapping(sk[11]), 100);
                        mrXN = TryParseDoubleStatic(ps.GetRawMapping(sk[12]), mrX);
                        mrYN = TryParseDoubleStatic(ps.GetRawMapping(sk[13]), mrY);
                        break;
                }
                int offX = CenterOffsetRaw(cofX), offY = CenterOffsetRaw(cofY);
                raw.Axes[xi] = ApplyCenterOffset(raw.Axes[xi], offX);
                raw.Axes[yi] = ApplyCenterOffset(raw.Axes[yi], offY);
                // #174: circular reshape before the dead zone, same order and
                // no-op-when-null semantics as the main gamepad path above.
                Common.StickBoundary.Reshape(ref raw.Axes[xi], ref raw.Axes[yi],
                    Common.StickBoundary.GetOrBuild(boundaryMap, offX, offY));
                ApplyDeadZone(ref raw.Axes[xi], ref raw.Axes[yi],
                    dzX, dzY, adzX, adzY, lin, mrX, mrY, mrXN, mrYN, lutX, lutY, dzShape);
                // NO speed multiplier here. This function serves Extended and
                // Nintendo raw-HID slots, whose sticks are absolute-position
                // gamepad sticks: the stage above has already mapped full
                // deflection to full scale, so a multiplier can only rescale
                // partial deflections and clip. The per-axis response curves
                // own the shaping (owner ruling 2026-07-27). The keyboard-and-
                // mouse rate outputs get the knob, in MapInputToKbmRaw.
            }

            for (int g = 0; g < cfg.Triggers; g++)
            {
                int ti = g < interleave ? g * 3 + 2
                       : interleave * 3 + Math.Max(0, cfg.Sticks - interleave) * 2 + (g - interleave);
                if (ti >= raw.Axes.Length) break;

                double dz, adz, maxR;
                double[] tlut;
                switch (g)
                {
                    case 0:
                        dz = TryParseDoubleStatic(ps.LeftTriggerDeadZone, 0);
                        adz = TryParseDoubleStatic(ps.LeftTriggerAntiDeadZone, 0);
                        maxR = TryParseDoubleStatic(ps.LeftTriggerMaxRange, 100);
                        tlut = Common.CurveLut.GetOrBuild(ps.LeftTriggerSensitivityCurve);
                        break;
                    case 1:
                        dz = TryParseDoubleStatic(ps.RightTriggerDeadZone, 0);
                        adz = TryParseDoubleStatic(ps.RightTriggerAntiDeadZone, 0);
                        maxR = TryParseDoubleStatic(ps.RightTriggerMaxRange, 100);
                        tlut = Common.CurveLut.GetOrBuild(ps.RightTriggerSensitivityCurve);
                        break;
                    default:
                        // Custom Extended triggers 2+: read from Extended
                        // dictionary (key order documented at ExtTriggerKeys).
                        var tk = ExtTriggerKeys(g);
                        dz = TryParseDoubleStatic(ps.GetRawMapping(tk[0]), 0);
                        adz = TryParseDoubleStatic(ps.GetRawMapping(tk[1]), 0);
                        maxR = TryParseDoubleStatic(ps.GetRawMapping(tk[2]), 100);
                        tlut = Common.CurveLut.GetOrBuild(ps.GetRawMapping(tk[3]));
                        break;
                }
                // Triggers use signed short in raw path; convert to unsigned 16-bit range,
                // apply trigger deadzone, then convert back.
                ushort asUshort = (ushort)(raw.Axes[ti] - short.MinValue);
                asUshort = ApplyTriggerDeadZone(asUshort, dz, adz, maxR, tlut);
                // Back to signed short range
                raw.Axes[ti] = (short)(asUshort + short.MinValue);
            }

        }

        /// <summary>Evaluates one Extended POV-direction button, preferring
        /// the per-VC MappingSet row when present.</summary>
        private static bool EvalRawDirection(CustomInputState state, PadSetting ps,
            MappingSet mappingSet, string thisDeviceGuid, int slotIndex,
            string key, int globalThreshold)
        {
            if (TryEvaluateMappingSetButton(state, mappingSet, thisDeviceGuid,
                    slotIndex, key, globalThreshold, out bool pressed))
                return pressed;
            return MapToButtonPressed(state, ps.GetRawMapping(key),
                thisDeviceGuid, slotIndex,
                TryParseIntStatic(ps.GetMappingDeadZone(key), 0), globalThreshold,
                ps.GetMappingBidirectional(key) == "1");
        }

        /// <summary>
        /// Converts 4 direction booleans to a continuous POV value (0-35900, -1=centered).
        /// </summary>
        private static int DirectionToContinuousPov(bool up, bool down, bool left, bool right)
        {
            if (up && right) return 4500;
            if (right && down) return 13500;
            if (down && left) return 22500;
            if (left && up) return 31500;
            if (up) return 0;
            if (right) return 9000;
            if (down) return 18000;
            if (left) return 27000;
            return -1; // Centered
        }

        // ─────────────────────────────────────────────
        //  MIDI mapping engine
        // ─────────────────────────────────────────────

        /// <summary>
        /// Maps a CustomInputState to a MidiRawState using Midi dictionary-based
        /// mappings. CC values are mapped from signed axis range to 0-127 MIDI range.
        /// Notes are mapped as boolean on/off.
        /// </summary>
        private static void EnsureMidiShape(ref MidiRawState raw, int ccCount, int noteCount)
        {
            if (raw.CcValues == null || raw.CcValues.Length != ccCount) raw.CcValues = new byte[ccCount];
            if (raw.Notes == null || raw.Notes.Length != noteCount) raw.Notes = new bool[noteCount];
        }

        private static bool MidiContentEquals(in MidiRawState a, MidiRawState b)
        {
            if (b.CcValues == null || b.Notes == null) return false;
            if (a.CcValues.Length != b.CcValues.Length || a.Notes.Length != b.Notes.Length) return false;
            for (int i = 0; i < a.CcValues.Length; i++) if (a.CcValues[i] != b.CcValues[i]) return false;
            for (int i = 0; i < a.Notes.Length; i++) if (a.Notes[i] != b.Notes[i]) return false;
            return true;
        }

        private static void MapInputToMidiRaw(ref MidiRawState raw,
            CustomInputState state, PadSetting ps,
            int ccCount, int noteCount,
            MappingSet mappingSet, string thisDeviceGuid, int slotIndex)
        {
            raw.Clear();
            int mgt = TryParseIntStatic(ps.AxisToButtonThreshold, 50);

            // CCs — map each from input axis to 0-127. Prefer the per-VC
            // MappingSet (multi-source, combine-mode, Custom-formula aware)
            // when a row exists for the target; fall back to legacy
            // single-source PadSetting fields for un-resaved configs.
            for (int i = 0; i < ccCount; i++)
            {
                string ccKey = CachedName(ref _midiCcNames, i, "MidiCC");
                short axisValue;
                if (!TryEvaluateMappingSetBipolarAxis(state, mappingSet, thisDeviceGuid,
                        slotIndex, ccKey, out axisValue))
                {
                    string posDesc = ps.GetMidiMapping(ccKey);
                    string negDesc = ps.GetMidiMapping(CachedName(ref _midiCcNegNames, i, "MidiCC", "Neg"));
                    axisValue = MapToThumbAxisWithNeg(state, posDesc, negDesc, thisDeviceGuid, slotIndex);
                }
                // Convert signed short (-32768..32767) to MIDI range (0..127)
                raw.CcValues[i] = (byte)((axisValue + 32768) * 127 / 65535);
            }

            // Notes — map each as boolean. Same MappingSet-first dispatch.
            for (int i = 0; i < noteCount; i++)
            {
                string key = CachedName(ref _midiNoteNames, i, "MidiNote");
                bool pressed;
                if (!TryEvaluateMappingSetButton(state, mappingSet, thisDeviceGuid,
                        slotIndex, key, mgt, out pressed))
                {
                    string desc = ps.GetMidiMapping(key);
                    pressed = MapToButtonPressed(state, desc, thisDeviceGuid, slotIndex, TryParseIntStatic(ps.GetMappingDeadZone(key), 0), mgt, ps.GetMappingBidirectional(key) == "1");
                }
                raw.Notes[i] = pressed;
            }

        }

        // ─────────────────────────────────────────────
        //  VR raw state mapping (issue #49)
        // ─────────────────────────────────────────────

        /// <summary>
        /// Maps a CustomInputState to a VrRawState using the Vr
        /// dictionary-based mappings. Sticks are bipolar shorts, triggers
        /// and grips one-sided 0..32767, buttons the HMVRButton bit
        /// vocabulary from <see cref="VrLayout"/>.
        /// </summary>
        private static VrRawState MapInputToVrRaw(CustomInputState state, PadSetting ps,
            MappingSet mappingSet, string thisDeviceGuid, int slotIndex)
        {
            var raw = new VrRawState();
            int vgt = TryParseIntStatic(ps.AxisToButtonThreshold, 50);

            raw.Left.Buttons = EvalVrButtons(state, ps, mappingSet, thisDeviceGuid,
                slotIndex, VrLayout.LeftButtonKeys, vgt);
            raw.Right.Buttons = EvalVrButtons(state, ps, mappingSet, thisDeviceGuid,
                slotIndex, VrLayout.RightButtonKeys, vgt);

            raw.Left.StickX = EvalVrBipolar(state, ps, mappingSet, thisDeviceGuid,
                slotIndex, VrLayout.LStickX, "VrLStickXNeg");
            raw.Left.StickY = EvalVrBipolar(state, ps, mappingSet, thisDeviceGuid,
                slotIndex, VrLayout.LStickY, "VrLStickYNeg");
            raw.Right.StickX = EvalVrBipolar(state, ps, mappingSet, thisDeviceGuid,
                slotIndex, VrLayout.RStickX, "VrRStickXNeg");
            raw.Right.StickY = EvalVrBipolar(state, ps, mappingSet, thisDeviceGuid,
                slotIndex, VrLayout.RStickY, "VrRStickYNeg");

            raw.Left.Trigger = EvalVrTrigger(state, ps, mappingSet, thisDeviceGuid,
                slotIndex, VrLayout.LTrigger, "VrLTriggerNeg");
            raw.Left.Grip = EvalVrTrigger(state, ps, mappingSet, thisDeviceGuid,
                slotIndex, VrLayout.LGrip, "VrLGripNeg");
            raw.Right.Trigger = EvalVrTrigger(state, ps, mappingSet, thisDeviceGuid,
                slotIndex, VrLayout.RTrigger, "VrRTriggerNeg");
            raw.Right.Grip = EvalVrTrigger(state, ps, mappingSet, thisDeviceGuid,
                slotIndex, VrLayout.RGrip, "VrRGripNeg");

            return raw;
        }

        /// <summary>Evaluates one hand's button byte. Index i is HMVRButton
        /// bit position 1&lt;&lt;i; bit 5 (TriggerClick) fires at press
        /// DETECTION like the Extended trigger-click roles, not at the
        /// generic 50% axis-to-button midpoint.</summary>
        private static byte EvalVrButtons(CustomInputState state, PadSetting ps,
            MappingSet mappingSet, string thisDeviceGuid, int slotIndex,
            string[] keys, int vgt)
        {
            byte bits = 0;
            for (int i = 0; i < keys.Length; i++)
            {
                string key = keys[i];
                int tgt = i == 5 ? TriggerClickActivationPercent : vgt;
                bool pressed;
                if (!TryEvaluateMappingSetButton(state, mappingSet, thisDeviceGuid,
                        slotIndex, key, tgt, out pressed))
                {
                    string desc = ps.GetVrMapping(key);
                    pressed = MapToButtonPressed(state, desc, thisDeviceGuid, slotIndex,
                        TryParseIntStatic(ps.GetMappingDeadZone(key), 0), tgt,
                        ps.GetMappingBidirectional(key) == "1");
                }
                if (pressed) bits |= (byte)(1 << i);
            }
            return bits;
        }

        private static short EvalVrBipolar(CustomInputState state, PadSetting ps,
            MappingSet mappingSet, string thisDeviceGuid, int slotIndex,
            string key, string negKey)
        {
            if (TryEvaluateMappingSetBipolarAxis(state, mappingSet, thisDeviceGuid,
                    slotIndex, key, out short v))
                return v;
            return MapToThumbAxisWithNeg(state, ps.GetVrMapping(key),
                ps.GetVrMapping(negKey), thisDeviceGuid, slotIndex);
        }

        private static short EvalVrTrigger(CustomInputState state, PadSetting ps,
            MappingSet mappingSet, string thisDeviceGuid, int slotIndex,
            string key, string negKey)
        {
            short v;
            if (!TryEvaluateMappingSetRawTrigger(state, mappingSet, thisDeviceGuid,
                    slotIndex, key, out v))
                v = MapToRawTriggerAxis(state, ps.GetVrMapping(key),
                    ps.GetVrMapping(negKey), thisDeviceGuid, slotIndex);
            // Signed trigger domain (short.MinValue = released) → the
            // VrHandRaw one-sided 0..32767 domain.
            return (short)((v + 32768) >> 1);
        }

        // ─────────────────────────────────────────────
        //  KBM raw state mapping
        // ─────────────────────────────────────────────

        /// <summary>
        /// Virtual key codes used for KBM mapping targets.
        /// Order matches InitializeKeyboardMouseMappings() in PadViewModel.
        /// </summary>
        private static readonly byte[] KbmKeyVkCodes;
        private static readonly int KbmKeyCount;

        /// <summary>True when the key index has a Keyboard + Mouse row, so
        /// the preview draws it clickable.</summary>
        internal static bool IsKbmKeyTarget(int vk)
            => vk >= 0 && vk <= 0xFF && Array.IndexOf(KbmKeyVkCodes, (byte)vk) >= 0;

        // ── Interpolated-key name tables (audit 1n) ──
        // The mapping dictionaries are keyed by a closed, index-driven
        // vocabulary ("KbmKey41", "RawAxis3", "MidiCC7", ...).
        // Interpolating those keys per poll allocated ~100k strings/s of
        // gen0 on the poll thread; these tables cache each name on first
        // use. Poll-thread only, like the mappers that read them.
        private static readonly string[] KbmKeyNames;
        private static readonly string[] KbmMBtnNames =
            { "KbmMBtn0", "KbmMBtn1", "KbmMBtn2", "KbmMBtn3", "KbmMBtn4" };
        private static string[] _extAxisNames = System.Array.Empty<string>();
        private static string[] _extAxisNegNames = System.Array.Empty<string>();
        private static string[] _extBtnNames = System.Array.Empty<string>();
        private static string[] _extPovUpNames = System.Array.Empty<string>();
        private static string[] _extPovDownNames = System.Array.Empty<string>();
        private static string[] _extPovLeftNames = System.Array.Empty<string>();
        private static string[] _extPovRightNames = System.Array.Empty<string>();
        private static string[][] _extStickKeys = System.Array.Empty<string[]>();
        private static string[][] _extTriggerKeys = System.Array.Empty<string[]>();
        private static string[] _midiCcNames = System.Array.Empty<string>();
        private static string[] _midiCcNegNames = System.Array.Empty<string>();
        private static string[] _midiNoteNames = System.Array.Empty<string>();

        private static string CachedName(ref string[] table, int index, string prefix, string suffix = "")
        {
            var t = table;
            if ((uint)index < (uint)t.Length) return t[index];
            var grown = new string[Math.Max(index + 1, Math.Max(8, t.Length * 2))];
            System.Array.Copy(t, grown, t.Length);
            for (int i = t.Length; i < grown.Length; i++)
                grown[i] = prefix + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + suffix;
            table = grown;
            return grown[index];
        }

        /// <summary>Per-stick Extended tuning keys, order: DzShape, DzX, DzY,
        /// AdzX, AdzY, Linear, CurveX, CurveY, CofX, CofY, MrX, MrY, MrXN,
        /// MrYN (indices 0-13).</summary>
        private static string[] ExtStickKeys(int g)
        {
            var t = _extStickKeys;
            if ((uint)g < (uint)t.Length) return t[g];
            var grown = new string[g + 1][];
            System.Array.Copy(t, grown, t.Length);
            for (int i = t.Length; i < grown.Length; i++)
            {
                string p = "RawStick" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                grown[i] = new[]
                {
                    p + "DzShape", p + "DzX", p + "DzY", p + "AdzX", p + "AdzY",
                    p + "Linear", p + "CurveX", p + "CurveY", p + "CofX", p + "CofY",
                    p + "MrX", p + "MrY", p + "MrXN", p + "MrYN",
                };
            }
            _extStickKeys = grown;
            return grown[g];
        }

        /// <summary>Per-trigger Extended tuning keys, order: Dz, Adz, Mr,
        /// Curve (indices 0-3).</summary>
        private static string[] ExtTriggerKeys(int g)
        {
            var t = _extTriggerKeys;
            if ((uint)g < (uint)t.Length) return t[g];
            var grown = new string[g + 1][];
            System.Array.Copy(t, grown, t.Length);
            for (int i = t.Length; i < grown.Length; i++)
            {
                string p = "RawTrigger" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                grown[i] = new[] { p + "Dz", p + "Adz", p + "Mr", p + "Curve" };
            }
            _extTriggerKeys = grown;
            return grown[g];
        }

        static InputManager()
        {
            // Build the full list of VK codes that KBM supports
            var vks = new System.Collections.Generic.List<byte>(128);

            // Letters A-Z (0x41-0x5A)
            for (int i = 0; i < 26; i++) vks.Add((byte)(0x41 + i));
            // Numbers 0-9 (0x30-0x39)
            for (int i = 0; i <= 9; i++) vks.Add((byte)(0x30 + i));
            // Function keys F1-F12 (0x70-0x7B)
            for (int i = 0; i < 12; i++) vks.Add((byte)(0x70 + i));
            // Modifiers
            vks.Add(0xA0); vks.Add(0xA1); // L/R Shift
            vks.Add(0xA2); vks.Add(0xA3); // L/R Ctrl
            vks.Add(0xA4); vks.Add(0xA5); // L/R Alt
            // Special keys
            vks.Add(0x20); vks.Add(0x0D); vks.Add(0x1B); vks.Add(0x09); vks.Add(0x08); vks.Add(0x14);
            // The four lock and system keys the mapping grid has always offered.
            // This list is what the mapping walk iterates, so a target the grid
            // advertises and this set omits is a row that saves, shows a binding
            // and never fires.
            vks.Add(0x90); vks.Add(0x91); vks.Add(0x2C); vks.Add(0x13);
            // Windows and Menu. The preview keyboard draws all three and treats
            // them as click-to-record targets, so leaving them out here made
            // those three keys dead on both surfaces at once.
            vks.Add(0x5B); vks.Add(0x5C); vks.Add(0x5D);
            // Navigation
            vks.Add(0x26); vks.Add(0x28); vks.Add(0x25); vks.Add(0x27); // arrows
            vks.Add(0x24); vks.Add(0x23); vks.Add(0x21); vks.Add(0x22); // home/end/pgup/pgdn
            vks.Add(0x2D); vks.Add(0x2E); // insert/delete
            // Punctuation
            vks.Add(0xBA); vks.Add(0xBB); vks.Add(0xBC); vks.Add(0xBD);
            vks.Add(0xBE); vks.Add(0xBF); vks.Add(0xC0); vks.Add(0xDB);
            vks.Add(0xDC); vks.Add(0xDD); vks.Add(0xDE);
            // Numpad 0-9
            for (int i = 0; i <= 9; i++) vks.Add((byte)(0x60 + i));
            // Numpad operators
            vks.Add(0x6A); vks.Add(0x6B); vks.Add(0x6D); vks.Add(0x6E); vks.Add(0x6F);
            // Numpad Enter, kept at its own index (RawInputListener.NumpadEnterKey).
            // The preview keyboard draws it, so leaving it out made that key dead.
            vks.Add(0x88);
            // F13-F24, the non-US and Japanese keys, and the media keys, from
            // the table the grid and the SOCD list read too.
            vks.AddRange(KbmExtraKeys.Vks);

            KbmKeyVkCodes = vks.ToArray();
            KbmKeyCount = KbmKeyVkCodes.Length;

            KbmKeyNames = new string[KbmKeyCount];
            for (int i = 0; i < KbmKeyCount; i++)
                KbmKeyNames[i] = $"KbmKey{KbmKeyVkCodes[i]:X2}";
        }

        /// <summary>
        /// Maps a CustomInputState to a KbmRawState using KBM dictionary-based mappings.
        /// Keys are mapped as button presses, mouse axes as signed deltas.
        /// </summary>
        private static KbmRawState MapInputToKbmRaw(CustomInputState state, PadSetting ps,
            MappingSet mappingSet, string thisDeviceGuid, int slotIndex)
        {
            var raw = new KbmRawState();
            int kgt = TryParseIntStatic(ps.AxisToButtonThreshold, 50);

            // Map keyboard keys — MappingSet-first, fall back to legacy
            // single-source for un-resaved configs.
            for (int i = 0; i < KbmKeyCount; i++)
            {
                byte vk = KbmKeyVkCodes[i];
                string key = KbmKeyNames[i];
                bool pressed;
                if (TryEvaluateMappingSetButton(state, mappingSet, thisDeviceGuid,
                        slotIndex, key, kgt, out pressed))
                {
                    if (pressed) raw.SetKey(vk, true);
                }
                else
                {
                    string desc = ps.GetKbmMapping(key);
                    if (!string.IsNullOrEmpty(desc) && MapToButtonPressed(state, desc, thisDeviceGuid, slotIndex, TryParseIntStatic(ps.GetMappingDeadZone(key), 0), kgt, ps.GetMappingBidirectional(key) == "1"))
                        raw.SetKey(vk, true);
                }
            }

            // Map mouse buttons (0=LMB, 1=RMB, 2=MMB, 3=X1, 4=X2)
            for (int i = 0; i < 5; i++)
            {
                string key = KbmMBtnNames[i];
                bool pressed;
                if (TryEvaluateMappingSetButton(state, mappingSet, thisDeviceGuid,
                        slotIndex, key, kgt, out pressed))
                {
                    if (pressed) raw.SetMouseButton(i, true);
                }
                else
                {
                    string desc = ps.GetKbmMapping(key);
                    if (!string.IsNullOrEmpty(desc) && MapToButtonPressed(state, desc, thisDeviceGuid, slotIndex, TryParseIntStatic(ps.GetMappingDeadZone(key), 0), kgt, ps.GetMappingBidirectional(key) == "1"))
                        raw.SetMouseButton(i, true);
                }
            }

            bool irPointerDrivesMouse = false;
            bool irDroveMouseX = false, irDroveMouseY = false;

            // Flick stick (#225): exact-counts mouse X lane, additive and
            // independent of the velocity/absolute chain below. Evaluated
            // here (not in the bipolar combine) because its output is
            // calibrated counts, not a [-1..+1] deflection; the same
            // sources read as 0 through the coercion path, so a mixed
            // gyro+flick row still sums its other sources normally.
            raw.MouseFlickX = TickFlickStickSources(state, mappingSet, thisDeviceGuid, slotIndex);

            // Gyro (#79 feel): exact-counts mouse lane, the flick-stick
            // shape for the same reason. On the [-1..+1] deflection lane
            // gyro clamped at 500 deg/s, which an ordinary aiming flick
            // passes, and spent a fixed 15 px per poll so the same wrist
            // motion moved sixteen times as far at a 1 ms poll as at 16 ms.
            // Evaluated here rather than in the bipolar combine so a row
            // mixing gyro with a stick still sums the stick normally, with
            // the combine below scoped to skip gyro so it counts once. A row
            // that reads its motion through an Average or a formula sends it
            // here too, and the combine gives what its sticks send.
            (raw.MouseGyroX, raw.MouseGyroY) =
                TickGyroMouseSources(state, mappingSet, thisDeviceGuid, slotIndex);

            // Touchpad: the same rate lane, for the same reason plus one. A
            // pad reports near 250 Hz against the default 1000 Hz poll, so recomputing
            // the delta per poll read zero three times in four and burst on
            // the fourth. This turns each report into a velocity and spends
            // it every poll until the next one arrives.
            (raw.MouseTouchX, raw.MouseTouchY) =
                TickTouchpadMouseSources(state, mappingSet, thisDeviceGuid, slotIndex);

            // The two ways of the mouse, up to the card's Speed below.
            short mouseX = 0, mouseY = 0;

            // Map mouse X axis (bidirectional)
            {
                string posDesc = ps.GetKbmMapping("KbmMouseX");
                string negDesc = ps.GetKbmMapping("KbmMouseXNeg");
                var irSrcX = FindIrPointerSource(state, mappingSet, "KbmMouseX", posDesc, thisDeviceGuid, slotIndex);
                if (irSrcX != null)
                {
                    // Wii IR pointing is ABSOLUTE aim (Touchmote-style): the
                    // cursor goes where the remote points, not where a velocity
                    // integral drifts. Route the evaluated [-1..+1] aim to the
                    // absolute-pointer channel; the KBM VC positions the OS
                    // cursor (Touchmote MouseSimulator.cs:154 SetCursorPos).
                    raw.MouseAbsX = PadForge.Engine.Common.Mapping.SourceCoercion
                        .EvaluateForBipolarAxisTarget(state, irSrcX, slotIndex,
                            evaluatedDeviceGuid: thisDeviceGuid);
                    if (state.Ir.Detected) { raw.MouseAbsValid = true; raw.MouseAbsXValid = true; }
                    irPointerDrivesMouse = true;
                    irDroveMouseX = true;
                }
                else if (FindEngagedTouchpadPointerSource(state, mappingSet, "KbmMouseX",
                        slotIndex, thisDeviceGuid) is { } tpSrcX)
                {
                    // Absolute touchpad pointer (#9 B-15): the finger's pad
                    // position IS the cursor position, the same absolute
                    // channel the IR pointer drives above. The finder
                    // already gated on engagement (finger in contact inside
                    // the source's half window), so the value is live by
                    // construction; a lifted finger falls through to the
                    // delta lane below, produces no delta, and the cursor
                    // freezes at its last position (the Wii sight-loss
                    // convention, and Steam's mouse_region behavior with
                    // teleport_stop off). Never sets irPointerDrivesMouse:
                    // the Wii pointer modes (FPS Mouse / borders) stay an
                    // IR-only feature.
                    raw.MouseAbsX = PadForge.Engine.Common.Mapping.SourceCoercion
                        .EvaluateForBipolarAxisTarget(state, tpSrcX, slotIndex,
                            evaluatedDeviceGuid: thisDeviceGuid);
                    raw.MouseAbsValid = true; raw.MouseAbsXValid = true;
                }
                else if (EvaluateMouseAxisWithoutGyro(state, mappingSet, thisDeviceGuid,
                        slotIndex, "KbmMouseX", out short msxValue))
                {
                    mouseX = msxValue;
                }
                else if (!string.IsNullOrEmpty(posDesc) || !string.IsNullOrEmpty(negDesc))
                    mouseX = MapToThumbAxisWithNeg(state, posDesc, negDesc, thisDeviceGuid, slotIndex);
            }

            // Map mouse Y axis (bidirectional)
            {
                string posDesc = ps.GetKbmMapping("KbmMouseY");
                string negDesc = ps.GetKbmMapping("KbmMouseYNeg");
                var irSrcY = FindIrPointerSource(state, mappingSet, "KbmMouseY", posDesc, thisDeviceGuid, slotIndex);
                if (irSrcY != null)
                {
                    // Absolute aim, same as the X block. state.Ir.Y is already
                    // screen-aligned (+1 = bottom, Touchmote convention applied
                    // at the wrapper), so no velocity-convention negation here.
                    raw.MouseAbsY = PadForge.Engine.Common.Mapping.SourceCoercion
                        .EvaluateForBipolarAxisTarget(state, irSrcY, slotIndex,
                            evaluatedDeviceGuid: thisDeviceGuid);
                    if (state.Ir.Detected) { raw.MouseAbsValid = true; raw.MouseAbsYValid = true; }
                    irPointerDrivesMouse = true;
                    irDroveMouseY = true;
                }
                else if (FindEngagedTouchpadPointerSource(state, mappingSet, "KbmMouseY",
                        slotIndex, thisDeviceGuid) is { } tpSrcY)
                {
                    // Absolute pointer Y (#9 B-15), same as the X block. SDL
                    // touchpad Y is already screen-aligned (0 = top edge, so
                    // the tuned bipolar's +1 = bottom), matching the
                    // MouseAbsY convention the VC consumes; no
                    // velocity-convention negation here.
                    raw.MouseAbsY = PadForge.Engine.Common.Mapping.SourceCoercion
                        .EvaluateForBipolarAxisTarget(state, tpSrcY, slotIndex,
                            evaluatedDeviceGuid: thisDeviceGuid);
                    raw.MouseAbsValid = true; raw.MouseAbsYValid = true;
                }
                else if (EvaluateMouseAxisWithoutGyro(state, mappingSet, thisDeviceGuid,
                        slotIndex, "KbmMouseY", out short msyValue))
                {
                    // KbmMouseY convention is positive = UP (the VC negates it to
                    // screen-Y, which is positive = down). The MappingSet evaluator
                    // returns SDL convention (positive = down), so negate to default
                    // physical-up → cursor-up — matching the legacy single-descriptor
                    // path below and the gamepad ThumbLY path. A per-source Invert
                    // still flips direction from there.
                    mouseY = NegateAxis(msyValue);
                }
                else if (!string.IsNullOrEmpty(posDesc) || !string.IsNullOrEmpty(negDesc))
                {
                    mouseY = MapToThumbAxisWithNeg(state, posDesc, negDesc, thisDeviceGuid, slotIndex);
                    // For a full analog axis (no neg descriptor), SDL Y convention has
                    // positive=down. KBM convention: KbmMouseY positive=UP (matching
                    // gamepad path's NegateAxis on ThumbLY). Negate so the VC's
                    // screen-Y negation produces correct cursor direction.
                    if (string.IsNullOrWhiteSpace(negDesc))
                        mouseY = NegateAxis(mouseY);
                }
            }

            // Snapshot pre-deadzone values for the Sticks group's preview.
            raw.PreDzMouseDeltaX = mouseX;
            raw.PreDzMouseDeltaY = mouseY;

            // ── Center offsets (applied before deadzone, same as gamepad path) ──
            mouseX = ApplyCenterOffset(mouseX, CenterOffsetRaw(TryParseDoubleStatic(ps.LeftThumbCenterOffsetX, 0)));
            mouseY = ApplyCenterOffset(mouseY, CenterOffsetRaw(TryParseDoubleStatic(ps.LeftThumbCenterOffsetY, 0)));

            // ── Mouse movement deadzone + sensitivity (uses Left Thumb settings) ──
            // SAFETY FLOOR. The stored default for these is "0", and a stick
            // driving the SYSTEM CURSOR with no deadzone means the pointer
            // creeps forever on any pad that does not have a generous
            // mechanical deadzone of its own, which is nearly all of them.
            // The user then cannot reach PadForge's own window to undo it:
            // Alt+F4 is the only exit. Unlike a drifting gamepad stick, this
            // failure takes the machine away from them, so the mouse lane
            // gets a non-zero default that the gamepad lane does not.
            // LIMIT, stated because the original comment here promised the
            // opposite and could not deliver it. An explicit Sticks group value
            // wins only when it is ABOVE the floor. It cannot express a
            // deliberate zero: LeftThumbDeadZoneX/Y initialize to the string
            // "0" (PadSetting.cs) and XmlSerializer leaves an absent element
            // at its initializer, so "never touched" and "the user typed 0"
            // are byte-identical here. There is no value that turns the floor
            // off. Making zero expressible means changing that initializer to
            // "", which the gamepad left-stick lane also reads, so it is an
            // owner call rather than a local fix.
            //
            // Scope, for the record: this floor only reaches the DELTA lane.
            // IR and touchpad pointer sources write raw.MouseAbsX/Y and never
            // pass through ApplyDeadZone, so they are unaffected. Gyro shares
            // this lane and MUST keep the floor, since bias drift creeps the
            // cursor exactly the way stick drift does. The one family that
            // rests at exactly zero, and is therefore floored for nothing, is
            // a physical "Mouse Motion" source routed here.
            const double KbmMouseDefaultDeadZonePercent = 10.0;
            double kbmDzX = TryParseDoubleStatic(ps.LeftThumbDeadZoneX, 0);
            double kbmDzY = TryParseDoubleStatic(ps.LeftThumbDeadZoneY, 0);
            if (kbmDzX <= 0) kbmDzX = KbmMouseDefaultDeadZonePercent;
            if (kbmDzY <= 0) kbmDzY = KbmMouseDefaultDeadZonePercent;
            ApplyDeadZone(ref mouseX, ref mouseY,
                kbmDzX,
                kbmDzY,
                TryParseDoubleStatic(ps.LeftThumbAntiDeadZoneX, 0),
                TryParseDoubleStatic(ps.LeftThumbAntiDeadZoneY, 0),
                TryParseDoubleStatic(ps.LeftThumbLinear, 0),
                TryParseDoubleStatic(ps.LeftThumbMaxRangeX, 100),
                TryParseDoubleStatic(ps.LeftThumbMaxRangeY, 100),
                TryParseDoubleStatic(ps.LeftThumbMaxRangeXNeg, TryParseDoubleStatic(ps.LeftThumbMaxRangeX, 100)),
                TryParseDoubleStatic(ps.LeftThumbMaxRangeYNeg, TryParseDoubleStatic(ps.LeftThumbMaxRangeY, 100)),
                Common.CurveLut.GetOrBuild(ps.LeftThumbSensitivityCurveX),
                Common.CurveLut.GetOrBuild(ps.LeftThumbSensitivityCurveY),
                ParseDeadZoneShape(ps.LeftThumbDeadZoneShape));
            // Mouse-movement speed (Sticks group, stick 0 on a KBM slot).
            // Applied after the deadzone / range / curve stage so the Sticks
            // group's speed scales what the mapping table produced.
            double mouseSpeed = TryParseDoubleStatic(ps.LeftThumbSensitivity, 1);
            raw.MouseDeltaX = ApplyKbmStickSpeed(mouseX, mouseSpeed);
            raw.MouseDeltaY = ApplyKbmStickSpeed(mouseY, mouseSpeed);

            // Stick trackball (#291): feed the post-deadzone, post-curve,
            // post-speed deflection to the coast tracker every poll. On a
            // release fling it returns exact count deltas that ride their
            // own lane, never MouseDeltaX: a coast is a velocity already in
            // counts, and routing it through the deflection field would
            // re-apply the deadzone, the curve stage and the speed knob
            // (the gyro lane's own argument for its counts channel).
            {
                bool coastOn = ps.GetRawMapping("KbmMouseMomentum") == "1";
                float coastGlide = (float)TryParseDoubleStatic(ps.GetRawMapping("KbmMouseMomentumGlide"), 0.90);
                var (ccx, ccy) = PadForge.Engine.Common.Mapping.SourceCoercion.TickStickCoast(
                    slotIndex, thisDeviceGuid,
                    raw.MouseDeltaX / 32767f, raw.MouseDeltaY / 32767f,
                    (float)CurrentFrameDelta(slotIndex),
                    System.Diagnostics.Stopwatch.GetTimestamp(),
                    System.Diagnostics.Stopwatch.Frequency,
                    coastOn, coastGlide);
                raw.MouseStickCoastX = ccx;
                raw.MouseStickCoastY = ccy;
            }

            // ── Wii pointer modes (issue #203) ──
            // Placed AFTER the relative lane's deadzone so FPS Mouse's
            // synthesized velocity is not re-deadzoned by the Left Thumb
            // settings (its own circular deadzone already ran). Only runs
            // when the IR pointer actually feeds the KBM mouse target;
            // "IR Pointer X/Y" mapped to sticks stays raw by design.
            ApplyPointerMode(ref raw, thisDeviceGuid, slotIndex,
                irPointerDrivesMouse, irDroveMouseX, irDroveMouseY);

            // Map scroll axis (bidirectional)
            short scroll = 0;
            {
                string posDesc = ps.GetKbmMapping("KbmScroll");
                string negDesc = ps.GetKbmMapping("KbmScrollNeg");
                if (TryEvaluateMappingSetBipolarAxis(state, mappingSet, thisDeviceGuid,
                        slotIndex, "KbmScroll", out short scrollValue))
                {
                    // KbmScroll convention is positive = UP; the MappingSet evaluator
                    // returns SDL positive = down, so negate to default physical-up →
                    // scroll-up (same fix as MouseDeltaY). Per-source Invert overrides.
                    scroll = NegateAxis(scrollValue);
                }
                else if (!string.IsNullOrEmpty(posDesc) || !string.IsNullOrEmpty(negDesc))
                {
                    scroll = MapToThumbAxisWithNeg(state, posDesc, negDesc, thisDeviceGuid, slotIndex);
                    // Full analog axis: SDL Y positive=down, but KbmScroll positive=UP.
                    // Negate so physical up → scroll up (same fix as MouseDeltaY).
                    if (string.IsNullOrWhiteSpace(negDesc))
                        scroll = NegateAxis(scroll);
                }
            }

            // Snapshot pre-deadzone scroll for stick preview.
            raw.PreDzScrollDelta = scroll;

            // The scroll wheel's center offset, before its deadzone as on the mouse.
            scroll = ApplyScrollOffset(scroll, CenterOffsetRaw(TryParseDoubleStatic(ps.RightThumbCenterOffsetY, 0)));

            // ── Scroll deadzone + sensitivity (uses Right Thumb settings, scroll on Y axis) ──
            // Scroll is a signed bidirectional axis. Use stick deadzone with X=0.
            {
                short scrollX = 0;
                ApplyDeadZone(ref scrollX, ref scroll,
                    TryParseDoubleStatic(ps.RightThumbDeadZoneX, 0),
                    TryParseDoubleStatic(ps.RightThumbDeadZoneY, 0),
                    TryParseDoubleStatic(ps.RightThumbAntiDeadZoneX, 0),
                    TryParseDoubleStatic(ps.RightThumbAntiDeadZoneY, 0),
                    TryParseDoubleStatic(ps.RightThumbLinear, 0),
                    TryParseDoubleStatic(ps.RightThumbMaxRangeX, 100),
                    TryParseDoubleStatic(ps.RightThumbMaxRangeY, 100),
                    TryParseDoubleStatic(ps.RightThumbMaxRangeXNeg, TryParseDoubleStatic(ps.RightThumbMaxRangeX, 100)),
                    TryParseDoubleStatic(ps.RightThumbMaxRangeYNeg, TryParseDoubleStatic(ps.RightThumbMaxRangeY, 100)),
                    Common.CurveLut.GetOrBuild(ps.RightThumbSensitivityCurveX),
                    Common.CurveLut.GetOrBuild(ps.RightThumbSensitivityCurveY),
                    ParseDeadZoneShape(ps.RightThumbDeadZoneShape));
                // Scroll speed (Sticks group, stick 1 on a KBM slot). scrollX is
                // the dummy the deadzone call needs, and nothing sends it.
                raw.ScrollDelta = ApplyKbmStickSpeed(scroll, TryParseDoubleStatic(ps.RightThumbSensitivity, 1));
            }

            // ── Horizontal scroll (issue #154, office-mouse tilt wheel) ──
            // Same shape as the vertical block above. Positive = scroll RIGHT,
            // which is both the SDL X-axis positive direction and
            // MOUSEEVENTF_HWHEEL's positive, so no sign correction is needed on
            // either path (the vertical negation exists only because scroll-up
            // opposes SDL's Y-positive-down).
            short scrollH = 0;
            {
                string posDesc = ps.GetKbmMapping("KbmScrollH");
                string negDesc = ps.GetKbmMapping("KbmScrollHNeg");
                if (TryEvaluateMappingSetBipolarAxis(state, mappingSet, thisDeviceGuid,
                        slotIndex, "KbmScrollH", out short scrollHValue))
                {
                    scrollH = scrollHValue;
                }
                else if (!string.IsNullOrEmpty(posDesc) || !string.IsNullOrEmpty(negDesc))
                {
                    scrollH = MapToThumbAxisWithNeg(state, posDesc, negDesc, thisDeviceGuid, slotIndex);
                }
            }

            raw.PreDzScrollDeltaH = scrollH;
            scrollH = ApplyScrollOffset(scrollH, CenterOffsetRaw(TryParseDoubleStatic(ps.RightThumbCenterOffsetX, 0)));

            // Horizontal scroll deadzone: same Right Thumb settings, H on the X axis.
            {
                short scrollHy = 0;
                ApplyDeadZone(ref scrollH, ref scrollHy,
                    TryParseDoubleStatic(ps.RightThumbDeadZoneX, 0),
                    TryParseDoubleStatic(ps.RightThumbDeadZoneY, 0),
                    TryParseDoubleStatic(ps.RightThumbAntiDeadZoneX, 0),
                    TryParseDoubleStatic(ps.RightThumbAntiDeadZoneY, 0),
                    TryParseDoubleStatic(ps.RightThumbLinear, 0),
                    TryParseDoubleStatic(ps.RightThumbMaxRangeX, 100),
                    TryParseDoubleStatic(ps.RightThumbMaxRangeY, 100),
                    TryParseDoubleStatic(ps.RightThumbMaxRangeXNeg, TryParseDoubleStatic(ps.RightThumbMaxRangeX, 100)),
                    TryParseDoubleStatic(ps.RightThumbMaxRangeYNeg, TryParseDoubleStatic(ps.RightThumbMaxRangeY, 100)),
                    Common.CurveLut.GetOrBuild(ps.RightThumbSensitivityCurveX),
                    Common.CurveLut.GetOrBuild(ps.RightThumbSensitivityCurveY),
                    ParseDeadZoneShape(ps.RightThumbDeadZoneShape));
                // Scroll speed, exactly as the vertical block above applies it.
                // This was the one rate lane that skipped the knob, so the
                // Sticks group speed moved mouse and vertical scroll while the
                // tilt wheel kept running at 1x. scrollHy is the dummy the
                // deadzone call needs, and nothing sends it.
                raw.ScrollDeltaH = ApplyKbmStickSpeed(scrollH, TryParseDoubleStatic(ps.RightThumbSensitivity, 1));
            }

            return raw;
        }

        /// <summary>
        /// Maps touchpad input from CustomInputState to a TouchpadState.
        /// Multi-source / combine modes / Custom formulas apply to every
        /// touchpad target (X/Y, contact, click) — same as every other VC
        /// type. The primary source's descriptor pattern picks the OUTPUT
        /// mode for the X/Y position:
        ///
        ///   PASSTHROUGH — Sources[0] starts with "Touchpad" (a finger-X
        ///     or finger-Y descriptor). The combined per-frame value is
        ///     written as ABSOLUTE position; extra sources contribute via
        ///     the row's combine mode (e.g. Average two physical
        ///     touchpads, MaxAbs whichever finger is furthest from
        ///     center). Passthrough sources are routed through
        ///     SourceCoercion's touchpad-axis reader (added with this
        ///     pass) so they coexist with stick / button sources in the
        ///     same row.
        ///
        ///   STICK-TO-CURSOR — Sources[0] is anything else (axis, button,
        ///     POV). The combined value is the finger's speed over the time
        ///     of the pass, at the sensitivity of the legacy single-source
        ///     stick-to-cursor path.
        ///
        /// Mode detection looks at the FIRST source's descriptor (or the
        /// legacy ps.TouchpadX1/X2 string when no MappingSet row exists)
        /// so a user's choice of "physical touchpad" vs "stick-to-cursor"
        /// stays expressed in the source they pick first.
        /// </summary>
        private static TouchpadState MapInputToTouchpad(CustomInputState state, PadSetting ps, TouchpadState prev,
            MappingSet mappingSet, string thisDeviceGuid, int slotIndex)
        {
            var tp = new TouchpadState { PacketCounter = prev.PacketCounter };
            int gt = TryParseIntStatic(ps.AxisToButtonThreshold, 50);

            EvalTouchpadFinger(state, ps, mappingSet, thisDeviceGuid, slotIndex, gt,
                xKey: "TouchpadX1", yKey: "TouchpadY1", contactKey: "TouchpadContact1",
                legacyXDesc: ps.TouchpadX1, legacyYDesc: ps.TouchpadY1,
                legacyContactDesc: ps.TouchpadContact1,
                prevX: prev.X0, prevY: prev.Y0,
                physicalFingerIdx: 0,
                out tp.X0, out tp.Y0, out tp.Down0);

            EvalTouchpadFinger(state, ps, mappingSet, thisDeviceGuid, slotIndex, gt,
                xKey: "TouchpadX2", yKey: "TouchpadY2", contactKey: "TouchpadContact2",
                legacyXDesc: ps.TouchpadX2, legacyYDesc: ps.TouchpadY2,
                legacyContactDesc: ps.TouchpadContact2,
                prevX: prev.X1, prevY: prev.Y1,
                physicalFingerIdx: 1,
                out tp.X1, out tp.Y1, out tp.Down1);

            // ── Touchpad click ──
            // Empty descriptor = no click output (matches finger
            // semantics above). CreateDefaultPadSetting fills this in
            // for Sony source devices so the default DualSense →
            // PlayStation flow still surfaces the physical click.
            tp.Click = EvalTouchpadButton(state, ps, mappingSet, thisDeviceGuid, slotIndex,
                "TouchpadClick", ps.TouchpadClick, gt, out _);

            // Increment packet counter on finger state transitions.
            if (tp.Down0 != prev.Down0 || tp.Down1 != prev.Down1)
                tp.PacketCounter++;

            return tp;
        }

        /// <summary>Evaluates a touchpad button-class target (Click /
        /// ContactN). MappingSet-first; falls back to the legacy
        /// per-device descriptor on PadSetting when no row is present.
        /// <paramref name="found"/> tells the caller whether ANY mapping
        /// exists (so the velocity-implicit-contact fallback in the
        /// stick-to-touchpad path knows whether to kick in).</summary>
        private static bool EvalTouchpadButton(CustomInputState state, PadSetting ps,
            MappingSet mappingSet, string thisDeviceGuid, int slotIndex,
            string targetName, string legacyDescriptor, int globalThreshold,
            out bool found)
        {
            if (TryEvaluateMappingSetButton(state, mappingSet, thisDeviceGuid,
                    slotIndex, targetName, globalThreshold, out bool pressed))
            {
                found = true;
                return pressed;
            }
            if (!string.IsNullOrEmpty(legacyDescriptor))
            {
                found = true;
                return MapToButtonPressed(state, legacyDescriptor, thisDeviceGuid, slotIndex);
            }
            found = false;
            return false;
        }

        /// <summary>Evaluates one virtual touchpad finger (X/Y/contact).
        /// Mode is determined by the primary source's descriptor pattern —
        /// a touchpad-passthrough descriptor produces absolute position,
        /// anything else produces stick-to-cursor velocity. Both modes are
        /// fully multi-source-capable through the MappingSet path; the
        /// legacy per-device PadSetting descriptors are kept as a fallback
        /// for configs that haven't been resaved since the per-VC
        /// MappingSet shipped.</summary>
        private static void EvalTouchpadFinger(CustomInputState state, PadSetting ps,
            MappingSet mappingSet, string thisDeviceGuid, int slotIndex, int globalThreshold,
            string xKey, string yKey, string contactKey,
            string legacyXDesc, string legacyYDesc, string legacyContactDesc,
            float prevX, float prevY,
            int physicalFingerIdx,
            out float outX, out float outY, out bool outDown)
        {
            outX = prevX;
            outY = prevY;
            outDown = false;

            // Resolve the primary source's descriptor — MappingSet first
            // (Sources[0]) for the X target, legacy ps.TouchpadX? as the
            // fallback. The mode (passthrough vs velocity) keys off this
            // ONE descriptor: extra sources on the row contribute via the
            // row's combine mode, but they don't switch the output mode
            // out from under the primary.
            string primaryXDesc = ResolvePrimaryDescriptor(mappingSet, xKey, legacyXDesc);
            bool isPassthroughMode = IsTouchpadDescriptor(primaryXDesc);

            // Does the row exist in the MappingSet? Drives whether we use
            // the multi-source/combine evaluator or the legacy single-
            // descriptor reader. In passthrough mode the X/Y eval is
            // GATED — touchpad-class sources contribute only while their
            // paired TouchpadDown is true. The gated evaluator returns
            // false (no active source) so we can hold the previous
            // position — see TryEvaluateMappingSetTouchpadAxis.
            bool xViaMappingSet, yViaMappingSet;
            short xCombined, yCombined;
            if (isPassthroughMode)
            {
                xViaMappingSet = TryEvaluateMappingSetTouchpadAxis(state, mappingSet, thisDeviceGuid,
                    slotIndex, xKey, physicalFingerIdx, out xCombined);
                yViaMappingSet = TryEvaluateMappingSetTouchpadAxis(state, mappingSet, thisDeviceGuid,
                    slotIndex, yKey, physicalFingerIdx, out yCombined);
            }
            else
            {
                // Velocity / stick-to-cursor: ungated. Sticks at rest
                // already read 0 so the "stale finger position" pollution
                // can't happen here.
                xViaMappingSet = TryEvaluateMappingSetBipolarAxis(state, mappingSet, thisDeviceGuid,
                    slotIndex, xKey, out xCombined);
                yViaMappingSet = TryEvaluateMappingSetBipolarAxis(state, mappingSet, thisDeviceGuid,
                    slotIndex, yKey, out yCombined);
            }
            bool anyXMapping = xViaMappingSet || !string.IsNullOrEmpty(legacyXDesc);

            if (!anyXMapping)
                return;  // No mapping at all → no output for this finger.

            if (isPassthroughMode)
            {
                if (xViaMappingSet)
                {
                    // Combined bipolar [-1..+1] → absolute position [0..1].
                    float xBipolar = xCombined / 32767f;
                    outX = Math.Clamp((xBipolar + 1f) * 0.5f, 0f, 1f);
                }
                else
                {
                    // Gated evaluator returned false (no active source) AND
                    // legacy fallback path didn't yield a Touchpad descriptor
                    // either — hold the previous position. This is the
                    // sticky-touchpad semantic: when no finger is touching,
                    // the cursor stays where the last finger left it.
                    outX = prevX;
                }

                if (yViaMappingSet)
                {
                    float yBipolar = yCombined / 32767f;
                    outY = Math.Clamp((yBipolar + 1f) * 0.5f, 0f, 1f);
                }
                else
                {
                    outY = prevY;
                }

                // If the MappingSet had no row at all for X (xViaMappingSet
                // was false AND no row found), but a legacy descriptor was
                // present, fall through to the legacy passthrough reader.
                // The gated evaluator never returns false for "row exists
                // with active sources" so this branch is for legacy
                // pre-MappingSet configs only.
                if (!xViaMappingSet && !string.IsNullOrEmpty(legacyXDesc)
                    && IsTouchpadDescriptor(legacyXDesc))
                {
                    float xBipolar = MapPassthroughLegacyAxisToBipolar(state, legacyXDesc, physicalFingerIdx, isY: false,
                        thisDeviceGuid, slotIndex);
                    outX = Math.Clamp((xBipolar + 1f) * 0.5f, 0f, 1f);
                }
                if (!yViaMappingSet && !string.IsNullOrEmpty(legacyYDesc)
                    && IsTouchpadDescriptor(legacyYDesc))
                {
                    float yBipolar = MapPassthroughLegacyAxisToBipolar(state, legacyYDesc, physicalFingerIdx, isY: true,
                        thisDeviceGuid, slotIndex);
                    outY = Math.Clamp((yBipolar + 1f) * 0.5f, 0f, 1f);
                }

                // Contact: MappingSet-first; falls back to legacy descriptor;
                // falls back to the physical finger's Down bit so the
                // out-of-the-box DualSense→PlayStation passthrough lights up
                // without the user authoring a contact mapping explicitly.
                bool contactPressed = EvalTouchpadButton(state, ps, mappingSet, thisDeviceGuid, slotIndex,
                    contactKey, legacyContactDesc, globalThreshold, out bool contactFound);
                outDown = contactFound
                    ? contactPressed
                    : (state.Touchpads != null && state.Touchpads.Length > 0
                       && state.Touchpads[0] != null
                       && physicalFingerIdx >= 0
                       && physicalFingerIdx < state.Touchpads[0].MaxFingers
                       && state.Touchpads[0].FingerDown[physicalFingerIdx]);
            }
            else
            {
                // Stick-to-cursor: the combined bipolar value is the finger's
                // speed. A stick at its end crosses 0.015 of the pad in a
                // millisecond, the step of the legacy path at its 1000 passes
                // a second, so existing configs feel the same at every rate.
                // A pass that comes late moves the finger by 50 ms at most.
                float stickX = xViaMappingSet
                    ? xCombined / 32768f
                    : MapToThumbAxisWithNeg(state, legacyXDesc, null, thisDeviceGuid, slotIndex) / 32768f;
                float stickY = yViaMappingSet
                    ? yCombined / 32768f
                    : MapToThumbAxisWithNeg(state, legacyYDesc, null, thisDeviceGuid, slotIndex) / 32768f;
                const float sensitivity = 0.015f;
                double passSeconds = Math.Min(CurrentFrameDelta(slotIndex), 0.05);
                float step = sensitivity * (float)(passSeconds / SourceCoercion.ReferencePassSeconds);
                outX = Math.Clamp(prevX + stickX * step, 0f, 1f);
                outY = Math.Clamp(prevY + stickY * step, 0f, 1f);

                // Contact: explicit mapping wins; else implicit-on-deflection
                // (matches legacy stick-to-cursor behavior).
                bool contactPressed = EvalTouchpadButton(state, ps, mappingSet, thisDeviceGuid, slotIndex,
                    contactKey, legacyContactDesc, globalThreshold, out bool contactFound);
                outDown = contactFound
                    ? contactPressed
                    : (Math.Abs(stickX) > 0.1f || Math.Abs(stickY) > 0.1f);
            }
        }

        /// <summary>Returns the primary source's descriptor for a target.
        /// Reads the Base-layer MappingSet row's <c>Sources[0].Descriptor</c>
        /// when present; otherwise returns the legacy
        /// PadSetting-stored descriptor.</summary>
        private static string ResolvePrimaryDescriptor(MappingSet mappingSet, string targetName, string legacyDescriptor)
        {
            // Race-safe snapshot. The save path mutates Rows on the UI
            // thread; a raw indexed iteration here on the polling thread
            // could read past Count and surface as the "Error mapping
            // device" error in Step 3's outer try/catch.
            var rows = SnapshotRows(mappingSet, out int rowsCount);
            for (int i = 0; i < rowsCount; i++)
            {
                var r = rows[i];
                if (r == null) continue;
                if (!string.Equals(r.LayerMask ?? "Base", "Base", StringComparison.Ordinal)) continue;
                if (!string.Equals(r.Target, targetName, StringComparison.Ordinal)) continue;
                var srcs = SnapshotSources(r, out int srcsCount);
                if (srcsCount == 0) break;
                return srcs[0]?.Descriptor ?? legacyDescriptor;
            }
            return legacyDescriptor;
        }

        /// <summary>Legacy-fallback reader for passthrough mode when no
        /// MappingSet row exists yet. Reads state.TouchpadFingers for a
        /// "Touchpad N Finger M X|Y" descriptor and returns it as bipolar
        /// [-1..+1]; non-touchpad descriptors fall back to
        /// <see cref="MapToThumbAxisWithNeg"/>-style stick reading scaled
        /// to [-1..+1]. <paramref name="physicalFingerIdx"/> is the index
        /// used when the descriptor's finger / axis aren't explicit (e.g.
        /// a bare "Touchpad" prefix from older configs).</summary>
        private static float MapPassthroughLegacyAxisToBipolar(CustomInputState state,
            string descriptor, int physicalFingerIdx, bool isY,
            string thisDeviceGuid, int slotIndex)
        {
            if (string.IsNullOrEmpty(descriptor)) return 0f;
            if (descriptor.StartsWith("Touchpad ", StringComparison.Ordinal))
            {
                // Try a "Touchpad N Finger M X|Y" parse; default to the
                // expected slot (physicalFingerIdx, X or Y).
                var parts = PadForge.Engine.Common.Mapping.SourceCoercion.SplitTokensCached(descriptor);
                int padIdx = 0;
                int fingerIdx = physicalFingerIdx;
                int axisOffset = isY ? 1 : 0;
                if (parts.Length >= 2 && int.TryParse(parts[1], out int parsedPad))
                    padIdx = parsedPad;
                if (parts.Length == 5
                    && parts[2].Equals("Finger", StringComparison.Ordinal)
                    && int.TryParse(parts[3], out int parsedFinger))
                {
                    fingerIdx = parsedFinger;
                    axisOffset = parts[4] switch { "X" => 0, "Y" => 1, "Pressure" => 2, _ => axisOffset };
                }
                if (state.Touchpads == null || padIdx < 0 || padIdx >= state.Touchpads.Length) return 0f;
                var pad = state.Touchpads[padIdx];
                if (pad == null || fingerIdx < 0 || fingerIdx >= pad.MaxFingers) return 0f;
                float raw = axisOffset switch
                {
                    0 => pad.FingerX[fingerIdx],
                    1 => pad.FingerY[fingerIdx],
                    2 => pad.FingerPressure[fingerIdx],
                    _ => 0f
                };
                return Math.Clamp((raw - 0.5f) * 2f, -1f, 1f);
            }
            // Non-touchpad descriptor in passthrough mode (shouldn't happen
            // — IsTouchpadDescriptor gates this branch — but fall through
            // safely just in case).
            return MapToThumbAxisWithNeg(state, descriptor, null, thisDeviceGuid, slotIndex) / 32768f;
        }

        /// <summary>Returns true if the descriptor is a touchpad-specific source (not a generic axis).</summary>
        private static bool IsTouchpadDescriptor(string descriptor) =>
            !string.IsNullOrEmpty(descriptor) &&
            descriptor.StartsWith("Touchpad", StringComparison.Ordinal);

        /// <summary>
        /// Resolves bool-yielding touchpad descriptors against a
        /// CustomInputState by delegating to
        /// <see cref="SourceCoercion.ReadTouchpadBool"/>, the single owner
        /// of the touchpad bool grammar ("Touchpad N Click" incl. the v18
        /// windowed click, "Touchpad N Finger M Down" with every window
        /// token, and the 7-token quadrant-in-half compose). This used to
        /// be a hand-kept mirror of that reader and diverged on every v18
        /// window token, so the same descriptor read true on a mapping-set
        /// row and false on the legacy per-key path (audit 2026-07-17 G1).
        /// X/Y descriptors still resolve false: a finger position has no
        /// bool reading, so a stick X can't quietly become a button.
        /// Internal for the PadForge.Tests twin-sync pins.
        /// </summary>
        internal static bool MapTouchpadButton(CustomInputState state, string descriptor)
            => SourceCoercion.ReadTouchpadBool(state, descriptor);
    }
}
