using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using PadForge.Common;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;

// ─────────────────────────────────────────────
//  Windows Core Audio COM interfaces for system volume control.
//  Used by the SystemVolume macro action type.
// ─────────────────────────────────────────────

namespace PadForge.Common.Input
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class MMDeviceEnumeratorClass { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        int Activate([In] ref Guid iid, int clsCtx, IntPtr activationParams,
                     [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(IntPtr notify);
        int UnregisterControlChangeNotify(IntPtr notify);
        int GetChannelCount(out uint count);
        int SetMasterVolumeLevel(float levelDb, ref Guid eventContext);
        int SetMasterVolumeLevelScalar(float level, ref Guid eventContext);
        int GetMasterVolumeLevel(out float levelDb);
        int GetMasterVolumeLevelScalar(out float level);
    }

    // ─────────────────────────────────────────────
    //  Per-app audio session COM interfaces for AppVolume macro action.
    // ─────────────────────────────────────────────

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionManager2
    {
        int GetAudioSessionControl(IntPtr audioSessionGuid, int streamFlags, out IntPtr sessionControl);
        int GetSimpleAudioVolume(IntPtr audioSessionGuid, int streamFlags, out IntPtr simpleVolume);
        int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionEnumerator
    {
        int GetCount(out int sessionCount);
        int GetSession(int sessionIndex, out IntPtr session);
    }

    // Flat layout — no inheritance. COM interop with InterfaceIsIUnknown + C#
    // interface inheritance + 'new' redeclarations doubles vtable entries,
    // causing method calls to hit wrong slots.
    [ComImport, Guid("BFB7B31D-7D78-4AF3-B235-E591A62B4B28"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionControl2
    {
        // IAudioSessionControl methods (vtable slots 0–8).
        int GetState(out int state);
        int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string displayName);
        int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string iconPath);
        int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        int GetGroupingParam(out Guid groupingParam);
        int SetGroupingParam(ref Guid groupingParam, ref Guid eventContext);
        int RegisterAudioSessionNotification(IntPtr notify);
        int UnregisterAudioSessionNotification(IntPtr notify);

        // IAudioSessionControl2 methods (vtable slots 9–13).
        int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string sessionId);
        int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string sessionInstanceId);
        int GetProcessId(out uint processId);
        int IsSystemSoundsSession();
        int SetDuckingPreference(bool optOut);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ISimpleAudioVolume
    {
        int SetMasterVolume(float level, ref Guid eventContext);
        int GetMasterVolume(out float level);
        int SetMute(bool mute, ref Guid eventContext);
        int GetMute(out bool mute);
    }

    /// <summary>
    /// Enumerates process names that currently have active audio sessions
    /// on the default render device. Used by the macro editor UI to
    /// populate the AppVolume process name suggestions.
    /// </summary>
    internal static class AudioSessionHelper
    {
        // Direct vtable call delegate for IAudioSessionControl2::GetProcessId.
        // Slot 14 = IUnknown(3) + IAudioSessionControl(9) + GetSessionIdentifier(1) + GetSessionInstanceIdentifier(1) = 14.
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetProcessIdFn(IntPtr @this, out uint processId);

        // Direct vtable call delegate for ISimpleAudioVolume::SetMasterVolume.
        // Slot 3 = IUnknown(3) + SetMasterVolume(0) = slot 3.
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SetMasterVolumeFn(IntPtr @this, float level, ref Guid eventContext);

        private static readonly Guid IID_SimpleAudioVolume = new("87CE5498-68D6-44E5-9215-6DA47EF883D8");

        /// <summary>
        /// Calls GetProcessId directly through the COM vtable at slot 14,
        /// bypassing QueryInterface which fails from elevated processes.
        /// </summary>
        internal static bool TryGetSessionProcessId(IntPtr pSession, out uint pid)
        {
            pid = 0;
            try
            {
                IntPtr vtable = Marshal.ReadIntPtr(pSession);
                IntPtr fnPtr = Marshal.ReadIntPtr(vtable, 14 * IntPtr.Size);
                var fn = Marshal.GetDelegateForFunctionPointer<GetProcessIdFn>(fnPtr);
                int hr = fn(pSession, out pid);
                return hr == 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Sets volume on a session via direct vtable call to ISimpleAudioVolume::SetMasterVolume,
        /// obtained through QI for ISimpleAudioVolume (which IS supported from elevated processes).
        /// </summary>
        internal static bool TrySetSessionVolume(IntPtr pSession, float volume)
        {
            if (AudioEndpointAccess.Refuses) return false;
            var iidVol = IID_SimpleAudioVolume;
            // Marshal.QueryInterface declares the IID as `in Guid` — passing
            // it bare lets the compiler insert the in-pass; an explicit `ref`
            // here was a CS9191 warning (silently downgraded to in-pass).
            int hr = Marshal.QueryInterface(pSession, in iidVol, out IntPtr pVol);
            if (hr != 0) return false;
            try
            {
                IntPtr vtable = Marshal.ReadIntPtr(pVol);
                IntPtr fnPtr = Marshal.ReadIntPtr(vtable, 3 * IntPtr.Size); // slot 3 = SetMasterVolume
                var fn = Marshal.GetDelegateForFunctionPointer<SetMasterVolumeFn>(fnPtr);
                var empty = Guid.Empty;
                fn(pVol, volume, ref empty);
                return true;
            }
            catch { return false; }
            finally { Marshal.Release(pVol); }
        }

        public static List<string> GetActiveAudioProcessNames()
        {
            var names = new List<string>();
            try
            {
                var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorClass();
                enumerator.GetDefaultAudioEndpoint(0, 1, out var device);
                var iid = typeof(IAudioSessionManager2).GUID;
                device.Activate(ref iid, 1, IntPtr.Zero, out var iface);
                var mgr = (IAudioSessionManager2)iface;

                mgr.GetSessionEnumerator(out var sessionEnum);
                sessionEnum.GetCount(out int count);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < count; i++)
                {
                    IntPtr pSession = IntPtr.Zero;
                    try
                    {
                        sessionEnum.GetSession(i, out pSession);
                        if (pSession == IntPtr.Zero) continue;

                        if (!TryGetSessionProcessId(pSession, out uint pid) || pid == 0)
                            continue;

                        // One limited query of this process. ProcessName on a
                        // process it cannot open walks every process.
                        string name = PadForge.Common.Input.ProcessImage.NameOf(pid);
                        if (name != null && seen.Add(name))
                            names.Add(name);
                    }
                    catch { }
                    finally
                    {
                        if (pSession != IntPtr.Zero)
                            Marshal.Release(pSession);
                    }
                }
            }
            catch { }
            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names;
        }
    }
}

namespace PadForge.Common.Input
{
    public partial class InputManager
    {
        // ─────────────────────────────────────────────
        //  Step 4b: EvaluateMacros
        //  After Step 4 (CombineOutputStates) merges all devices into a single
        //  Gamepad per slot, this step evaluates macro trigger conditions and
        //  injects macro actions into the Gamepad state.
        //
        //  The macro list per slot is provided by InputService via a snapshot
        //  array that is refreshed at 30Hz on the UI thread. The engine reads
        //  the reference atomically each cycle.
        // ─────────────────────────────────────────────

        /// <summary>
        /// Per-slot macro snapshot arrays. Set by InputService at 30Hz.
        /// Each element is a snapshot of MacroItem[] for that slot (0–15).
        /// Null means no macros for that slot.
        /// </summary>
        public MacroItem[][] MacroSnapshots { get; } = new MacroItem[MaxPads][];

        // One HeadphoneVolumeUp/Down macro step, percent points.
        private const int HeadphoneVolumeMacroStep = 10;

        // True while evaluating a slot fed by a gamepad-only-restricted peer (issue
        // #138). The keyboard/mouse/scroll macro emission helpers consult this and
        // suppress those actions, so a restricted peer can never inject keystrokes.
        // Single-threaded (the poll loop), so a plain field is safe. Static so the
        // static SendInput emission helpers can read it.
        private static bool _currentMacroSlotRestricted;

        /// <summary>The cause of the output the macro evaluated now sends
        /// (#600): set before each slot macro runs, and unproven, so held,
        /// anywhere else.</summary>
        private static OutputCause _currentMacroCause;

        /// <summary>Macro pass counter (#390 macro cells): incremented once
        /// per EvaluateMacros pass and once per idle pass
        /// (EvaluateConnectionMacros). The menu runtime's walk stamps
        /// <see cref="ViewModels.MacroItem.MenuTriggerTick"/> with the
        /// current value for every fired cell naming a macro, and the slot
        /// evaluators read a CURRENT stamp as an additional trigger
        /// source. Poll thread only.</summary>
        internal long MacroPassTick;

        /// <summary>Ends every effect whose owner is no longer an enabled
        /// macro of the slot. Its own method so the predicate's closure is
        /// made only while an effect is held: a lambda over a loop local
        /// allocates its closure at the top of every iteration, guarded or
        /// not, which was 16 objects per pass on the poll thread.</summary>
        private static void ReleaseEffectsOfMacrosGone(MacroTriggerEffectState heldEffects, MacroItem[] macros)
            => heldEffects.ReleaseOwnersNotIn(owner => owner is MacroItem m && m.IsEnabled
                && macros != null && Array.IndexOf(macros, m) >= 0);

        /// <summary>The same sweep for key colors held until a macro's
        /// trigger releases (#557).</summary>
        private static void ReleaseKeyColorsOfMacrosGone(MacroKeyColorState heldColors, MacroItem[] macros)
            => heldColors.ReleaseOwnersNotIn(owner => owner is MacroItem m && m.IsEnabled
                && macros != null && Array.IndexOf(macros, m) >= 0);

        // The macros of each slot as the last pass had them.
        private readonly MacroItem[][] _macrosSeen = new MacroItem[MaxPads][];

        /// <summary>Ends what the macros that a slot runs no more still hold
        /// with no time of its own: a rumble, the pointer fixed in place or
        /// kept inside a region, a trigger effect, key colors, the gyro they
        /// turned on or off and a light bar color. Their controller was turned
        /// off, another profile brought its own macros, or they were deleted,
        /// so neither the step nor the press that ends it comes. The ones in
        /// <paramref name="macros"/> keep theirs, also those that can turn
        /// their controller on again, which run while it is off. Either pass
        /// calls it when the slot's array is another one than in the pass
        /// before, which is one compare while nothing changes. The local
        /// function takes its closure by reference, so it allocates
        /// nothing.</summary>
        private void EndHoldsOfMacrosGone(int slot, MacroItem[] macros)
        {
            bool Gone(object holder) => holder is MacroItem m && (macros == null || Array.IndexOf(macros, m) < 0);
            _macrosSeen[slot] = macros;
            if (Gone(MacroRumbleOverrides[slot].Owner)) MacroRumbleOverrides[slot].Clear();
            if (Gone(MacroTriggerRumbleOverrides[slot].Owner)) MacroTriggerRumbleOverrides[slot].Clear();
            MacroTriggerEffects[slot].EndHoldsNotOf(macros);
            MacroKeyColors[slot].EndHoldsNotOf(macros);
            if (Gone(_gyroHolder[slot])) EndGyroFromMacro(slot);
            if (CursorControlService.Active is { } cursor)
            {
                if (cursor.PinOwner is MacroItem pins && pins.PadIndex == slot && Gone(pins)) cursor.EndPin();
                if (cursor.ClampOwner is MacroItem limits && limits.PadIndex == slot && Gone(limits)) cursor.EndClamp();
            }
            if (EndMacroColors(slot, macros, timed: false)) UserEffectsDispatcher.NotifyModEffectsChanged(slot);
        }

        /// <summary>Ends the light bar colors held until the clear on the
        /// slot's devices, but those of the macros in <paramref name="kept"/>,
        /// and with <paramref name="timed"/> also the ones with a time. True
        /// when one ended, which owes the pads a pass: a writer hears of one
        /// device's settings alone. The number a controller left still has its
        /// lights until the slots have closed up
        /// (<see cref="MovePageSettings"/>), and their colors are the
        /// controller's at its new number, which is a lower one.</summary>
        private bool EndMacroColors(int slot, MacroItem[] kept, bool timed)
        {
            bool ended = false;
            void End(DeviceSlotConfig light)
            {
                if (light == null) return;
                bool stays = light.MacroOverrideHolder is { } holder
                    ? kept != null && Array.IndexOf(kept, holder) >= 0
                    : !timed || light.MacroOverrideExpiresAtUtc <= DateTime.UtcNow;
                if (stays || MovedAway(light)) return;
                light.ClearMacroOverride();
                ended = true;
            }
            bool MovedAway(DeviceSlotConfig light)
            {
                for (int i = 0; i < slot; i++)
                    if (_perDeviceSlotConfigs[i] is { } theirs)
                        foreach (var pair in theirs)
                            if (ReferenceEquals(pair.Value, light)) return true;
                return false;
            }
            if (_perDeviceSlotConfigs[slot] is { Count: > 0 } lights)
                foreach (var pair in lights) End(pair.Value);
            else End(_deviceSlotConfigs[slot]);
            return ended;
        }

        /// <summary>Ends everything the macros of a controller that is gone
        /// hold, the gyro they turned on or off included, and what a button
        /// toggled there. They run no more, so none holds something again. The
        /// caller holds the pass off
        /// (<see cref="EnterMenuPublication"/>).</summary>
        internal void EndHoldsOfMissingController(int slot)
        {
            MacroSnapshots[slot] = null;
            // InputService.EndHoldsOfMissingControllers ends the sounds.
            _soundLoops.RemoveAll(loop => loop.Slot == slot);
            MacroRumbleOverrides[slot].Clear();
            MacroTriggerRumbleOverrides[slot].Clear();
            MacroTriggerEffects[slot].Clear();
            MacroKeyColors[slot].Clear();
            EndGyroFromMacro(slot);
            EndToggles(slot);
            if (CursorControlService.Active is not { } cursor) return;
            if (cursor.PinOwner is MacroItem pins && pins.PadIndex == slot) cursor.EndPin();
            if (cursor.ClampOwner is MacroItem limits && limits.PadIndex == slot) cursor.EndClamp();
        }

        /// <summary>Takes the macros of a controller and what they hold along
        /// to its new number, as part of <see cref="MoveController"/>. They run
        /// there until they are made anew. What a macro of the profile before
        /// still holds ends there in the next pass
        /// (<see cref="EndHoldsOfMacrosGone"/>).</summary>
        private void MoveHolds(int was, int now)
        {
            for (int i = 0; i < _soundLoops.Count; i++)
                if (_soundLoops[i] is var loop && loop.Slot == was) _soundLoops[i] = (now, loop.Macro, loop.File, loop.Mode);
            SoundMacroService.MoveSlot(was, now);
            Swap(MacroSnapshots, was, now);
            Swap(MacroRumbleOverrides, was, now);
            Swap(MacroTriggerRumbleOverrides, was, now);
            Swap(MacroTriggerEffects, was, now);
            Swap(MacroKeyColors, was, now);
            Swap(GyroEngagedFromMacro, was, now);
            Swap(_macrosGateGyro, was, now);
            Swap(_gyroHolder, was, now);
            MacroTriggerEffects[now].MoveTo(now);
            MacroTriggerEffects[was].MoveTo(was);
            MacroKeyColors[now].MoveTo(now);
            MacroKeyColors[was].MoveTo(was);
            foreach (var macro in MacroSnapshots[now] ?? [])
                if (macro.PadIndex == was) macro.PadIndex = now;
        }

        /// <summary>Hands what the macros hold over once the controllers have
        /// closed up (<see cref="MoveController"/>) and their macros were made
        /// anew. <paramref name="madeAnew"/> has the new one of each, which
        /// holds from now on what the old one held. A macro of the profile
        /// before has none, and what it holds ends in the next pass. What lasts
        /// until a trigger is released ends, and a trigger still held plays it
        /// again. The caller holds the pass off
        /// (<see cref="EnterMenuPublication"/>).</summary>
        internal void HandHoldsOver(Dictionary<MacroItem, MacroItem> madeAnew)
        {
            // Key colors are known by their step, made anew with its macro.
            var steps = new Dictionary<object, object>();
            foreach (var (old, made) in madeAnew)
                foreach (var (step, anew) in old.Actions.Zip(made.Actions)) steps[step] = anew;
            for (int i = 0; i < MaxPads; i++)
            {
                MacroTriggerEffects[i].HandOver(Anew);
                MacroKeyColors[i].HandOver(steps, Anew);
                MacroRumbleOverrides[i].Owner = Anew(MacroRumbleOverrides[i].Owner);
                MacroTriggerRumbleOverrides[i].Owner = Anew(MacroTriggerRumbleOverrides[i].Owner);
                _gyroHolder[i] = (MacroItem)Anew(_gyroHolder[i]);
                // Unlike every array a slot can have, so the next pass looks
                // also where no macro was and none comes.
                _macrosSeen[i] = Array.Empty<MacroItem>();
            }
            if (CursorControlService.Active is { } cursor)
            {
                cursor.PinOwner = Anew(cursor.PinOwner);
                cursor.ClampOwner = Anew(cursor.ClampOwner);
            }
            // A looping sound plays on. One that its macro's run, a held trigger
            // or an open layer keeps ends, since the run is over.
            for (int i = _soundLoops.Count - 1; i >= 0; i--)
            {
                var loop = _soundLoops[i];
                if (!madeAnew.TryGetValue(loop.Macro, out var made)) continue;
                if (loop.Macro.IsExecuting || EndsAtALetGo(loop.Macro)) StopLoopAt(i);
                else
                {
                    SoundMacroService.HandOver(loop.Macro, made);
                    _soundLoops[i] = (loop.Slot, made, loop.File, loop.Mode);
                }
            }

            object Anew(object owner) => owner is MacroItem macro ? madeAnew.GetValueOrDefault(macro, macro) : owner;
        }

        /// <summary>
        /// Step 4b: Evaluate macros for all pad slots.
        /// Called after CombineOutputStates and before VirtualDevices.
        /// </summary>
        private void EvaluateMacros()
        {
            // #390 macro cells: one tick per pass. The menu walk below
            // stamps macros a fired cell names with this value, and the
            // slot evaluators read a CURRENT stamp as trigger-active.
            MacroPassTick++;

            _currentMacroSlotRestricted = false; // global macros emit no keystrokes
            // A press or a looping sound whose macro was turned off or
            // removed, or whose step changed, ends here. What runs under an
            // old Fire Mode ends in TakeFireModes.
            if (_pressDownSent.Count > 0) ReleasePressesNoRunEnds(MacroSnapshots);
            if (_soundLoops.Count > 0) StopLoopsNoMacroKeeps();
            EvaluateGlobalMacros();

            // Per-frame rebuild of the ToggleKey desired set (issue #9 wave
            // 1b): the slot evaluators below add every latched key from every
            // enabled macro, then the reconcile at the end diffs it against
            // what is currently held down. Rebuild-and-diff (instead of
            // sending inputs at flip time) is what releases a latched key
            // when its macro is disabled, deleted, or replaced by a profile
            // switch: the key simply stops appearing in the desired set.
            BeginLatchWants();

            // Menu direct bindings (#9 B-17) run BEFORE the macro pass so a
            // macro triggering on a virtual button can see and consume a
            // button a menu cell pressed this frame, exactly as it would a
            // physically-mapped button. (They previously ran after, so
            // menu-pressed buttons were invisible to same-frame macro
            // triggers, audit 2026-07-16.) Keys still join the same
            // desired-set reconcile below.
            CollectMenuDirectOutputs();

            for (int i = 0; i < MaxPads; i++)
            {
                var macros = MacroSnapshots[i];
                if (!ReferenceEquals(macros, _macrosSeen[i])) EndHoldsOfMacrosGone(i, macros);
                // An effect held until its macro's trigger releases ends
                // when that macro leaves the slot or is turned off (#531):
                // neither reaches the release hook again.
                var heldEffects = MacroTriggerEffects[i];
                if (heldEffects.AnyOwned)
                    ReleaseEffectsOfMacrosGone(heldEffects, macros);
                // Key colors held the same way (#557).
                var heldColors = MacroKeyColors[i];
                if (heldColors.AnyOwned)
                    ReleaseKeyColorsOfMacrosGone(heldColors, macros);
                if (macros == null || macros.Length == 0)
                    continue;

                // Restricted if a restricted peer feeds this slot OR triggers any of
                // its macros (the macro engine resolves triggers by device GUID
                // independent of slot mapping, so a home-slot-only check left a hole).
                _currentMacroSlotRestricted = IsSlotRestricted(i) || AnyMacroTriggerRestricted(macros);
                try
                {
                    if (SlotRawHidSurface[i])
                        EvaluateSlotMacrosExtended(ref CombinedRawHidStates[i], macros);
                    else
                        EvaluateSlotMacros(ref CombinedOutputStates[i], macros, ref CombinedPressureStates[i]);
                }
                catch (Exception ex)
                {
                    RaiseSlotError(i, $"Macro error on pad {i}", ex);
                }
            }

            // Settle ToggleKey latches once per frame, after every slot has
            // contributed its desired keys. Restriction was enforced at
            // collection time (a restricted slot's latches never enter the
            // set); the emission itself must not be suppressed by whatever
            // restricted flag the LAST slot left behind, and a KeyUp must
            // always be deliverable.
            _currentMacroSlotRestricted = false;
            // Release the cross-macro stash (audit 2026-07-25, C20): it is
            // a per-evaluation transient, and leaving the last array
            // referenced rooted the previous profile's whole MacroItem
            // graph across profile swaps.
            _evalMacros = null;
            // The idle pass's arrays of connection macros are made again
            // when it next runs, so none holds a macro deleted meanwhile.
            Array.Clear(_connectionMacros);
            ReconcileLatchedKeys();
            ReconcileLatchedMouseButtons();
            // The first pass after the focus suspension.
            RestMacroHolds(false);
        }

        // ── ToggleKey latch reconciliation (issue #9 wave 1b) ──

        /// <summary>Keys the enabled macros' latched ToggleKey actions want
        /// held down this frame. Rebuilt every frame by the slot evaluators;
        /// internal for the PadForge.Tests dispatch pins. Poll thread only.</summary>
        internal readonly HashSet<ushort> _desiredLatchedKeys = new();

        // The cause of each key and mouse button the latches and menu cells
        // want held this frame (#600): own only when every wish for it is.
        private readonly Dictionary<ushort, OutputCause> _desiredLatchCauses = new();
        private readonly Dictionary<MacroMouseButton, OutputCause> _desiredMouseLatchCauses = new();

        /// <summary>Starts a frame's wants: no key or mouse button is wanted
        /// held until a latch or a menu cell wants it.</summary>
        internal void BeginLatchWants()
        {
            _desiredLatchedKeys.Clear();
            _desiredLatchedMouseButtons.Clear();
            _desiredLatchCauses.Clear();
            _desiredMouseLatchCauses.Clear();
        }

        /// <summary>Wants <paramref name="vk"/> held this frame, for output
        /// of <paramref name="cause"/>.</summary>
        internal void DesireLatchedKey(ushort vk, OutputCause cause)
        {
            _desiredLatchedKeys.Add(vk);
            _desiredLatchCauses[vk] = _desiredLatchCauses.TryGetValue(vk, out var had) ? had.And(cause) : cause;
        }

        private void DesireLatchedMouseButton(MacroMouseButton button, OutputCause cause)
        {
            _desiredLatchedMouseButtons.Add(button);
            _desiredMouseLatchCauses[button] = _desiredMouseLatchCauses.TryGetValue(button, out var had) ? had.And(cause) : cause;
        }

        /// <summary>Keys this engine currently holds logically down via the
        /// reconcile. Internal for the PadForge.Tests dispatch pins. Poll
        /// thread only (plus the engine-stop release).</summary>
        internal readonly HashSet<ushort> _latchedKeysDown = new();

        // Scratch for the removal pass (no per-frame alloc).
        private readonly List<ushort> _latchReleaseScratch = new();

        /// <summary>Diffs the desired latched-key set against what is held
        /// down and sends the boundary transitions: one KeyUp per key that
        /// left the set and that no press holds, one KeyDown per key that
        /// entered it. Steady-state frames send nothing (the OS keeps an
        /// injected key logically down until its KeyUp). Internal for the
        /// PadForge.Tests dispatch pins (audit #2 M4: the hold-pair
        /// engine-stop test drives the real reconcile with an inert VK).</summary>
        internal void ReconcileLatchedKeys()
        {
            if (_latchedKeysDown.Count > 0)
            {
                _latchReleaseScratch.Clear();
                foreach (var vk in _latchedKeysDown)
                    if (!_desiredLatchedKeys.Contains(vk))
                        _latchReleaseScratch.Add(vk);
                for (int i = 0; i < _latchReleaseScratch.Count; i++)
                {
                    // A key that a press still holds comes up with that press.
                    if (!AnyPendingPressWantsKey(_latchReleaseScratch[i]))
                        SendKeyInput(_latchReleaseScratch[i], keyUp: true);
                    _latchedKeysDown.Remove(_latchReleaseScratch[i]);
                }
            }

            foreach (var vk in _desiredLatchedKeys)
            {
                if (_latchedKeysDown.Contains(vk)) continue;
                var cause = _desiredLatchCauses.TryGetValue(vk, out var wanted) ? wanted : default;
                // The gate drops a press it holds (KeepWhatTheGateAllows), so
                // a key it would hold is not taken as down: a later pass
                // presses it once the window with rights leaves.
                if (ProgramInputGate.HoldsKeys(cause))
                {
                    ProgramInputGate.NoteHeld(cause);
                    continue;
                }
                _latchedKeysDown.Add(vk);
                SendKeyInput(vk, keyUp: false, cause);
            }
        }

        /// <summary>Releases every key the ToggleKey reconcile is holding
        /// down. Called when the polling loop exits so an engine stop (or
        /// app shutdown) never strands a latched key logically pressed in
        /// the OS.
        ///
        /// <para>The idle pass calls it with <paramref name="idle"/>. That
        /// pass runs the macros that read a device's connection and goes on
        /// with their runs, so a press one of them is on stays down until its
        /// own Duration is over, and a looping sound plays on.</para></summary>
        internal void ReleaseAllLatchedMacroKeys(bool idle = false)
        {
            _currentMacroSlotRestricted = false; // the ups must always deliver
            // No pass is left to see the release that a loop waits for.
            if (_soundLoops.Count > 0) StopLoopsNoPassEnds(idle);
            if (idle && _pressDownSent.Count > 0) ReleasePressesNoRunEnds(_connectionMacros);
            // A key that a press still holds comes up with that press.
            if (_latchedKeysDown.Count > 0)
            {
                foreach (var vk in _latchedKeysDown)
                    if (!AnyPendingPressWantsKey(vk)) SendKeyInput(vk, keyUp: true);
                _latchedKeysDown.Clear();
            }
            // v18: mouse-button latches release the same way so an engine
            // stop never strands an injected button logically down.
            if (_latchedMouseButtonsDown.Count > 0)
            {
                foreach (var b in _latchedMouseButtonsDown)
                    if (!AnyPendingPressWantsMouseButton(b)) SendMouseButtonInput(b, down: false);
                _latchedMouseButtonsDown.Clear();
            }
            // Press legs owe an up before they re-arm. The loop is gone, so
            // nothing else will ever send it, and this method exists so an
            // engine stop never strands an injected key or button logically
            // down. Clearing the set wholesale left exactly that behind for
            // any leg caught between its down and its duration.
            if (!idle && _pressDownSent.Count > 0)
            {
                var owed = new ViewModels.MacroAction[_pressDownSent.Count];
                _pressDownSent.CopyTo(owed);
                for (int i = 0; i < owed.Length; i++) ReleasePendingPress(owed[i]);
                _pressDownSent.Clear();
            }
            // #237: yield latches re-arm wholesale for the same reason
            // (and the set can't root dead actions across restarts).
            // Combo park positions are per-MacroItem volatiles; they die
            // with the VM state on profile switch / restart, and a parked
            // position surviving an idle wake is deliberate (the user's
            // combo does not lose its place because the engine idled).
            _axisYielded.Clear();
        }

        /// <summary>
        /// Evaluates all macros for a single pad slot.
        /// Instance method to allow raw button lookups via FindFirstDeviceByInstanceGuid.
        /// Internal for the PadForge.Tests dispatch pins.
        /// </summary>
        // #237 yield gate baseline (audit 2026-07-18): the "physical
        // input" a yield-enabled write compares against is the state at
        // EVALUATOR ENTRY, before ANY macro (not just the current one)
        // wrote this frame. Captured once per slot per tick; poll-thread
        // confined. The earlier per-macro snapshot still let macro A's
        // latch write false-latch macro B's yield on a shared target.
        private Gamepad _preMacroGp;

        /// <summary>The macro array the current evaluator call is walking
        /// (#251): AxisLatchRelease clears latches across ALL the slot's
        /// macros, not just its own. Poll-thread transient, assigned at the
        /// top of both evaluators.</summary>
        private MacroItem[] _evalMacros;

        // Whether the walk that runs now is the raw one. A raw stick counts its
        // Y down, as a device's own axis does, and a gamepad's counts it up.
        // Poll-thread only.
        private bool _macroWalkIsRaw;

        /// <summary>The Extended slot layout the current raw evaluator call
        /// resolves axis indices against (audit 2026-07-25, C34). The old
        /// fixed LX0/LY1/LT2/RX3/RY4/RT5 map matches only the default
        /// 2-stick/2-trigger layout; the packer interleaves by
        /// min(Sticks, Triggers), so a 2/0 Nintendo layout puts RightStickX
        /// at 2 and a 1/2 layout puts RightTrigger at 3. Poll-thread
        /// transient, assigned at the raw evaluator's top; null falls back
        /// to the default map (direct-call tests, primed slots).</summary>
        private static PadForge.Engine.CustomControllerLayout? _currentRawLayout;
        private readonly short[] _preMacroRawAxes = new short[8];

        // Per-pass consume/output accumulators (audit 2026-07-25 round
        // four, R1/R2). Consume used to strip gp INLINE per macro, so an
        // earlier ShortPress with consume (the default) blinded every LATER
        // macro's trigger read of the same button: the tap-vs-hold pair
        // fired neither leg, order-dependently. Deferring the strip to the
        // end of the pass gives every macro the same pre-consumption view
        // (the raw-descriptor lane's documented model), and the OUTPUT
        // overlay re-asserts bits macros generated so consuming trigger A
        // cannot erase a macro's own ButtonPress A. Poll-thread only.
        private ushort _macroPassConsumedButtons;
        private ushort _macroPassOutputButtons;

        // The slot's button pressure for the pass (#530). The three-argument
        // evaluator copies CombinedPressureStates in, the pressure targets
        // write it, and it goes back out for Step 5. The copy from before
        // the pass is the yield gate's baseline, the _preMacroGp rule.
        // Outside that evaluator (the raw lane, a direct two-argument call)
        // a pressure target does nothing. Poll-thread only.
        private PadForge.Engine.Common.ButtonPressureState _macroPressure;
        private PadForge.Engine.Common.ButtonPressureState _preMacroPressure;
        private bool _macroPressureLive;

        /// <summary>The gamepad evaluator with the slot's button pressure
        /// (#530): an axis action on a pressure target writes it, and Step 5
        /// sends what it holds after the pass.</summary>
        internal void EvaluateSlotMacros(ref Gamepad gp, MacroItem[] macros,
            ref PadForge.Engine.Common.ButtonPressureState pressure)
        {
            _macroPressure = pressure;
            _preMacroPressure = pressure;
            _macroPressureLive = true;
            try
            {
                EvaluateSlotMacros(ref gp, macros);
            }
            finally
            {
                pressure = _macroPressure;
                _macroPressureLive = false;
            }
        }
        // 4 words = 128 buttons, the ceiling RawHidState.Create and
        // MacroItem.TriggerCustomButtonWords both enforce (round five, X20:
        // the previous 8 was copied from the axis convention).
        private readonly uint[] _macroPassConsumedWords = new uint[4];
        private readonly uint[] _macroPassOutputWords = new uint[4];
        private uint _macroPassConsumedHats;   // OutputHatDirections

        internal void EvaluateSlotMacros(ref Gamepad gp, MacroItem[] macros)
        {
            _macroPassConsumedButtons = 0;
            _macroPassOutputButtons = 0;
            // #251 AxisLatchRelease reaches across the slot's macros; the
            // poll thread runs one evaluator at a time, so a transient
            // stash is safe (the CancelExecutingPairTwin precedent, made
            // reachable from the action executor).
            _evalMacros = macros;
            _macroWalkIsRaw = false;
            _preMacroGp = gp;
            TakeFireModes(macros);
            var chainCause = MacroChainCause(macros);
            // Fresh slot-device resolution per evaluator call (#9 B-9):
            // device-free trigger entries resolve against the slot's
            // CURRENT online devices, refilled lazily on first need.
            _slotTriggerDeviceSlot = -1;

            for (int m = 0; m < macros.Length; m++)
            {
                var macro = macros[m];
                if (macro == null || !macro.IsEnabled)
                {
                    // #237: disabling a macro resets its combo park and
                    // yield latches, so a re-enable starts from the top.
                    if (macro != null && (macro.ComboResumeIndex != 0 || macro.AwaitReleaseAfterBreak
                        || macro.TriggerPressStreak != 0 || macro.TriggerHoldFired
                        || macro.TriggerHoldStartUtc != DateTime.MinValue
                        || macro.RunReleasedFireToCompletion
                        || macro.ToggleTriggerLatched || macro.ToggleRawWasActive))
                    {
                        macro.ComboResumeIndex = 0;
                        macro.AwaitReleaseAfterBreak = false;
                        // #238: a disabled macro's press chain resets too,
                        // so re-enable inside the window starts fresh. The
                        // HoldForMs transients are the same family: without
                        // the reset, disable mid-hold and re-enable while
                        // still held fired instantly, crediting the
                        // disabled span with no rising edge.
                        macro.TriggerPressStreak = 0;
                        macro.TriggerLastPressUtc = DateTime.MinValue;
                        macro.TriggerHoldStartUtc = DateTime.MinValue;
                        macro.TriggerHoldFired = false;
                        macro.RunReleasedFireToCompletion = false;
                        // #238 Toggle: disabling drops the latch, so a
                        // re-enabled macro starts unlatched and the next
                        // press is a fresh latch-on, never a surprise
                        // latch-off.
                        macro.ToggleTriggerLatched = false;
                        macro.ToggleRawWasActive = false;
                        ClearAxisYields(macro);
                    }
                    // OUTSIDE the transient-reset guard on purpose (round
                    // five, X15): a disabled tick is an OBSERVATION GAP
                    // whether or not any transient happened to be set, and
                    // the guard above trips only when one was. Its own pin
                    // caught this: an idle macro disabled mid-hold kept a
                    // fresh stamp and re-armed a press it never saw.
                    if (macro != null)
                    {
                        macro.LastEvaluatedUtc = DateTime.MinValue;
                        macro.WasTriggerActive = false;
                    }
                    continue;
                }

                // The Fire Mode this pass took (TakeFireModes). Every decision
                // below is made by it, since the setting can change meanwhile.
                var mode = macro.EngineTriggerMode ?? macro.TriggerMode;
                // Read before the trigger (HeldByAPressThatCounts).
                int wait = macro.TriggerWait;

                // Skip macros with no trigger configured (unless Always /
                // CustomExpression mode. Custom always has a formula that
                // evaluates, even if the formula references no variables).
                // #390: a CURRENT menu-cell stamp is a trigger too. A
                // cell-only macro that has EVER been stamped keeps
                // evaluating from then on, stamped or not: the unstamped
                // tick is its release edge, and the edge tracking below
                // (WasTriggerActive, the mode switch) plus the per-tick
                // latch overlay only run past this guard. Skipping
                // unstamped ticks made OnRelease, ShortPress, and
                // SinglePress never fire, made OnPress a once-per-session
                // event when the run finished inside the fire window, and
                // dropped ToggleKey latches. The skip keeps only the
                // never-stamped case (the -1 sentinel), so a cell-less
                // macro with no trigger costs nothing, as before.
                bool menuCellHeld = macro.MenuTriggerTick == MacroPassTick;
                bool hasButtons = macro.UsesRawTrigger || macro.TriggerButtons != 0;
                bool hasOwnTrigger = mode == MacroTriggerMode.Always
                    || mode == MacroTriggerMode.CustomExpression
                    || macro.UsesAxisTrigger || macro.UsesPovTrigger || hasButtons
                    || macro.UsesGestureTrigger || macro.UsesDescriptorTrigger;
                if (!hasOwnTrigger && !menuCellHeld && !macro.IsExecuting)
                {
                    // A stamp keeps the macro evaluating for exactly as long as
                    // the release edge needs, then retires. MenuTriggerTick has
                    // no other clear site anywhere, so leaving it set meant a
                    // macro fired once from a menu cell evaluated on every pass
                    // of both loops for the rest of the session, at the poll
                    // rate, even after the user deleted the cell.
                    if (macro.MenuTriggerTick >= 0 && !macro.WasTriggerActive)
                        macro.MenuTriggerTick = -1;

                    if (macro.MenuTriggerTick < 0 && !MacroHoldsLiveState(macro, mode))
                    {
                        // Reset the edge fields on the way out, the same way the
                        // disabled-macro skip above does. Skipping without them
                        // froze a stale WasTriggerActive, and the first press
                        // after the macro got a trigger again read as already
                        // held and did nothing.
                        macro.WasTriggerActive = false;
                        macro.LastEvaluatedUtc = DateTime.MinValue;
                        macro.FireModeIsNew = false;
                        continue;
                    }
                }

                // Determine trigger state. Buttons, POVs, gestures, descriptors,
                // AND axes must all be active together. A fired menu cell
                // naming this macro ORs in as an independent source (#390).
                bool triggerActive;
                if (!hasOwnTrigger)
                    triggerActive = menuCellHeld;
                else if (mode == MacroTriggerMode.Always)
                    triggerActive = true;
                else if (mode == MacroTriggerMode.CustomExpression)
                    triggerActive = HeldByAPressThatCounts(macro, mode, wait, EvaluateCustomExpressionTrigger(macro, in gp), menuCellHeld) || menuCellHeld;
                else
                {
                    bool buttonOk = true;
                    bool povOk = true;
                    bool gestureOk = true;
                    bool descriptorOk = true;
                    bool axisOk = true;

                    if (hasButtons)
                    {
                        if (macro.UsesRawTrigger)
                            buttonOk = CheckRawButtonTrigger(macro);
                        else
                            buttonOk = (gp.Buttons & macro.TriggerButtons) == macro.TriggerButtons;
                    }
                    if (macro.UsesPovTrigger)
                        povOk = CheckRawPovTrigger(macro);
                    if (macro.UsesGestureTrigger)
                        gestureOk = CheckGestureTrigger(macro);
                    if (macro.UsesDescriptorTrigger)
                        descriptorOk = CheckDescriptorTrigger(macro);
                    if (macro.UsesAxisTrigger)
                    {
                        float threshold = macro.TriggerAxisThreshold / 100f;
                        // Legacy slot-combined axes (OutputController source).
                        for (int ai = 0; ai < macro.TriggerAxisTargets.Length; ai++)
                        {
                            var axTarget = macro.TriggerAxisTargets[ai];
                            var dir = macro.GetAxisDirection(ai);
                            float val = ReadAxisAsVolume(in gp, axTarget); // 0→1

                            if (!AxisTriggerPasses(axTarget, dir, val, threshold))
                            { axisOk = false; break; }
                        }
                    }

                    // Per-device axis entries from multi-device combos. Uses
                    // the same Invert / HalfAxis / DeadZone semantics the
                    // merge-mapping engine uses for axis-to-button sources
                    // (see PadForge.Engine.Common.Mapping.SourceCoercion).
                    // No per-axis-target classification. Every axis index
                    // is evaluated uniformly with the entry's three flags.
                    if (axisOk)
                    {
                        var entries = macro.GetTriggerInputEntries();
                        for (int i = 0; i < entries.Count; i++)
                        {
                            var e = entries[i];
                            if (e.AxisIndex < 0) continue;
                            bool active;
                            if (e.DeviceGuid == Guid.Empty)
                            {
                                // Device-free entry (#9 B-9): satisfied when
                                // ANY online device on the macro's slot
                                // crosses the threshold, the macro-side
                                // mirror of the mapping engine's empty-
                                // DeviceGuid contract.
                                active = AnySlotDeviceAxisEntryActive(macro.PadIndex, e);
                            }
                            else
                            {
                                var ud = FindSlotDeviceByInstanceGuid(e.DeviceGuid, macro.PadIndex);
                                active = TriggerAxisEntryActive(ud, e);
                            }
                            if (!active) { axisOk = false; break; }
                        }
                    }

                    triggerActive = HeldByAPressThatCounts(macro, mode, wait,
                            buttonOk && povOk && gestureOk && descriptorOk && axisOk, menuCellHeld)
                        || menuCellHeld;
                }

                // Shift-layer gate (translator v25, always_on_action): a
                // layer-scoped macro's trigger only counts while its layer
                // is engaged, so OnPress fires on the layer's ENGAGE edge
                // (the gated trigger rises there) and UntilRelease shapes
                // stop on disengage. Applied before the WasTriggerActive
                // latch so re-engaging the layer is a fresh rising edge.
                bool layerOpen = MacroLayerGateOpen(macro);
                // DC20: a menu commit made by leaving a layer is gated by
                // that layer, for that commit's trigger alone.
                if (!layerOpen) triggerActive = triggerActive && LayerExitCommitOpensMacro(macro, mode, menuCellHeld);
                if (macro.FireModeIsNew) TakeTriggerAsItIs(macro, mode, triggerActive);

                // Toggle mode (#238): a trigger-level latch. Each raw
                // rising edge flips it, and downstream sees the LATCH as
                // the trigger state, so the WhileHeld-shape evaluation,
                // holds, and the release-stop all key on "pressed again"
                // instead of the physical release. A press while the
                // sequence waits at a Combo Break goes on behind it and
                // leaves the latch on. One that finds no step behind the
                // break flips it. Layer close clears the latch (the gated
                // trigger already reads inactive above, so a press inside a
                // closed layer cannot flip it either).
                bool pressAtBreak = false;
                if (mode == MacroTriggerMode.Toggle)
                {
                    bool press = triggerActive && !macro.ToggleRawWasActive;
                    macro.ToggleRawWasActive = triggerActive;
                    if (!layerOpen)
                        macro.ToggleTriggerLatched = false;
                    else if (press)
                    {
                        pressAtBreak = !macro.IsExecuting && macro.ComboResumeIndex > 0
                            && macro.ComboResumeIndex < macro.Actions.Count;
                        macro.ToggleTriggerLatched = pressAtBreak || !macro.ToggleTriggerLatched;
                        // Any other press starts or ends the sequence at the top.
                        if (!pressAtBreak && !macro.IsExecuting) macro.ComboResumeIndex = 0;
                    }
                    triggerActive = macro.ToggleTriggerLatched;
                }

                bool wasTriggerActive = macro.WasTriggerActive;
                // Continuity check BEFORE the latch, exactly like
                // wasTriggerActive (round four, R13/R14): the previous
                // sample is trustworthy only when it is RECENT. Any gap
                // (engine stop, this macro disabled, its slot idle-skipped,
                // a profile hot-retain) means an apparent edge on the first
                // tick back may have happened entirely unwatched, and On
                // Short Press must not arm from it. 250ms is two orders
                // above the poll cadence, so only real gaps trip it.
                var nowUtcForEdge = DateTime.UtcNow;
                bool edgeObserved =
                    (nowUtcForEdge - macro.LastEvaluatedUtc).TotalMilliseconds <= 250.0;
                macro.WasTriggerActive = triggerActive;
                macro.LastEvaluatedUtc = nowUtcForEdge;

                // Until Next Press: the next press ends the run and counts
                // for nothing else. It arms no double press or hold, and the
                // run cannot start again until it is released, the combo
                // break's wait. The press that started the run cannot end it:
                // the run starts below this check. A closed layer ends the
                // run too, as it ends an until-release run.
                bool nextPress = triggerActive && !wasTriggerActive;
                if (macro.IsExecuting && macro.RepeatMode == MacroRepeatMode.UntilNextPress
                    && (nextPress || !layerOpen))
                {
                    EndRunOnNextPress(macro);
                    macro.AwaitReleaseAfterBreak = triggerActive;
                    if (nextPress) wasTriggerActive = true;
                }

                // Determine if we should start execution based on trigger mode.
                bool shouldStart = false;
                switch (mode)
                {
                    case MacroTriggerMode.OnPress:
                        shouldStart = triggerActive && !wasTriggerActive;
                        break;
                    case MacroTriggerMode.OnRelease:
                        shouldStart = !triggerActive && wasTriggerActive;
                        break;
                    case MacroTriggerMode.WhileHeld:
                        shouldStart = triggerActive;
                        break;
                    case MacroTriggerMode.Toggle:
                        // #238: WhileHeld-style on the latch (transformed
                        // above), except at a Combo Break, where only a press
                        // starts. Toggle's and Turbo's forced until-release
                        // stop lives in the stop block and their repeat in
                        // the executor.
                        shouldStart = triggerActive && (pressAtBreak || macro.ComboResumeIndex == 0);
                        break;
                    case MacroTriggerMode.Turbo:
                        shouldStart = triggerActive;
                        break;
                    case MacroTriggerMode.Always:
                        shouldStart = !macro.IsExecuting && layerOpen;
                        break;
                    case MacroTriggerMode.CustomExpression:
                        // Rising edge of the formula result crossing 0.5,
                        // matching OnPress semantics for a synthetic boolean.
                        shouldStart = triggerActive && !wasTriggerActive;
                        break;
                    case MacroTriggerMode.HoldForMs:
                        shouldStart = EvaluateHoldForMsTrigger(macro, triggerActive, wasTriggerActive);
                        break;
                    case MacroTriggerMode.ShortPress:
                        // #253: fires at the falling edge when the hold
                        // stayed under TriggerHoldMs, the HoldForMs twin.
                        shouldStart = EvaluateShortPressTrigger(macro, triggerActive, wasTriggerActive, layerOpen, edgeObserved);
                        break;
                    case MacroTriggerMode.DoublePress:
                        shouldStart = EvaluateDoublePressTrigger(macro, triggerActive, wasTriggerActive);
                        break;
                    case MacroTriggerMode.TriplePress:
                        shouldStart = EvaluateTriplePressTrigger(macro, triggerActive, wasTriggerActive);
                        break;
                    case MacroTriggerMode.SinglePress:
                        // A closed shift layer voids the pending single
                        // outright: the LayerMask contract says the trigger
                        // only counts while the layer is engaged, and the
                        // deferred fire would otherwise land AFTER the
                        // layer disengaged.
                        if (!layerOpen)
                        {
                            macro.TriggerPressStreak = 0;
                            macro.TriggerLastPressUtc = DateTime.MinValue;
                            shouldStart = false;
                        }
                        else
                        {
                            shouldStart = EvaluateSinglePressTrigger(macro, triggerActive, wasTriggerActive);
                        }
                        break;
                }

                // A While Held or Always macro that lets go between two runs
                // of a part begins at the top next time. One that waits at a
                // Combo Break keeps its place.
                if (!triggerActive && wasTriggerActive && !macro.IsExecuting && !macro.AwaitReleaseAfterBreak
                    && mode is MacroTriggerMode.WhileHeld or MacroTriggerMode.Always)
                    macro.ComboResumeIndex = 0;

                // #237 combo break: a parked sequence must not auto-resume
                // while a hold-shaped trigger is still down; the break
                // demands a fresh press. The guard opens on the first
                // inactive tick.
                // Toggle needs no guard: its triggerActive is the latch,
                // which the break leaves on, and only a press starts it
                // behind the break (the mode switch above).
                if (macro.AwaitReleaseAfterBreak && (mode == MacroTriggerMode.Toggle || !triggerActive))
                    macro.AwaitReleaseAfterBreak = false;

                // Start new execution if triggered and not already executing.
                var triggerCause = MacroTriggerCause(macro, mode, chainCause);
                if (shouldStart && !macro.IsExecuting && !macro.AwaitReleaseAfterBreak
                    // R5 (round four): an empty macro must never START. The
                    // advance routine is gated on Actions.Count > 0, so a
                    // start with zero actions wedged IsExecuting and the
                    // deferred-completion flag forever, and the consume gate
                    // then ate every later press of the trigger.
                    && macro.Actions.Count > 0)
                {
                    // A starting hold-pair leg cancels its executing twin
                    // (audit #2 M6): a re-press during the twin's pending
                    // delay_end Delay would otherwise let the stale Clear
                    // fire mid-hold and release the NEW hold. Runs at
                    // start, not at the raw rising edge, so a HoldForMs
                    // press leg cancels at its threshold crossing and a
                    // pending release still legitimately ends the
                    // PREVIOUS hold while the next press sits under the
                    // threshold.
                    if (macro.PairId != 0)
                        CancelExecutingPairTwin(macros, macro);
                    macro.IsExecuting = true;
                    macro.RunCause = triggerCause;
                    // A deferred single firing with the button already up
                    // must run its sequence ONE full pass: the UntilRelease
                    // stop below would otherwise kill it the same frame
                    // (the release already happened) and a quick tap ran
                    // zero actions. The flag suppresses the release-stop
                    // until the pass completes.
                    macro.RunReleasedFireToCompletion =
                        (mode == MacroTriggerMode.SinglePress
                         || mode == MacroTriggerMode.ShortPress
                         || (mode == MacroTriggerMode.OnRelease && StopsAtTheRelease(macro)))
                        && !triggerActive;
                    // #237: resume from a combo-break park (0 = the top).
                    macro.CurrentActionIndex = macro.ComboResumeIndex;
                    macro.ActionStartTime = DateTime.UtcNow;
                    macro.RemainingRepeats = macro.RepeatMode == MacroRepeatMode.FixedCount
                        ? macro.RepeatCount : 1;
                    ResetMouseAccumulators(macro);
                }

                // For WhileHeld + UntilRelease: stop when trigger is released.
                // An Always macro has no trigger to release. Its layer is
                // what holds it, and it stops when that closes.
                // Release linger (translator v22, Steam delay_end on
                // autofire): the pulse train keeps running ReleaseLingerMs
                // past the release; a re-press inside the window clears the
                // pending stop (the M6 cancel-on-re-press shape applied to
                // the stop leg).
                if (triggerActive)
                    macro.ReleaseLingerStartUtc = DateTime.MinValue;
                // An adaptive trigger effect held until this macro's
                // trigger releases ends here (#531), whatever the run is
                // doing: the effect follows the trigger, not the run.
                else
                    ReleaseHeldTriggerEffects(macro);
                if (macro.IsExecuting &&
                    // #238: Toggle and Turbo carry until-release semantics
                    // regardless of the authored RepeatMode; for Toggle,
                    // triggerActive is the latch, so this fires on unlatch.
                    (macro.RepeatMode == MacroRepeatMode.UntilRelease
                     || mode == MacroTriggerMode.Toggle
                     || mode == MacroTriggerMode.Turbo
                     // An ALL-CONTINUOUS run (Repeat While Held turbos, mouse
                     // moves, volume follows) has no sequence completion to end
                     // it, so it carries until-release semantics regardless of
                     // the authored RepeatMode. Without this, WhileHeld +
                     // FixedCount + a turbo action started on a trigger pull
                     // and never stopped: the run outlived the release forever
                     // (owner report 2026-08-10, AxisTriggerReleaseReproTests).
                     // The executor's own comment promised "a held run ...
                     // stops on release"; this makes that true for every
                     // RepeatMode beyond UntilRelease. Until Next Press has
                     // its own end, the next press.
                     || (PartIsContinuous(macro) && macro.RepeatMode != MacroRepeatMode.UntilNextPress)) &&
                    !triggerActive
                    && !macro.RunReleasedFireToCompletion
                    && !WithinReleaseLinger(macro))
                {
                    macro.IsExecuting = false;
                    macro.CurrentActionIndex = 0;
                    // #237: an UntilRelease stop re-arms the combo from the
                    // top and releases any yield latches.
                    macro.ComboResumeIndex = 0;
                    ClearAxisYields(macro);
                    macro.ReleaseLingerStartUtc = DateTime.MinValue;
                    // Looping macro sounds are trigger-bound on this path:
                    // release stops them (one-shots play out).
                    StopLoopsOf(macro);
                    // A press leg the release cut short owes its up, and no
                    // later pass of this run will send it (EndMacroRun's drain).
                    ReleasePendingPresses(macro);
                }

                // Execute current action if macro is running.
                // Deleting the last action of a RUNNING macro empties the
                // live collection, and no completion path can then clear the
                // run (round five, X14): IsExecuting stayed set forever and
                // the consume gate ate every later press.
                if (macro.IsExecuting && macro.Actions.Count == 0) EndMacroRun(macro);
                if (macro.IsExecuting && macro.Actions.Count > 0)
                {
                    // What fed it on this pass joins the run's cause. The
                    // trigger's cause already holds the run's own mark
                    // (MacroChainCause), so the mark never comes off mid-run.
                    macro.RunCause = triggerCause;
                    _currentMacroCause = macro.RunCause;
                    ExecuteMacroActions(ref gp, macro, mode);
                }
                // After the run, so a loop it starts with the trigger up is
                // never heard.
                if (!triggerActive && _soundLoops.Count > 0) StopLoopsAtRelease(macro, mode);

                // Consume trigger buttons if configured. This strip handles
                // Xbox bitmask triggers only; raw device-button and
                // descriptor triggers are consumed at the SOURCE READ in
                // Step 3 instead (RebuildConsumedTriggerSources, 2026-07-25),
                // since the raw press lives on the device and its mapped
                // output never has a single bitmask to strip here.
                // Toggle consumes on the RAW button instead (#238 audit
                // 2026-07-24): for that mode triggerActive is the latch and
                // the unlatch press drives it false while the stop block
                // clears IsExecuting, so both gate terms went false exactly
                // when the physical button was down and the second press
                // leaked through to the game. Consuming on the raw state
                // keeps "the macro eats its trigger" true for both presses.
                bool consumeNow = mode == MacroTriggerMode.Toggle
                    ? macro.ToggleRawWasActive
                    // ShortPress consumes while the trigger is HELD (audit
                    // 2026-07-25, C18). It starts on the falling edge, so
                    // "active AND executing" is never simultaneously true
                    // and the checkbox was silently inert for the mode.
                    // Eating the press as it happens is also what the
                    // tap-vs-hold pairing wants: the button's own binding
                    // must not fire alongside either half.
                    : mode == MacroTriggerMode.ShortPress
                        ? (triggerActive || macro.IsExecuting)
                        : (triggerActive && macro.IsExecuting);
                // Modes that never READ the trigger list never consume it,
                // the rule Step 3's source-read consume already follows (C30).
                // A macro switched into one of them keeps its old trigger bits,
                // and with the consume checkbox hidden in both modes it kept
                // stripping that button from the game for as long as it ran.
                bool modeReadsTrigger = mode != MacroTriggerMode.Always
                    && mode != MacroTriggerMode.CustomExpression;
                if (macro.ConsumeTriggerButtons && consumeNow && modeReadsTrigger && !macro.UsesRawTrigger)
                {
                    // Accumulate; the strip lands once, after the walk (R2).
                    _macroPassConsumedButtons |= macro.TriggerButtons;
                }

                // Toggle latches apply every frame while the macro is enabled
                // (issue #9 wave 1b), independent of IsExecuting. The consume
                // no longer happens here: it accumulates above and strips ONCE
                // after the walk, so a latched button survives by being in the
                // output overlay, not by ordering (round five, X18 corrects a
                // comment the deferral inverted). Any new latch branch that
                // writes buttons MUST feed the overlay or it will be stripped.
                ApplyMacroLatches(ref gp, macro);
            }

            // Deferred consume (R2) with output overlay (R1): strip the
            // accumulated trigger bits once, then re-assert every bit a
            // macro generated this pass, so consuming trigger A never
            // erases a macro's own A output and never blinds a sibling.
            if (_macroPassConsumedButtons != 0)
                gp.Buttons = (ushort)((gp.Buttons & (ushort)~_macroPassConsumedButtons)
                                      | _macroPassOutputButtons);
            FlushChromaColors();
        }

        /// <summary>Shift-layer gate for layer-scoped macros (translator
        /// v25 / #254). Semantics of <see cref="MacroItem.LayerMask"/>:
        /// "" = ANY layer (ungated, every pre-#254 macro), "Base" = only
        /// while Base is effectively engaged, honoring the engaged layer's
        /// InheritUnmapped exactly like a Base ROW does, any other value =
        /// only while that layer is engaged. Scoped to the MACRO'S OWN
        /// slot (#254 A-4): the old any-slot walk was safe only while
        /// masks were import-unique ("Layer_{fileId}_{presetId}"), and
        /// hand-authored masks derive from layer names uniquified only
        /// WITHIN a slot, so two slots both named "Shift" would
        /// cross-trigger. The split-config case the walk existed for (twin
        /// activators live on whichever set owns the layer's rows while
        /// the macro rides the Xbox slot) survives as a fallback: when the
        /// macro's own slot does not DECLARE the mask at all, any slot's
        /// engagement still opens it. Reads engagement through the pure
        /// <see cref="GetEngagedLayerMask"/> (no activator re-tick).</summary>
        private static bool MacroLayerGateOpen(MacroItem macro)
        {
            string mask = macro.LayerMask;
            if (string.IsNullOrEmpty(mask)) return true; // "" = any layer
            var sets = SettingsManager.SlotMappingSets;
            if (sets == null) return true; // no layer machinery: fail open

            int slot = macro.PadIndex;
            if (slot < 0 || slot >= sets.Length)
                return AnySlotEngages(sets, mask); // unset slot: legacy walk

            var ownSet = sets[slot];
            string engaged = ownSet != null ? GetEngagedLayerMask(slot, ownSet) : "Base";

            if (string.Equals(mask, "Base", StringComparison.Ordinal))
            {
                // The Base-ROW contract (#221 family): open while Base is
                // engaged on the MACRO'S OWN slot, and while a non-Base
                // layer with InheritUnmapped lets Base fall through.
                if (!string.Equals(engaged, "Base", StringComparison.Ordinal))
                    return ownSet != null && LayerInheritsUnmapped(ownSet, engaged);

                // Split-import fallback, scoped by IMPORT DOMAIN (round five).
                // A Workshop import can put an action-set switch on the KBM
                // slot while its macros ride the Xbox slot; a set engaged
                // there REPLACES Base here, so a Base-scoped macro must
                // close. Round three walked every slot unconditionally and
                // coupled unrelated pads; round four removed the walk and
                // pushed the job onto the translator, which could not help
                // profiles that were already imported (nothing re-translates
                // them) and mis-emitted activators besides. The domain check
                // is the missing discriminator, and it needs no new data:
                // import masks are "Layer_{fileId}_{presetId}", so the
                // fileId segment already identifies which slots came from
                // ONE import. Hand-authored masks are name-derived and never
                // match that grammar, so two pads that both own "Shift"
                // share no domain and stay independent.
                if (ownSet == null) return true;
                for (int s2 = 0; s2 < sets.Length; s2++)
                {
                    if (s2 == slot) continue;
                    var other = sets[s2];
                    if (other == null) continue;
                    string otherEngaged = GetEngagedLayerMask(s2, other);
                    if (string.Equals(otherEngaged, "Base", StringComparison.Ordinal)) continue;
                    // An overlay layer leaves Base showing through; only a
                    // replacing set closes it.
                    if (LayerInheritsUnmapped(other, otherEngaged)) continue;
                    if (!SlotSharesImportDomain(ownSet, otherEngaged)) continue;
                    return false;
                }
                return true;
            }

            if (string.Equals(engaged, mask, StringComparison.Ordinal)) return true;

            // Split-config fallback: only when the macro's own slot does
            // not declare the mask. A same-named mask engaged on a foreign
            // slot must NOT open a macro whose own slot declares it.
            if (!SlotDeclaresMask(ownSet, mask))
                return AnySlotEngages(sets, mask);
            return false;
        }

        /// <summary>A layer macro's trigger key (keyboard state index) or
        /// mouse button (0=L, 1=M, 2=R, 3=X1, 4=X2) that the low-level hooks
        /// eat while the macro's layer gate is open
        /// (InputService.CollectMacroTriggerKeys). A mouse's movement or wheel
        /// has no index and names its mouse and the parts the trigger takes
        /// instead.</summary>
        internal readonly record struct HookTriggerKey(MacroItem Macro, int Index, bool Mouse,
            PadForge.Engine.Common.ConsumedMouse Motion = null,
            PadForge.Engine.Common.MouseParts Parts = PadForge.Engine.Common.MouseParts.None);

        private static volatile HookTriggerKey[] _layerGatedHookKeys = Array.Empty<HookTriggerKey>();

        // What the last publish handed the hooks, and this tick's scratch.
        // Poll thread only (the loop's exit publish runs on it too).
        private static readonly ulong[] _gatedKeyBitsPublished = new ulong[4];
        private static readonly ulong[] _gatedKeyBitsNow = new ulong[4];
        private static int _gatedMouseBitsPublished;

        /// <summary>The apply's layer macro trigger inputs, on the UI thread.
        /// The poll thread reads them each tick.</summary>
        internal static void SetLayerGatedHookKeys(HookTriggerKey[] keys)
            => _layerGatedHookKeys = keys ?? Array.Empty<HookTriggerKey>();

        /// <summary>A key (keyboard state index) or mouse button that a
        /// mapping row reads and the low-level hooks eat only while the
        /// engine evaluates that row (<see cref="RowReadsUnder"/>), from
        /// InputService.CollectSuppressedInputs. A mouse's movement or wheel
        /// has no index and names its mouse and the parts the row reads
        /// instead.</summary>
        internal readonly record struct HookRowKey(int Slot, MappingSet Set, MappingRow Row, int Index, bool Mouse,
            PadForge.Engine.Common.ConsumedMouse Motion = null,
            PadForge.Engine.Common.MouseParts Parts = PadForge.Engine.Common.MouseParts.None);

        private static volatile HookRowKey[] _layerGatedHookRows = Array.Empty<HookRowKey>();
        private static volatile bool _hookRowsChanged;

        // The layer each row-gated slot had engaged when the row bits were
        // last worked out, and those bits. Poll thread only.
        private static readonly string[] _hookRowLayers = new string[MaxPads];
        private static readonly ulong[] _hookRowKeyBits = new ulong[4];
        private static int _hookRowMouseBits;
        private static bool _hookRowBitsCurrent;

        /// <summary>The apply's layer-gated row inputs, on the UI thread.
        /// The poll thread works their bits out again on its next publish.</summary>
        internal static void SetLayerGatedHookRows(HookRowKey[] rows)
        {
            _layerGatedHookRows = rows ?? Array.Empty<HookRowKey>();
            _hookRowsChanged = true;
        }

        /// <summary>Poll thread: the row inputs the hooks eat now, worked out
        /// again only when the apply handed new ones or a row-gated slot's
        /// engaged layer moved. Otherwise the last bits stand, read with no
        /// allocation.</summary>
        private static void UpdateHookRowBits()
        {
            bool recompute = !_hookRowBitsCurrent;
            if (_hookRowsChanged)
            {
                _hookRowsChanged = false;
                recompute = true;
            }
            var rows = _layerGatedHookRows;
            var sets = SettingsManager.SlotMappingSets;
            uint seen = 0;
            for (int i = 0; i < rows.Length; i++)
            {
                int slot = rows[i].Slot;
                if ((uint)slot >= MaxPads || (seen & (1u << slot)) != 0) continue;
                seen |= 1u << slot;
                // The set the engine reads now, as its own passes ask, so the
                // engaged-layer memo is not rebuilt each tick when a writer
                // swapped the set before the next apply.
                var live = sets != null && slot < sets.Length ? sets[slot] : null;
                string engaged = GetEngagedLayerMask(slot, live ?? rows[i].Set);
                if (string.Equals(engaged, _hookRowLayers[slot], StringComparison.Ordinal)) continue;
                _hookRowLayers[slot] = engaged;
                recompute = true;
            }
            if (!recompute) return;

            _hookRowBitsCurrent = true;
            Array.Clear(_hookRowKeyBits);
            _hookRowMouseBits = 0;
            for (int i = 0; i < rows.Length; i++)
                if (rows[i].Motion != null) rows[i].Motion.RowsNow = PadForge.Engine.Common.MouseParts.None;
            for (int i = 0; i < rows.Length; i++)
            {
                var e = rows[i];
                if ((uint)e.Slot >= MaxPads || !RowReadsUnder(e.Set, e.Row, _hookRowLayers[e.Slot])) continue;
                if (e.Motion != null)
                    e.Motion.RowsNow |= e.Parts;
                else if (e.Mouse)
                {
                    if ((uint)e.Index < 5) _hookRowMouseBits |= 1 << e.Index;
                }
                else if ((uint)e.Index < 256)
                {
                    _hookRowKeyBits[e.Index >> 6] |= 1UL << (e.Index & 63);
                }
            }
        }

        /// <summary>Poll thread, with the row bits current: the movement and
        /// wheel turns each consumed mouse has held on the layers engaged now,
        /// and whether a mapping reads the pointer. One length check while no
        /// mouse is consumed.</summary>
        private static void PublishConsumedMice(bool evaluating, HookTriggerKey[] macros)
        {
            var mice = PadForge.Engine.Common.MouseMotionConsume.Mice;
            if (mice.Length == 0) return;
            bool pointerRead = evaluating && PadForge.Services.CursorControlService.PointerReadLately;
            if (PadForge.Engine.Common.MouseMotionConsume.PointerRead != pointerRead)
                PadForge.Engine.Common.MouseMotionConsume.PointerRead = pointerRead;
            foreach (var mouse in mice)
            {
                var now = PadForge.Engine.Common.MouseParts.None;
                if (evaluating && mouse.OnLayers != PadForge.Engine.Common.MouseParts.None)
                {
                    now = mouse.RowsNow;
                    for (int i = 0; i < macros.Length; i++)
                        if (macros[i].Motion == mouse && MacroLayerGateOpen(macros[i].Macro)) now |= macros[i].Parts;
                }
                if (mouse.OnLayersNow != now) mouse.OnLayersNow = now;
            }
        }

        /// <summary>Poll thread, after the macro pass: hands the hooks the
        /// trigger inputs of the layer macros whose gate is open now, by the
        /// engine's own rule (<see cref="MacroLayerGateOpen"/>), with the
        /// inputs of the layer-gated rows the engine evaluates now
        /// (<see cref="RowReadsUnder"/>), and only when they changed, so a
        /// tick with nothing new allocates nothing and makes no call.
        /// <paramref name="evaluating"/> is false while no slot's macros or
        /// rows run (idle, a focus suspension, the loop's exit), and then the
        /// hooks eat no consume set at all, the static one included
        /// (InputHookManager.ConsumePaused). The hooks pair each key's up with its
        /// down, so a key held across a change goes on as it began
        /// (InputHookManager.ConsumeKey).</summary>
        internal static void PublishLayerGatedHookKeys(bool evaluating)
        {
            // With nothing evaluated the hooks eat no consume set, the static
            // one included. Written only when it changes.
            if (PadForge.Engine.Common.InputHookManager.ConsumePaused == evaluating)
                PadForge.Engine.Common.InputHookManager.ConsumePaused = !evaluating;

            var entries = _layerGatedHookKeys;
            var keyBits = _gatedKeyBitsNow;
            Array.Clear(keyBits);
            int mouseBits = 0;
            if (!evaluating)
            {
                // The next evaluating tick works the row bits out afresh.
                _hookRowBitsCurrent = false;
            }
            else
            {
                UpdateHookRowBits();
                for (int w = 0; w < keyBits.Length; w++) keyBits[w] = _hookRowKeyBits[w];
                mouseBits = _hookRowMouseBits;
                for (int i = 0; i < entries.Length; i++)
                {
                    var e = entries[i];
                    if (e.Macro == null || e.Motion != null || !MacroLayerGateOpen(e.Macro)) continue;
                    if (e.Mouse)
                    {
                        if ((uint)e.Index < 5) mouseBits |= 1 << e.Index;
                    }
                    else if ((uint)e.Index < 256)
                    {
                        keyBits[e.Index >> 6] |= 1UL << (e.Index & 63);
                    }
                }
            }
            PublishConsumedMice(evaluating, entries);

            if (mouseBits == _gatedMouseBitsPublished
                && keyBits.AsSpan().SequenceEqual(_gatedKeyBitsPublished))
                return;

            keyBits.CopyTo(_gatedKeyBitsPublished, 0);
            _gatedMouseBitsPublished = mouseBits;
            var keys = new HashSet<int>();
            for (int k = 0; k < 256; k++)
                if ((keyBits[k >> 6] & (1UL << (k & 63))) != 0) keys.Add(k);
            var buttons = new HashSet<int>();
            for (int b = 0; b < 5; b++)
                if ((mouseBits & (1 << b)) != 0) buttons.Add(b);
            PadForge.Engine.Common.InputHookManager.SetLayerGatedSuppression(keys, buttons);
        }

        /// <summary>DC20. With the macro's layer gate closed on the layer
        /// engaged now, true when what fired the macro is a live menu commit
        /// that a layer's ending made, and the gate opens on that layer. Two
        /// shapes carry one: a macro cell's stamp, which records the layer,
        /// and an imported cell binding, whose macro triggers on the cell's
        /// own descriptor. A trigger with any other part (a button, a POV, a
        /// gesture, an axis, another descriptor, Always or a custom
        /// expression) keeps the gate closed: those parts are the departed
        /// layer's other sources, inactive after the exit.</summary>
        private static bool LayerExitCommitOpensMacro(MacroItem macro, MacroTriggerMode mode, bool menuCellHeld)
        {
            if (menuCellHeld && macro.MenuTriggerExitLayer != null
                && MacroLayerGateOpenOn(macro, macro.MenuTriggerExitLayer))
                return true;

            if (mode == MacroTriggerMode.Always
                || mode == MacroTriggerMode.CustomExpression
                || macro.UsesRawTrigger || macro.TriggerButtons != 0
                || macro.UsesPovTrigger || macro.UsesGestureTrigger || macro.UsesAxisTrigger)
                return false;
            var entries = macro.GetTriggerInputEntries();
            long nowMs = PadForge.Engine.Menus.MenuClock.NowMs;
            bool any = false;
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (e.AxisIndex >= 0 || e.RawButton >= 0
                    || !string.IsNullOrEmpty(e.Pov) || !string.IsNullOrEmpty(e.GestureDescriptor))
                    return false;
                if (string.IsNullOrEmpty(e.SourceDescriptor)) continue;
                if (!PadForge.Engine.Common.Mapping.SourceCoercion.TryParseMenuItem(
                        e.SourceDescriptor, out int menuId, out int itemIndex))
                    return false;
                string layer = LayerExitCommitLayer(macro.PadIndex, menuId, itemIndex, nowMs);
                if (layer == null || !MacroLayerGateOpenOn(macro, layer)) return false;
                any = true;
            }
            return any;
        }

        /// <summary>The layer gate as it reads with <paramref name="engaged"/>
        /// engaged on the macro's own slot, the departed layer of a commit
        /// its ending made (DC20). Base follows the Base-row contract the
        /// live gate uses: open under a layer that inherits unmapped targets.</summary>
        private static bool MacroLayerGateOpenOn(MacroItem macro, string engaged)
        {
            string mask = macro.LayerMask;
            if (string.IsNullOrEmpty(mask)) return true;
            if (string.Equals(mask, engaged, StringComparison.Ordinal)) return true;
            if (!string.Equals(mask, "Base", StringComparison.Ordinal)) return false;
            var sets = SettingsManager.SlotMappingSets;
            int slot = macro.PadIndex;
            var ownSet = sets != null && slot >= 0 && slot < sets.Length ? sets[slot] : null;
            return ownSet != null && LayerInheritsUnmapped(ownSet, engaged);
        }

        /// <summary>True when any slot's set currently engages the mask
        /// (the pre-#254 walk, kept for the split-config and unset-slot
        /// fallbacks).</summary>
        private static bool AnySlotEngages(MappingSet[] sets, string mask)
        {
            for (int s = 0; s < sets.Length; s++)
            {
                var set = sets[s];
                if (set == null) continue;
                if (string.Equals(GetEngagedLayerMask(s, set), mask, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        /// <summary>Length of a mask's "Layer_{fileId}_" import-domain
        /// prefix, or -1 when the mask is not import-grammar (round five).
        /// The translator mints set masks as "Layer_{fileId}_{presetId}",
        /// so the leading two segments identify the IMPORT that produced
        /// them, which is exactly the "are these slots related" signal the
        /// Base gate needs. Hand-authored masks derive from layer names and
        /// never match, which is what keeps independent pads independent.</summary>
        internal static int ImportDomainPrefixLength(string mask)
        {
            if (string.IsNullOrEmpty(mask)) return -1;
            const string Head = "Layer_";
            if (!mask.StartsWith(Head, StringComparison.Ordinal)) return -1;
            int second = mask.IndexOf('_', Head.Length);
            // Require a non-empty fileId segment and something after it.
            if (second <= Head.Length || second + 1 >= mask.Length) return -1;
            return second + 1;
        }

        /// <summary>True when the slot declares any mask from the same
        /// import as <paramref name="foreignMask"/> (round five). Walks the
        /// slot's own activators and cycle rings; allocation-free, because
        /// this runs on the poll thread per Base-scoped macro.</summary>
        internal static bool SlotSharesImportDomain(MappingSet set, string foreignMask)
        {
            int flen = ImportDomainPrefixLength(foreignMask);
            if (flen < 0) return false;   // hand-authored: never a domain match
            var acts = set?.ShiftActivators;
            if (acts == null) return false;
            for (int i = 0; i < acts.Count; i++)
            {
                var a = acts[i];
                if (a == null) continue;
                if (MaskSharesDomain(a.LayerMask, foreignMask, flen)) return true;
                string ring = a.CycleLayers;
                if (string.IsNullOrEmpty(ring)) continue;
                int start = 0;
                while (start < ring.Length)
                {
                    int sep = ring.IndexOf('|', start);
                    int end = sep < 0 ? ring.Length : sep;
                    if (end > start && MaskSharesDomain(ring, foreignMask, flen, start, end - start))
                        return true;
                    if (sep < 0) break;
                    start = sep + 1;
                }
            }
            return false;
        }

        private static bool MaskSharesDomain(string mask, string foreignMask, int flen)
            => MaskSharesDomain(mask, foreignMask, flen, 0, mask?.Length ?? 0);

        private static bool MaskSharesDomain(string mask, string foreignMask, int flen, int start, int len)
        {
            if (mask == null || len < flen) return false;
            return string.CompareOrdinal(mask, start, foreignMask, 0, flen) == 0;
        }

        /// <summary>True while a macro still owns output or a pending edge,
        /// so retiring it from evaluation would strand that state.
        ///
        /// <para>The menu-cell retirement exists so a macro fired once from a
        /// cell stops evaluating at poll rate forever. It skipped the whole
        /// loop body, though, including the per-frame latch pass that keeps a
        /// latched key or button in the desired set. Two ticks after a cell
        /// press the reconcile therefore released the key while the latch bit
        /// stayed set, so the next press toggled the macro OFF. A deferred
        /// press mode never fired at all, because it needs a later tick to
        /// reach its window and the retirement removed it first.</para></summary>
        private bool MacroHoldsLiveState(MacroItem macro, MacroTriggerMode mode)
        {
            if (macro?.Actions == null) return false;
            for (int i = 0; i < macro.Actions.Count; i++)
            {
                var a = macro.Actions[i];
                if (a == null) continue;
                if (a.VcToggleLatched || a.KeyToggleLatched || a.MouseToggleLatched
                    || a.VcAxisToggleLatched || a.WheelToggleLatched) return true;
                if (_pressDownSent.Contains(a)) return true;
            }
            // A deferred press mode has an armed window waiting for the tick
            // that fires it, so retiring the macro before that tick means it
            // never fires at all. Only those modes read the stamps, and their
            // own evaluators clear them once the window closes, so this
            // releases on its own. Every other mode leaves a stamp behind
            // that nothing clears, which would hold the macro in evaluation
            // for the rest of the session: the very cost the retirement was
            // added to remove.
            bool deferredPressMode =
                mode == MacroTriggerMode.SinglePress
                || mode == MacroTriggerMode.DoublePress
                || mode == MacroTriggerMode.TriplePress
                || mode == MacroTriggerMode.ShortPress
                || mode == MacroTriggerMode.HoldForMs;
            return deferredPressMode
                && (macro.TriggerLastPressUtc != DateTime.MinValue
                    || macro.TriggerHoldStartUtc != DateTime.MinValue);
        }

        /// <summary>Ends a run and re-arms it, the shape every completion
        /// path uses (round five, X14).</summary>
        private void EndMacroRun(MacroItem macro)
        {
            // Any press leg this run left between its down and its duration
            // owes an up, and ending the run is the last chance to send it.
            ReleasePendingPresses(macro);
            macro.IsExecuting = false;
            macro.CurrentActionIndex = 0;
            macro.ComboResumeIndex = 0;
            macro.RunReleasedFireToCompletion = false;
            ClearAxisYields(macro);
        }

        /// <summary>Whether a macro's own trigger is held by a press that counts.
        /// What was pressed for a recording is mostly still held as the
        /// recording ends. No Fire Mode counts that press or its release, so the
        /// inputs count as up until they were let go once
        /// (MacroItem.TriggerWait). A menu cell that runs the macro meanwhile
        /// keeps its own press and release, so what the macro saw before the wait
        /// is forgotten once, as the wait begins. <paramref name="wait"/> is read
        /// before the trigger, since a recording writes the trigger
        /// first.</summary>
        private static bool HeldByAPressThatCounts(MacroItem macro, MacroTriggerMode mode, int wait, bool held, bool menuCellHeld)
        {
            bool begins = wait != 0 && !macro.PressIsForgotten;
            macro.PressIsForgotten = wait != 0;
            if (wait == 0) return held;
            if (menuCellHeld) return false;
            if (begins)
            {
                // A macro that saw the press forgets it. On Release would take
                // the wait for the release, and a short, single, double or triple
                // press would go on from it.
                if (mode == MacroTriggerMode.OnRelease) macro.WasTriggerActive = false;
                macro.TriggerHoldStartUtc = DateTime.MinValue;
                macro.TriggerLastPressUtc = DateTime.MinValue;
                macro.TriggerPressStreak = 0;
            }
            // Only the 1 that was read before the trigger. A recording can have
            // ended since with a new trigger, which this pass has not looked at.
            if (!held && wait == 1) macro.EndWaitForRelease();
            return false;
        }

        /// <summary>Takes each macro's Fire Mode for the pass that begins. The
        /// window's thread can set another one at any moment, so a pass makes
        /// every decision about a macro by the one it takes here, and the next
        /// pass sees a newer one. A change ends what the old mode started, here
        /// on the thread that runs it. That comes before the chain's cause is
        /// read, so that a run that ends lends the one after it no mark. A macro
        /// that was never evaluated has nothing to end. One that is off runs
        /// under no mode, so turning it off ends its run here too, once: the
        /// pass under way at that moment can have gone on with it.</summary>
        private void TakeFireModes(MacroItem[] macros)
        {
            for (int m = 0; m < macros.Length; m++)
            {
                var macro = macros[m];
                if (macro == null) continue;
                MacroTriggerMode? mode = macro.IsEnabled ? macro.TriggerMode : null;
                var old = macro.EngineTriggerMode;
                if (old == mode) continue;
                if (old != null) EndRunOfOldFireMode(macro);
                // Off ends the toggles of its steps as well.
                if (mode == null) macro.ForgetRun();
                macro.FireModeIsNew = old != null && mode != null;
                macro.EngineTriggerMode = mode;
            }
        }

        /// <summary>Takes the trigger for its own last state on the first pass
        /// under another Fire Mode, and on the first one after a recording that
        /// left a held trigger as it was (MacroItem.GoOnAfterRecording). Neither
        /// is a press or a release: the last state that the old mode left can be
        /// its latch, its formula or Always. While Held, Turbo and Always start
        /// by the state alone and so still start at the change.</summary>
        private static void TakeTriggerAsItIs(MacroItem macro, MacroTriggerMode mode, bool held)
        {
            macro.FireModeIsNew = false;
            // Toggle keeps the button apart from its latch, and the rest of the
            // pass reads the latch as the trigger. It is off after a change of
            // the mode, and a recording leaves it as it was.
            bool toggle = mode == MacroTriggerMode.Toggle;
            macro.ToggleRawWasActive = toggle && held;
            macro.WasTriggerActive = toggle ? macro.ToggleTriggerLatched : held;
        }

        /// <summary>Ends all that a macro's old Fire Mode started or armed. The
        /// new mode may never stop it: a Toggle macro that was on would run its
        /// continuous steps for good. A Single Press that waited would be the
        /// first half of a Double Press, and a hold under way would count for
        /// Hold For.</summary>
        private void EndRunOfOldFireMode(MacroItem macro)
        {
            EndMacroRun(macro);
            StopLoopsOf(macro);
            ReleaseHeldTriggerEffects(macro);
            macro.ClearRunState();
        }

        /// <summary>Allocation-free membership test for a '|'-separated
        /// mask list (round four, R27). Equivalent to splitting on '|' with
        /// RemoveEmptyEntries and comparing Ordinal, without the per-call
        /// array and token allocations the poll path cannot afford.</summary>
        internal static bool PipeListContains(string list, string mask)
        {
            if (string.IsNullOrEmpty(list) || string.IsNullOrEmpty(mask)) return false;
            int start = 0;
            while (start < list.Length)
            {
                int sep = list.IndexOf('|', start);
                int end = sep < 0 ? list.Length : sep;
                if (end - start == mask.Length
                    && string.CompareOrdinal(list, start, mask, 0, mask.Length) == 0)
                    return true;
                if (sep < 0) break;
                start = sep + 1;
            }
            return false;
        }

        /// <summary>True when the set carries a shift activator for the
        /// mask, i.e. the slot OWNS that layer (#254 A-4).</summary>
        private static bool SlotDeclaresMask(MappingSet set, string mask)
        {
            var acts = set?.ShiftActivators;
            if (acts == null) return false;
            for (int i = 0; i < acts.Count; i++)
            {
                var a = acts[i];
                if (a == null) continue;
                if (string.Equals(a.LayerMask, mask, StringComparison.Ordinal)) return true;
                // A Cycle activator ENGAGES every mask in its ring while
                // carrying only the first as its own LayerMask (audit
                // 2026-07-25, C5). Without this the slot looked like it
                // did not own its own cycle stops, and the gate silently
                // dropped to the any-slot walk #254 exists to retire.
                // Allocation-free scan (round four, R27): this runs per
                // scoped macro per poll tick, and Split allocated an array
                // plus token strings at the loop rate.
                if (PipeListContains(a.CycleLayers, mask)) return true;
            }
            return false;
        }

        /// <summary>Ends an Until Next Press run when its trigger is pressed
        /// again or its layer closes (#561), and sends the up any press leg
        /// it left down owes, as every other end of a run does.</summary>
        private void EndRunOnNextPress(MacroItem macro)
        {
            ReleasePendingPresses(macro);
            macro.IsExecuting = false;
            macro.CurrentActionIndex = 0;
            macro.ComboResumeIndex = 0;
            ClearAxisYields(macro);
            StopLoopsOf(macro);
        }

        /// <summary>Shared DoublePress trigger evaluation (translator v17,
        /// Steam's Double_Press activator) for both slot evaluators. Fires
        /// exactly once, on a rising edge whose predecessor rising edge lay
        /// within <see cref="MacroItem.TriggerDoublePressMs"/>. Press,
        /// release, press is inherent in two rising edges (the trigger must
        /// drop between them). A single press only arms. A second press
        /// outside the window re-arms as a fresh first press, and the
        /// armed pair is consumed on fire so a triple press starts a new
        /// sequence instead of firing twice. The trigger reads active
        /// through the second press's hold, so UntilRelease action shapes
        /// stop on its release, Valve's "if held on the second press, it
        /// will remain pressed" semantics.</summary>
        private static bool EvaluateDoublePressTrigger(MacroItem macro, bool triggerActive, bool wasTriggerActive)
        {
            if (!triggerActive || wasTriggerActive) return false;
            var now = DateTime.UtcNow;
            var last = macro.TriggerLastPressUtc;
            if (last != DateTime.MinValue
                && (now - last).TotalMilliseconds <= macro.TriggerDoublePressMs)
            {
                macro.TriggerLastPressUtc = DateTime.MinValue;
                return true;
            }
            macro.TriggerLastPressUtc = now;
            return false;
        }

        /// <summary>Shared TriplePress trigger evaluation (#238) for both
        /// slot evaluators. Counts rising edges whose successive presses
        /// each land within <see cref="MacroItem.TriggerDoublePressMs"/> of
        /// the previous one; the THIRD chained edge fires and consumes the
        /// chain (six fast taps fire twice, never four times). A slower
        /// press re-arms as a fresh first press. Shares the DoublePress
        /// timestamp field: a macro has exactly one of the two modes, and
        /// the streak counter is what distinguishes the chains.</summary>
        private static bool EvaluateTriplePressTrigger(MacroItem macro, bool triggerActive, bool wasTriggerActive)
        {
            if (!triggerActive || wasTriggerActive) return false;
            var now = DateTime.UtcNow;
            var last = macro.TriggerLastPressUtc;
            bool chained = last != DateTime.MinValue
                && (now - last).TotalMilliseconds <= macro.TriggerDoublePressMs;
            macro.TriggerPressStreak = chained ? macro.TriggerPressStreak + 1 : 1;
            macro.TriggerLastPressUtc = now;
            if (macro.TriggerPressStreak >= 3)
            {
                macro.TriggerPressStreak = 0;
                macro.TriggerLastPressUtc = DateTime.MinValue;
                return true;
            }
            return false;
        }

        /// <summary>How far past the press window a deferred single may
        /// still fire. Live polling detects expiry within milliseconds
        /// (idle mode within ~50 ms); beyond this the arm predates an
        /// engine stop or process suspend and must not ghost-fire.</summary>
        private const int SinglePressStaleGraceMs = 250;

        /// <summary>Overrides only the SinglePress clock for deterministic tests.</summary>
        internal Func<DateTime> SinglePressUtcNow { get; set; }

        /// <summary>Shared SinglePress trigger evaluation (#238): the
        /// DEFERRED single. Chains rising edges through the shared press
        /// window exactly like TriplePress; a chain of exactly ONE press
        /// fires once when its window expires with no follow-up (held or
        /// released), and a chain of two or more fires nothing here and
        /// resets once quiet. Lets one button carry Single + Double +
        /// Triple macros without the single firing on the chains. With a Hold
        /// For macro on the same trigger and layer (#561), a press still down
        /// is not a single yet and one the hold has fired on never was, so the
        /// button carries Hold too.</summary>
        private bool EvaluateSinglePressTrigger(MacroItem macro, bool triggerActive, bool wasTriggerActive)
        {
            var now = SinglePressUtcNow?.Invoke() ?? DateTime.UtcNow;
            if (triggerActive && !wasTriggerActive)
            {
                bool chained = macro.TriggerLastPressUtc != DateTime.MinValue
                    && (now - macro.TriggerLastPressUtc).TotalMilliseconds <= macro.TriggerDoublePressMs;
                macro.TriggerPressStreak = chained ? macro.TriggerPressStreak + 1 : 1;
                macro.TriggerLastPressUtc = now;
                macro.HoldForBeside = FindHoldForBeside(macro);
                return false;
            }
            if (macro.TriggerLastPressUtc == DateTime.MinValue) return false;
            double elapsedMs = (now - macro.TriggerLastPressUtc).TotalMilliseconds;
            if (elapsedMs <= macro.TriggerDoublePressMs) return false;
            if (macro.TriggerPressStreak == 1)
            {
                var hold = macro.HoldForBeside;
                bool heldLong = hold != null && hold.TriggerHoldFired;
                if (hold != null && !heldLong && triggerActive) return false;
                macro.TriggerPressStreak = 0;
                macro.TriggerLastPressUtc = DateTime.MinValue;
                if (heldLong) return false;
                // Stale-fire guard: a live pipeline detects expiry within
                // a few ticks (idle mode within ~50 ms). A press whose
                // window expired long ago means the engine was stopped or
                // the process suspended mid-window; firing now would be a
                // ghost action with no input. Reset instead.
                return elapsedMs <= Math.Max(macro.TriggerDoublePressMs, hold?.TriggerHoldMs ?? 0) + SinglePressStaleGraceMs;
            }
            // Chain of 2+: reset without firing once the chain is quiet
            // (window expired) and the button is up, so a held third
            // press keeps its chain accounting intact.
            if (!triggerActive)
            {
                macro.TriggerPressStreak = 0;
                macro.TriggerLastPressUtc = DateTime.MinValue;
            }
            return false;
        }

        /// <summary>A deferred fire that found the button already up has no
        /// release left to clear what its sequence set (#561), so what it set
        /// ends with its pass. Its sequence ran as a tap. The same macro with
        /// the button still down holds until the release.</summary>
        private void ClearLatchesOfReleasedFire(MacroItem macro)
        {
            var actions = macro.Actions;
            for (int i = 0; i < actions.Count; i++)
            {
                var a = actions[i];
                if (a == null) continue;
                switch (a.Type)
                {
                    case MacroActionType.ToggleKey when a.LatchDirection == MacroLatchDirection.On:
                        a.KeyToggleLatched = false;
                        break;
                    case MacroActionType.ToggleMouseButton when a.LatchDirection == MacroLatchDirection.On:
                        a.MouseToggleLatched = false;
                        break;
                    case MacroActionType.ToggleVcButton when a.LatchDirection == MacroLatchDirection.On:
                        a.VcToggleLatched = false;
                        break;
                    case MacroActionType.AxisSetLatched:
                        ExecuteAxisLatchRelease(a);
                        break;
                }
            }
        }

        /// <summary>The Hold For macro a single press yields to, read once per
        /// press, or null.</summary>
        private MacroItem FindHoldForBeside(MacroItem macro)
        {
            var all = _evalMacros;
            if (all == null) return null;
            for (int i = 0; i < all.Length; i++)
            {
                var m = all[i];
                if (m != null && !ReferenceEquals(m, macro) && m.IsEnabled
                    && m.TriggerMode == MacroTriggerMode.HoldForMs
                    && m.PadIndex == macro.PadIndex
                    && string.Equals(m.LayerMask, macro.LayerMask, StringComparison.Ordinal)
                    && m.HasSameTrigger(macro))
                {
                    return m;
                }
            }
            return null;
        }

        /// <summary>Shared HoldForMs trigger evaluation (issue #9 wave 1b,
        /// B-8b) for both slot evaluators. Arms the per-macro hold timer on
        /// the rising edge, fires exactly once when the continuous hold
        /// crosses <see cref="MacroItem.TriggerHoldMs"/>, and re-arms on the
        /// next press. A tap shorter than the threshold never fires.</summary>
        private static bool EvaluateHoldForMsTrigger(MacroItem macro, bool triggerActive, bool wasTriggerActive)
        {
            if (triggerActive && !wasTriggerActive)
            {
                // Rising edge: arm a fresh hold window.
                macro.TriggerHoldStartUtc = DateTime.UtcNow;
                macro.TriggerHoldFired = false;
            }
            if (triggerActive && !macro.TriggerHoldFired
                && macro.TriggerHoldStartUtc != DateTime.MinValue
                && (DateTime.UtcNow - macro.TriggerHoldStartUtc).TotalMilliseconds >= macro.TriggerHoldMs)
            {
                macro.TriggerHoldFired = true;
                return true;
            }
            return false;
        }

        /// <summary>Shared On Short Press evaluation (#253): fires once at
        /// the FALLING edge, only when the hold stayed under
        /// <see cref="MacroItem.TriggerHoldMs"/>. Reuses the HoldForMs
        /// transients on the TriplePress precedent (a macro has exactly one
        /// mode, and both fields clear in every reset lane). A release with
        /// no armed timestamp (engine started mid-hold, or the reset lanes
        /// cleared it) never fires: the press's rising edge was never
        /// witnessed, so its duration is unknowable.</summary>
        private static bool EvaluateShortPressTrigger(MacroItem macro, bool triggerActive, bool wasTriggerActive, bool layerOpen, bool edgeObserved)
        {
            if (triggerActive && !wasTriggerActive)
            {
                // Rising edge: arm the window, exactly like HoldForMs, but
                // only when the previous sample was OBSERVED (audit
                // 2026-07-25, C14). On the first tick after engine start or
                // a profile load, WasTriggerActive is merely the field
                // default, so a button already held looked like a fresh
                // press and a long hold fired as a tap on release.
                if (!edgeObserved) return false;
                macro.TriggerHoldStartUtc = DateTime.UtcNow;
                macro.TriggerHoldFired = false;
                return false;
            }
            // A CLOSED shift layer forces triggerActive false upstream, so
            // the disengage looks identical to a physical release (audit
            // 2026-07-25, C15). Firing there would run the macro when the
            // user let go of the LAYER, not of the macro's own button. The
            // SinglePress arm carries the same guard for the same reason;
            // the pending window is dropped so re-engaging starts fresh.
            if (!layerOpen)
            {
                macro.TriggerHoldStartUtc = DateTime.MinValue;
                return false;
            }
            if (!triggerActive && wasTriggerActive
                && macro.TriggerHoldStartUtc != DateTime.MinValue
                && !macro.TriggerHoldFired)
            {
                double heldMs = (DateTime.UtcNow - macro.TriggerHoldStartUtc).TotalMilliseconds;
                macro.TriggerHoldStartUtc = DateTime.MinValue;
                if (heldMs < macro.TriggerHoldMs)
                {
                    macro.TriggerHoldFired = true;
                    return true;
                }
            }
            return false;
        }

        /// <summary>Applies an enabled macro's volatile Toggle latches for
        /// this frame (issue #9 wave 1b): latched ToggleVcButton targets OR
        /// into the combined Gamepad exactly like a ButtonPress write, and
        /// latched ToggleKey actions contribute their parsed keys to the
        /// frame's desired latched-key set (a restricted peer's macros never
        /// contribute, the same gate every keystroke emission has).</summary>
        private void ApplyMacroLatches(ref Gamepad gp, MacroItem macro)
        {
            var actions = macro.Actions;
            for (int i = 0; i < actions.Count; i++)
            {
                var a = actions[i];
                if (a == null) continue;
                if (a.Type == MacroActionType.ToggleVcButton)
                {
                    if (a.VcToggleLatched && LatchPhaseOn(macro, a))
                    {
                        gp.Buttons |= a.ButtonFlags;
                        _macroPassOutputButtons |= a.ButtonFlags; // R1 overlay
                    }
                }
                else if (a.Type == MacroActionType.ToggleKey)
                {
                    if (a.KeyToggleLatched && LatchPhaseOn(macro, a) && !_currentMacroSlotRestricted)
                    {
                        var codes = a.ParsedKeyCodes;
                        for (int k = 0; k < codes.Length; k++)
                            DesireLatchedKey((ushort)codes[k], LatchOutputCause(a, a.PulseWhileLatched));
                    }
                }
                else if (a.Type == MacroActionType.ToggleVcAxis || a.Type == MacroActionType.AxisSetLatched)
                {
                    // v18: a latched axis target re-writes its assert each
                    // frame, the AxisHold shape. #237 yield gate applies:
                    // the latch stays latched, only the write yields, and
                    // unlatching re-arms the yield for the next latch.
                    if (a.VcAxisToggleLatched && LatchPhaseOn(macro, a) && !AxisWriteYields(in _preMacroGp, a))
                        ApplyAxisHoldAction(ref gp, a);
                    if (!a.VcAxisToggleLatched)
                        _axisYielded.Remove(a);
                }
                else if (a.Type == MacroActionType.ToggleMouseButton)
                {
                    // LatchPhaseOn: PulseWhileLatched turbos the latched
                    // mouse button exactly like the key / VC latches. The
                    // OFF half drops the button from the desired set, so
                    // the reconcile releases and re-presses it (M3: this
                    // branch was the one latch that ignored the flag and
                    // held solid).
                    if (a.MouseToggleLatched && LatchPhaseOn(macro, a) && !_currentMacroSlotRestricted)
                        DesireLatchedMouseButton(a.MouseButton, LatchOutputCause(a, a.PulseWhileLatched));
                }
                else if (a.Type == MacroActionType.ToggleWheel)
                {
                    // v18: a latched wheel reproduces the held KbmScroll
                    // row's continuous scroll as rate-limited detents.
                    if (a.WheelToggleLatched && !_currentMacroSlotRestricted)
                    {
                        int interval = a.IntervalMs > 0 ? a.IntervalMs : 100;
                        if (ShouldFireOneShot(a, interval, ReadTurboPressure(macro, a)))
                        {
                            var runCause = _currentMacroCause;
                            _currentMacroCause = LatchOutputCause(a, readsPressure: true);
                            ExecuteMouseWheelTap(a);
                            _currentMacroCause = runCause;
                        }
                    }
                }
            }
        }

        /// <summary>The latch's contribution phase (v18): solid ON for a
        /// plain latch, the turbo square wave when
        /// <see cref="MacroAction.PulseWhileLatched"/> composes Steam's
        /// toggle + hold_repeats. Instance since #290: the pulse rate can
        /// follow a live pressure source.</summary>
        private bool LatchPhaseOn(MacroItem macro, MacroAction a)
            => !a.PulseWhileLatched || TickRepeatVcButtonPhase(a, ReadTurboPressure(macro, a));

        /// <summary>Mouse buttons the enabled macros' latched
        /// ToggleMouseButton actions want held down this frame (v18).
        /// Rebuilt every frame beside <see cref="_desiredLatchedKeys"/>;
        /// poll thread only.</summary>
        internal readonly HashSet<ViewModels.MacroMouseButton> _desiredLatchedMouseButtons = new();

        /// <summary>Mouse buttons this engine currently holds down via the
        /// reconcile (v18).</summary>
        internal readonly HashSet<ViewModels.MacroMouseButton> _latchedMouseButtonsDown = new();

        /// <summary>Sequential press legs whose Down has been sent for the
        /// current pass (M5): the KeyPress / MouseButtonPress one-shot
        /// latch, the CycleTapList CycleInjectionFired pattern. The old
        /// actionElapsed &lt; 1 convention swallowed the Down whenever a
        /// loaded frame arrived later than 1 ms after the action became
        /// current (a Delay leg in front made that the common case), while
        /// the Up at DurationMs still fired. Keyed by action reference.
        /// What went down stands on the action itself
        /// (<see cref="ViewModels.MacroAction.PressedKeys"/>,
        /// <see cref="ViewModels.MacroAction.PressedButton"/>), and nothing
        /// does where the slot may not press a key of this PC. Entries are
        /// removed on completion, on macro restart, on engine stop, and by
        /// <see cref="ReleasePressesNoRunEnds"/>. Poll thread only. Internal
        /// for the PadForge.Tests dispatch pins.</summary>
        internal readonly HashSet<ViewModels.MacroAction> _pressDownSent = new();

        /// <summary>Sends the up a press leg owes, then retires it. The up is
        /// for the keys or the button that went down, which an edit since may
        /// not name any more.
        ///
        /// <para>A press leg sends its down on the tick it becomes current and
        /// ends here when its duration elapses. So does every other end of a
        /// run, an engine stop among them: a macro cut short mid-press would
        /// leave the key or button down in the OS with nothing left to release
        /// it.</para>
        ///
        /// <para>The up only goes out when nothing else still wants that code
        /// down. Two macros can hold one key, each through a press or a toggle
        /// of its own, and the OS keeps a single logical state per key, so
        /// releasing at one macro's end would end the other's hold too. Ctrl
        /// goes up with the last of two shortcuts that overlap.</para>
        ///
        /// <para>It goes out on a slot that may press nothing too. A
        /// gamepad-only peer can join while the key is down, and nothing else
        /// would let it go. A step that pressed nothing has no keys and no
        /// button here, so a key that the person holds stays down.</para></summary>
        private void ReleasePendingPress(ViewModels.MacroAction action)
        {
            if (action == null || !_pressDownSent.Remove(action)) return;
            bool restricted = _currentMacroSlotRestricted;
            _currentMacroSlotRestricted = false;
            if (action.PressedButton is { } button)
            {
                if (!_latchedMouseButtonsDown.Contains(button)
                    && !AnyPendingPressWantsMouseButton(button))
                    SendMouseButtonInput(button, down: false);
            }
            else if (action.PressedKeys is { } codes)
            {
                for (int i = codes.Length - 1; i >= 0; i--)
                {
                    ushort vk = (ushort)codes[i];
                    if (!_latchedKeysDown.Contains(vk) && !AnyPendingPressWantsKey(vk))
                        SendKeyInput(vk, keyUp: true);
                }
            }
            _currentMacroSlotRestricted = restricted;
        }

        /// <summary>What a Fix Mouse Position or Limit Mouse Region step still
        /// does on a slot that may not move the pointer: it ends the hold that a
        /// macro of the same controller made before a gamepad-only peer joined,
        /// which nothing else would end.</summary>
        private static void LetPointerGo(MacroItem macro, ViewModels.MacroAction action)
        {
            if (CursorControlService.Active is not { } cursor) return;
            bool Ours(object holder) => holder is MacroItem m && m.PadIndex == macro.PadIndex;
            if (action.Type == MacroActionType.MouseFixPosition)
            {
                if (Ours(cursor.PinOwner)) cursor.EndPin();
            }
            else if (action.LatchDirection != ViewModels.MacroLatchDirection.On && Ours(cursor.ClampOwner))
                cursor.EndClamp();
        }

        private bool AnyPendingPressWantsKey(ushort vk)
        {
            foreach (var a in _pressDownSent)
            {
                var codes = a?.PressedKeys;
                if (codes == null) continue;
                for (int i = 0; i < codes.Length; i++)
                    if ((ushort)codes[i] == vk) return true;
            }
            return false;
        }

        private bool AnyPendingPressWantsMouseButton(ViewModels.MacroMouseButton button)
        {
            foreach (var a in _pressDownSent)
                if (a?.PressedButton == button) return true;
            return false;
        }

        /// <summary>Drains every owed up, for a macro or for all of them.</summary>
        private void ReleasePendingPresses(MacroItem macro)
        {
            if (_pressDownSent.Count == 0) return;
            if (macro?.Actions == null) return;
            for (int i = 0; i < macro.Actions.Count; i++)
                ReleasePendingPress(macro.Actions[i]);
        }

        // Scratch for the sweep below (no per-frame alloc).
        private readonly List<ViewModels.MacroAction> _pressSweepScratch = new();

        /// <summary>Sends the up of every press that no run will end. Turning
        /// a macro off ends its run on the UI thread. A macro, a controller, a
        /// profile or a step that was removed is not evaluated again, so none
        /// of those reaches the drains above. Asked at the start of a pass,
        /// and only while something is down.
        /// <paramref name="evaluated"/> is each slot's macros that the passes
        /// go on with: the idle pass goes on with the connection macros
        /// alone.</summary>
        private void ReleasePressesNoRunEnds(MacroItem[][] evaluated)
        {
            _pressSweepScratch.Clear();
            foreach (var action in _pressDownSent)
                if (!ARunIsOnThisPress(action, evaluated)) _pressSweepScratch.Add(action);
            for (int i = 0; i < _pressSweepScratch.Count; i++)
                ReleasePendingPress(_pressSweepScratch[i]);
            _pressSweepScratch.Clear();
        }

        /// <summary>Whether a press will get its up from its own run: the
        /// step still names what went down, if anything did, and it is the
        /// step that an enabled, running macro among
        /// <paramref name="evaluated"/> is on.</summary>
        private static bool ARunIsOnThisPress(ViewModels.MacroAction action, MacroItem[][] evaluated)
        {
            if (action == null) return false;
            bool namesWhatIsDown = (action.PressedKeys == null && action.PressedButton == null) || action.Type switch
            {
                ViewModels.MacroActionType.KeyPress =>
                    action.PressedKeys.AsSpan().SequenceEqual(action.ParsedKeyCodes),
                ViewModels.MacroActionType.MouseButtonPress => action.PressedButton == action.MouseButton,
                _ => false,
            };
            if (!namesWhatIsDown) return false;
            for (int slot = 0; slot < MaxPads; slot++)
            {
                var macros = evaluated[slot];
                if (macros == null) continue;
                for (int m = 0; m < macros.Length; m++)
                {
                    var macro = macros[m];
                    if (macro == null || !macro.IsEnabled || !macro.IsExecuting) continue;
                    int at = macro.CurrentActionIndex;
                    try
                    {
                        if (at < macro.Actions.Count && ReferenceEquals(macro.Actions[at], action)) return true;
                    }
                    catch (ArgumentOutOfRangeException)
                    {
                        // A step left the list between the two reads. The next
                        // pass sees the list as it is now.
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>Every looping sound a macro started and nothing has ended
        /// yet, with the slot it plays on and the Fire Mode the macro had. Poll
        /// thread, or with the pass held off.</summary>
        private readonly List<(int Slot, MacroItem Macro, string File, MacroTriggerMode Mode)> _soundLoops = new();

        /// <summary>Remembers a looping sound this macro starts, so that it
        /// ends with the macro. It keeps the Fire Mode the pass took, so a
        /// change made during the pass ends the loop too.</summary>
        private void NoteSoundLoop(MacroItem macro, string file)
        {
            if (string.IsNullOrWhiteSpace(file)) return; // the service plays nothing
            for (int i = 0; i < _soundLoops.Count; i++)
                if (ReferenceEquals(_soundLoops[i].Macro, macro) && _soundLoops[i].Slot == macro.PadIndex
                    && string.Equals(_soundLoops[i].File, file, StringComparison.OrdinalIgnoreCase)) return;
            _soundLoops.Add((macro.PadIndex, macro, file, macro.EngineTriggerMode ?? macro.TriggerMode));
        }

        /// <summary>Stops the looping sounds a macro started. One-shots play
        /// out.</summary>
        private void StopLoopsOf(MacroItem macro)
        {
            for (int i = _soundLoops.Count - 1; i >= 0; i--)
                if (ReferenceEquals(_soundLoops[i].Macro, macro)) StopLoopAt(i);
        }

        private void StopLoopAt(int index)
        {
            var loop = _soundLoops[index];
            _soundLoops.RemoveAt(index);
            SoundMacroService.StopLoopsForMacro(loop.Slot, loop.Macro, loop.File);
        }

        /// <summary>Stops every looping sound whose macro was turned off,
        /// removed or given another Fire Mode, or has no step left that loops
        /// it. Asked at the start of a pass, and only while a loop
        /// plays.</summary>
        private void StopLoopsNoMacroKeeps()
        {
            for (int i = _soundLoops.Count - 1; i >= 0; i--)
                if (!AMacroKeepsLoop(_soundLoops[i])) StopLoopAt(i);
        }

        private bool AMacroKeepsLoop((int Slot, MacroItem Macro, string File, MacroTriggerMode Mode) loop)
        {
            if (!loop.Macro.IsEnabled || loop.Macro.TriggerMode != loop.Mode) return false;
            bool onASlot = false;
            for (int slot = 0; slot < MaxPads && !onASlot; slot++)
                onASlot = MacroSnapshots[slot] is { } macros && Array.IndexOf(macros, loop.Macro) >= 0;
            if (!onASlot) return false;
            try
            {
                for (int i = 0; i < loop.Macro.Actions.Count; i++)
                {
                    var step = loop.Macro.Actions[i];
                    if (step != null && step.Type == MacroActionType.PlaySound && step.SoundLoop
                        && string.Equals(step.SoundFilePath, loop.File, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            catch (ArgumentOutOfRangeException)
            {
                return true; // a step left the list meanwhile, the next pass decides
            }
            return false;
        }

        /// <summary>Ends the looping sounds of a macro that has let go, as
        /// the Loop option says: a While Held or Turbo macro whose trigger is
        /// up, a Toggle that is off, an Always macro whose layer closed, and
        /// one that repeats until the release. A run that its release or the
        /// next press ends takes its sounds along. Parked at a Combo Break a
        /// macro has no run, so they end here, and it stays parked.</summary>
        private void StopLoopsAtRelease(MacroItem macro, MacroTriggerMode mode)
        {
            if (macro.IsExecuting && (macro.RepeatMode is MacroRepeatMode.UntilRelease or MacroRepeatMode.UntilNextPress
                    || mode is MacroTriggerMode.Toggle or MacroTriggerMode.Turbo)) return;
            if (mode is not (MacroTriggerMode.WhileHeld or MacroTriggerMode.Always
                    or MacroTriggerMode.Toggle or MacroTriggerMode.Turbo) && !WaitsForItsRelease(macro)) return;
            StopLoopsOf(macro);
        }

        /// <summary>Whether a macro that repeats until the release has one to
        /// wait for: it began with the trigger down, and it runs or is parked
        /// at a Combo Break.</summary>
        private static bool WaitsForItsRelease(MacroItem macro)
            => macro.RepeatMode == MacroRepeatMode.UntilRelease && !macro.RunReleasedFireToCompletion
                && (macro.IsExecuting || macro.ComboResumeIndex > 0);

        /// <summary>Stops the looping sounds that a held trigger or an open
        /// layer keeps, when the passes that would see it let go stop. One that
        /// the next press ends plays on, as one that nothing holds does. With
        /// <paramref name="idle"/> the macros that read a device's connection
        /// keep theirs, since the idle pass runs them.</summary>
        private void StopLoopsNoPassEnds(bool idle)
        {
            for (int i = _soundLoops.Count - 1; i >= 0; i--)
                if (EndsAtALetGo(_soundLoops[i].Macro) && !(idle && RunsInTheIdlePass(_soundLoops[i].Macro)))
                    StopLoopAt(i);
        }

        private static bool EndsAtALetGo(MacroItem macro) => macro.TriggerMode switch
        {
            MacroTriggerMode.Toggle => false,
            MacroTriggerMode.Turbo => true,
            // One that is on in every layer has nothing that lets go.
            MacroTriggerMode.Always when string.IsNullOrEmpty(macro.LayerMask) => false,
            MacroTriggerMode.WhileHeld or MacroTriggerMode.Always
                => !macro.IsExecuting || macro.RepeatMode != MacroRepeatMode.UntilNextPress,
            _ => WaitsForItsRelease(macro),
        };

        private bool RunsInTheIdlePass(MacroItem macro)
        {
            foreach (var macros in _connectionMacros)
                if (macros != null && Array.IndexOf(macros, macro) >= 0) return true;
            return false;
        }

        private readonly List<ViewModels.MacroMouseButton> _mouseLatchReleaseScratch = new();

        /// <summary>Mouse-button twin of <see cref="ReconcileLatchedKeys"/>
        /// (v18): one up per button that left the desired set and that no
        /// press holds, one down per button that entered it.</summary>
        private void ReconcileLatchedMouseButtons()
        {
            if (_latchedMouseButtonsDown.Count > 0)
            {
                _mouseLatchReleaseScratch.Clear();
                foreach (var b in _latchedMouseButtonsDown)
                    if (!_desiredLatchedMouseButtons.Contains(b))
                        _mouseLatchReleaseScratch.Add(b);
                for (int i = 0; i < _mouseLatchReleaseScratch.Count; i++)
                {
                    if (!AnyPendingPressWantsMouseButton(_mouseLatchReleaseScratch[i]))
                        SendMouseButtonInput(_mouseLatchReleaseScratch[i], down: false);
                    _latchedMouseButtonsDown.Remove(_mouseLatchReleaseScratch[i]);
                }
            }
            foreach (var b in _desiredLatchedMouseButtons)
            {
                if (_latchedMouseButtonsDown.Contains(b)) continue;
                var cause = _desiredMouseLatchCauses.TryGetValue(b, out var wanted) ? wanted : default;
                // A press the gate would hold is not taken as down, the key
                // reconcile's rule.
                if (!cause.IsOwn && ProgramInputGate.HoldsButtons())
                {
                    ProgramInputGate.NoteHeld(cause);
                    continue;
                }
                _latchedMouseButtonsDown.Add(b);
                var runCause = _currentMacroCause;
                _currentMacroCause = cause;
                SendMouseButtonInput(b, down: true);
                _currentMacroCause = runCause;
            }
        }

        /// <summary>The cause of what a slot macro's trigger reads on this
        /// pass (#600): its slot's (SlotMacroCauses), a program's when its
        /// Custom Expression reads a script value a program set or a program
        /// device's connection, and still the program's once that program or
        /// its device's row is gone while the trigger its leaving set stays
        /// active, and that of any run or latch of the slot a program marked
        /// (<paramref name="chainCause"/>), since one macro's output can
        /// start another.</summary>
        private OutputCause MacroTriggerCause(MacroItem macro, MacroTriggerMode mode, OutputCause chainCause)
        {
            int slot = macro.PadIndex;
            var cause = (uint)slot < (uint)SlotMacroCauses.Length ? SlotMacroCauses[slot] : default;
            cause = cause.And(chainCause);
            if (mode == MacroTriggerMode.CustomExpression && macro.TriggerExpressionVariables is { } vars)
            {
                for (int i = 0; i < vars.Count; i++)
                {
                    var v = vars[i];
                    bool fed = false;
                    var fedBy = default(OutputCause);
                    if (v?.Source == MacroTriggerSource.ScriptValue)
                    {
                        int setter = ScriptValues.SetterOf(v.ScriptValue);
                        fed = setter > 0;
                        fedBy = OutputCause.Program(setter);
                    }
                    // A program's device that comes and goes is the
                    // program's, online or not.
                    else if (v?.Source == MacroTriggerSource.DeviceConnection)
                    {
                        var program = ProgramDeviceOf(v.DeviceGuid);
                        fed = program != null;
                        if (fed) fedBy = OutputCause.Program(program.OwnerSession);
                    }
                    else continue;

                    if (fed)
                    {
                        v.ProgramFed = true;
                        v.ProgramFedCause = fedBy;
                        cause = cause.And(fedBy);
                    }
                    else if (v.ProgramFed)
                    {
                        // The value's program ended, or the device's row went
                        // with it: the read fell to 0 with no program left to
                        // name. The trigger that fall set is the program's
                        // until it comes to rest.
                        if (macro.WasTriggerActive) cause = cause.And(v.ProgramFedCause);
                        else v.ProgramFed = false;
                    }
                }
            }
            return cause;
        }

        /// <summary>The program device a row holds, online or not, or null
        /// for a device of the person's own or PadForge's.</summary>
        private static ProgramDevice ProgramDeviceOf(Guid device)
        {
            if (device == Guid.Empty) return null;
            var devices = SettingsManager.UserDevices;
            if (devices == null) return null;
            lock (devices.SyncRoot)
            {
                foreach (var ud in devices.Items)
                    if (ud != null && ud.InstanceGuid == device)
                        return ud.Device is ProgramDevice { PadForgeOwn: false } program ? program : null;
            }
            return null;
        }

        /// <summary>The cause a slot's runs and latches a program marked lend
        /// every macro of the slot on this pass, own when none is
        /// marked.</summary>
        private static OutputCause MacroChainCause(MacroItem[] macros)
        {
            var cause = OutputCause.Own;
            foreach (var macro in macros)
            {
                if (macro == null) continue;
                if (macro.IsExecuting && !macro.RunCause.IsOwn) cause = cause.And(macro.RunCause);
                var actions = macro.Actions;
                for (int i = 0; i < actions.Count; i++)
                {
                    var a = actions[i];
                    if (a == null || a.LatchCause.IsOwn) continue;
                    if (a.KeyToggleLatched || a.MouseToggleLatched || a.VcToggleLatched
                        || a.VcAxisToggleLatched || a.WheelToggleLatched)
                        cause = cause.And(a.LatchCause);
                }
            }
            return cause;
        }

        /// <summary>Evaluates a macro's <see cref="MacroTriggerMode.CustomExpression"/>
        /// trigger against the slot's combined virtual controller output
        /// (XInput-shaped <see cref="Gamepad"/>). Builds
        /// the variable values, runs the cached compiled formula, and reports
        /// "trigger active" as result ≥ 0.5. Returns false on any malformed input
        /// so the macro stays dormant rather than misfiring.</summary>
        // Polling-thread-local List<float> for custom-expression macro
        // triggers. Called per macro per cycle; pool removes the per-call
        // alloc. List<T> (not float[]) so its Count tracks populated length
        // for the IList<float> Evaluate overload.
        [System.ThreadStatic] private static List<float> _macroExprSourcesBuf;

        private bool EvaluateCustomExpressionTrigger(MacroItem macro, in Gamepad gp)
        {
            var compiled = macro.TriggerExpressionCompiled;
            if (compiled == null || !compiled.IsValid) return false;
            var vars = macro.TriggerExpressionVariables;
            int n = vars?.Count ?? 0;
            if (!ConnectionsKnown(vars, n)) return false;
            var sources = _macroExprSourcesBuf ??= new List<float>(8);
            sources.Clear();
            for (int i = 0; i < n; i++)
                sources.Add(ReadExpressionVariable(vars[i], in gp, macro.PadIndex));
            float result = compiled.Evaluate(sources);
            return result >= 0.5f;
        }

        /// <summary>Same as <see cref="EvaluateCustomExpressionTrigger"/> but for
        /// the Extended (custom controller) path. OutputController-bound
        /// variables read the slot's combined RawHidState through
        /// <see cref="ReadOutputChannelRaw"/>.</summary>
        private bool EvaluateCustomExpressionTriggerExtended(MacroItem macro, in RawHidState raw)
        {
            var compiled = macro.TriggerExpressionCompiled;
            if (compiled == null || !compiled.IsValid) return false;
            var vars = macro.TriggerExpressionVariables;
            int n = vars?.Count ?? 0;
            if (!ConnectionsKnown(vars, n)) return false;
            var sources = _macroExprSourcesBuf ??= new List<float>(8);
            sources.Clear();
            for (int i = 0; i < n; i++)
                sources.Add(ReadExpressionVariableRaw(vars[i], in raw, macro.PadIndex));
            float result = compiled.Evaluate(sources);
            return result >= 0.5f;
        }

        /// <summary>Whether a macro is on and its Custom Expression trigger
        /// reads a device's connection (#600 item 43).</summary>
        internal static bool ReadsAConnection(MacroItem macro)
        {
            if (macro == null || !macro.IsEnabled || macro.TriggerMode != MacroTriggerMode.CustomExpression) return false;
            var vars = macro.TriggerExpressionVariables;
            if (vars == null) return false;
            for (int i = 0; i < vars.Count; i++)
                if (vars[i]?.Source == MacroTriggerSource.DeviceConnection && vars[i].IsBound) return true;
            return false;
        }

        // The idle pass's list of one slot's connection macros, and each
        // slot's array of them. The pass builds the list anew each time, for a
        // macro turned on or off changes it without a new snapshot array. The
        // array is kept while it holds the same macros, so the pass allocates
        // only when they change.
        private readonly List<MacroItem> _connectionMacroScratch = new();
        private readonly MacroItem[][] _connectionMacros = new MacroItem[MaxPads][];

        /// <summary>Slot <paramref name="slot"/>'s connection macros as an
        /// array: the one kept when it holds the scratch list's macros in
        /// order, else a new one.</summary>
        private MacroItem[] ConnectionMacrosOf(int slot)
        {
            var kept = _connectionMacros[slot];
            if (kept != null && kept.Length == _connectionMacroScratch.Count)
            {
                bool same = true;
                for (int m = 0; m < kept.Length && same; m++) same = ReferenceEquals(kept[m], _connectionMacroScratch[m]);
                if (same) return kept;
            }
            return _connectionMacros[slot] = _connectionMacroScratch.ToArray();
        }

        /// <summary>The idle pass's macros (#600 item 43). An engine idles
        /// once no controller has a connected device, and the idle pass
        /// evaluates the global macros alone, so a slot macro whose trigger
        /// reads a device's connection, most often made for the moment the
        /// last device drops, is evaluated here too, against the slot's last
        /// state. The engine stays idle, as Home and the state say.
        /// The idle pass lets latched keys go after it, and leaves a press
        /// that one of these macros is on to its run.</summary>
        internal void EvaluateConnectionMacros()
        {
            // A pass of its own, which runs no menu: a cell's stamp from the
            // last active pass is not current here, so a macro a held cell
            // named gets its release.
            MacroPassTick++;
            PassTicks = Stopwatch.Frequency / IdlePassesPerSecond;
            if (_soundLoops.Count > 0) StopLoopsNoMacroKeeps();
            BeginLatchWants();
            for (int i = 0; i < MaxPads; i++)
            {
                var macros = MacroSnapshots[i];
                if (!ReferenceEquals(macros, _macrosSeen[i])) EndHoldsOfMacrosGone(i, macros);
                _connectionMacroScratch.Clear();
                if (macros != null)
                    foreach (var macro in macros)
                        // One that was turned off comes along once, for the end
                        // of its run (TakeFireModes).
                        if (ReadsAConnection(macro) || macro is { IsEnabled: false, EngineTriggerMode: not null })
                            _connectionMacroScratch.Add(macro);
                // A slot with none keeps no array, which would hold macros
                // the person has deleted (the C20 rule below).
                if (_connectionMacroScratch.Count == 0)
                {
                    _connectionMacros[i] = null;
                    continue;
                }
                var only = ConnectionMacrosOf(i);
                _currentMacroSlotRestricted = IsSlotRestricted(i) || AnyMacroTriggerRestricted(only);
                try
                {
                    if (SlotRawHidSurface[i])
                        EvaluateSlotMacrosExtended(ref CombinedRawHidStates[i], only);
                    else
                        EvaluateSlotMacros(ref CombinedOutputStates[i], only, ref CombinedPressureStates[i]);
                }
                catch (Exception ex)
                {
                    RaiseSlotError(i, $"Macro error on pad {i}", ex);
                }
            }
            _currentMacroSlotRestricted = false;
            _evalMacros = null;
            // An engine that idles behind another program rests there as well.
            RestMacroHolds(SuspendWhenBackground && !HostIsForeground);
        }

        /// <summary>Whether an enabled macro has a step that can turn a
        /// virtual controller on: Turn Virtual Controllers On or Off, or a
        /// switch to another profile, whose controllers may be on. Only Show
        /// or Hide the Window cannot.</summary>
        internal static bool CanTurnAControllerOn(MacroItem macro)
        {
            if (macro == null || !macro.IsEnabled) return false;
            for (int i = 0; i < macro.Actions.Count; i++)
                if (macro.Actions[i] is { Type: MacroActionType.ProfileShortcut } step
                    && step.ProfileShortcutMode != SwitchProfileMode.ToggleWindow)
                    return true;
            return false;
        }

        /// <summary>Whether a macro of any slot can (<see cref="CanTurnAControllerOn"/>).</summary>
        internal static bool AnyMacroCanTurnAControllerOn(MacroItem[][] slots)
        {
            foreach (var macros in slots)
            {
                if (macros == null) continue;
                foreach (var macro in macros)
                    if (CanTurnAControllerOn(macro)) return true;
            }
            return false;
        }

        /// <summary>Whether a device PadForge knows is connected now (#600
        /// item 43): its row is online.</summary>
        internal bool DeviceConnected(Guid device)
        {
            if (device == Guid.Empty) return false;
            var ud = FindFirstDeviceByInstanceGuid(device);
            return ud != null && ud.IsOnline;
        }

        /// <summary>Whether the connections an expression reads are known
        /// (#600 item 43). Until this run's first enumeration has finished,
        /// every row reads offline, so an expression that reads a device's
        /// connection holds still: <c>!a</c> does not fire at every engine
        /// start.</summary>
        private bool ConnectionsKnown(IList<MacroExpressionVariable> vars, int n)
        {
            for (int i = 0; i < n; i++)
                if (vars[i]?.Source == MacroTriggerSource.DeviceConnection)
                    return DevicesEnumeratedSince >= 0;
            return true;
        }

        /// <summary>Reads one <see cref="MacroExpressionVariable"/>'s current value
        /// against the slot's combined <see cref="Gamepad"/>. Buttons → 0/1,
        /// triggers → 0..1, sticks → 0..1 (0.5 = rest), POVs → 1 when the live POV
        /// is in the same 45° sector as the stored direction.</summary>
        private float ReadExpressionVariable(MacroExpressionVariable v, in Gamepad gp, int slotIndex)
        {
            if (v == null || !v.IsBound) return 0f;

            if (v.Source == MacroTriggerSource.OutputController)
                return ReadOutputChannel(v.OutputChannel, in gp);

            // A game's telemetry in its own units (#531). The row publishes
            // it on its Step 2 read, earlier in this pass, and no slot needs
            // the row assigned.
            if (v.Source == MacroTriggerSource.GameTelemetry)
                return Telemetry.GameTelemetryRuntime.Read(v.TelemetryChannel, v.TelemetryVariable);

            // A value a program set by name (#600), 0 until it is set and
            // after the program is gone.
            if (v.Source == MacroTriggerSource.ScriptValue)
                return ScriptValues.Read(v.ScriptValue);

            // Whether the chosen device is connected (#600 item 43), on any
            // slot or none.
            if (v.Source == MacroTriggerSource.DeviceConnection)
                return DeviceConnected(v.DeviceGuid) ? 1f : 0f;

            var ud = FindSlotDeviceByInstanceGuid(v.DeviceGuid, slotIndex);
            if (ud == null || !ud.IsOnline || ud.InputState == null) return 0f;

            if (v.RawButton >= 0)
            {
                var btns = ud.InputState.Buttons;
                return (btns != null && v.RawButton < btns.Length && btns[v.RawButton]) ? 1f : 0f;
            }
            if (!string.IsNullOrEmpty(v.Pov))
            {
                if (!MacroItem.ParsePovTrigger(v.Pov, out int idx, out int targetCd)) return 0f;
                var povs = ud.InputState.Povs;
                if (povs == null || idx < 0 || idx >= povs.Length || povs[idx] < 0) return 0f;
                // Held frame (#392): the variable recorder stores the
                // grip-rotated angle, so the live read rotates the same way.
                int held = PadForge.Engine.Common.Mapping.SourceCoercion.GripPov(
                    ud.InstanceGuidString, slotIndex, povs[idx]);
                int diff = Math.Abs(held - targetCd);
                if (diff > 18000) diff = 36000 - diff;
                return diff <= 2250 ? 1f : 0f;
            }
            if (v.AxisTarget != MacroAxisTarget.None)
            {
                int axisIndex = AxisTargetToDeviceIndex(v.AxisTarget);
                var axes = ud.InputState.Axis;
                if (axes == null || axisIndex < 0 || axisIndex >= axes.Length) return 0f;
                // Axis is unsigned 0..65535 (32768 = rest); see
                // ReadAxisFromDevice's banner. Adding 32768 again shifted the
                // documented "sticks -> 0..1, 0.5 = rest" contract to
                // 0.5..1.5 with rest at 1.0 (round 34).
                return axes[axisIndex] / 65535f;
            }
            return 0f;
        }

        /// <summary>Same as <see cref="ReadExpressionVariable"/>, reading the
        /// Extended slot's combined RawHidState instead of the Xbox-shape
        /// Gamepad.</summary>
        private float ReadExpressionVariableRaw(MacroExpressionVariable v, in RawHidState raw, int slotIndex)
        {
            if (v == null || !v.IsBound) return 0f;
            if (v.Source == MacroTriggerSource.OutputController)
                return ReadOutputChannelRaw(v.OutputChannel, in raw);
            // The gamepad lane's telemetry read, the same on every lane (#531).
            if (v.Source == MacroTriggerSource.GameTelemetry)
                return Telemetry.GameTelemetryRuntime.Read(v.TelemetryChannel, v.TelemetryVariable);
            // A program's value, the same on every lane (#600).
            if (v.Source == MacroTriggerSource.ScriptValue)
                return ScriptValues.Read(v.ScriptValue);
            // A device's connection, the same on every lane (#600 item 43).
            if (v.Source == MacroTriggerSource.DeviceConnection)
                return DeviceConnected(v.DeviceGuid) ? 1f : 0f;

            var ud = FindSlotDeviceByInstanceGuid(v.DeviceGuid, slotIndex);
            if (ud == null || !ud.IsOnline || ud.InputState == null) return 0f;

            if (v.RawButton >= 0)
            {
                var btns = ud.InputState.Buttons;
                return (btns != null && v.RawButton < btns.Length && btns[v.RawButton]) ? 1f : 0f;
            }
            if (!string.IsNullOrEmpty(v.Pov))
            {
                if (!MacroItem.ParsePovTrigger(v.Pov, out int idx, out int targetCd)) return 0f;
                var povs = ud.InputState.Povs;
                if (povs == null || idx < 0 || idx >= povs.Length || povs[idx] < 0) return 0f;
                // Held frame (#392): the variable recorder stores the
                // grip-rotated angle, so the live read rotates the same way.
                int held = PadForge.Engine.Common.Mapping.SourceCoercion.GripPov(
                    ud.InstanceGuidString, slotIndex, povs[idx]);
                int diff = Math.Abs(held - targetCd);
                if (diff > 18000) diff = 36000 - diff;
                return diff <= 2250 ? 1f : 0f;
            }
            if (v.AxisTarget != MacroAxisTarget.None)
            {
                int axisIndex = AxisTargetToDeviceIndex(v.AxisTarget);
                var axes = ud.InputState.Axis;
                if (axes == null || axisIndex < 0 || axisIndex >= axes.Length) return 0f;
                // CustomInputState.Axis is UNSIGNED 0..65535 with 32768 at rest
                // (CustomInputState.cs:8,48). Adding 32768 again mapped the real
                // range onto 0.5..1.5, so a resting stick read 1.0 and any
                // ">= 0.5" custom-expression formula was true with nothing
                // touched. Round 34 fixed the Gamepad twin fourteen lines above
                // and left this one. Same shape, same fix.
                return axes[axisIndex] / 65535f;
            }
            return 0f;
        }

        /// <summary>Reads one virtual controller output channel as a normalized 0..1 float.
        /// Buttons → 0 or 1, triggers → 0..1, sticks → 0..1 with 0.5 = rest
        /// (sign preserved by the off-center reading).</summary>
        private static float ReadOutputChannel(MacroOutputChannel ch, in Gamepad gp)
        {
            switch (ch)
            {
                case MacroOutputChannel.A:         return (gp.Buttons & Gamepad.A) != 0 ? 1f : 0f;
                case MacroOutputChannel.B:         return (gp.Buttons & Gamepad.B) != 0 ? 1f : 0f;
                case MacroOutputChannel.X:         return (gp.Buttons & Gamepad.X) != 0 ? 1f : 0f;
                case MacroOutputChannel.Y:         return (gp.Buttons & Gamepad.Y) != 0 ? 1f : 0f;
                case MacroOutputChannel.LB:        return (gp.Buttons & Gamepad.LEFT_SHOULDER) != 0 ? 1f : 0f;
                case MacroOutputChannel.RB:        return (gp.Buttons & Gamepad.RIGHT_SHOULDER) != 0 ? 1f : 0f;
                case MacroOutputChannel.LS:        return (gp.Buttons & Gamepad.LEFT_THUMB) != 0 ? 1f : 0f;
                case MacroOutputChannel.RS:        return (gp.Buttons & Gamepad.RIGHT_THUMB) != 0 ? 1f : 0f;
                case MacroOutputChannel.Back:      return (gp.Buttons & Gamepad.BACK) != 0 ? 1f : 0f;
                case MacroOutputChannel.Start:     return (gp.Buttons & Gamepad.START) != 0 ? 1f : 0f;
                case MacroOutputChannel.Guide:     return (gp.Buttons & Gamepad.GUIDE) != 0 ? 1f : 0f;
                case MacroOutputChannel.DpadUp:    return (gp.Buttons & Gamepad.DPAD_UP) != 0 ? 1f : 0f;
                case MacroOutputChannel.DpadDown:  return (gp.Buttons & Gamepad.DPAD_DOWN) != 0 ? 1f : 0f;
                case MacroOutputChannel.DpadLeft:  return (gp.Buttons & Gamepad.DPAD_LEFT) != 0 ? 1f : 0f;
                case MacroOutputChannel.DpadRight: return (gp.Buttons & Gamepad.DPAD_RIGHT) != 0 ? 1f : 0f;
                case MacroOutputChannel.LT:        return gp.LeftTrigger / 65535f;
                case MacroOutputChannel.RT:        return gp.RightTrigger / 65535f;
                case MacroOutputChannel.LX:        return (gp.ThumbLX + 32768f) / 65535f;
                case MacroOutputChannel.LY:        return (gp.ThumbLY + 32768f) / 65535f;
                case MacroOutputChannel.RX:        return (gp.ThumbRX + 32768f) / 65535f;
                case MacroOutputChannel.RY:        return (gp.ThumbRY + 32768f) / 65535f;
                default: return 0f;
            }
        }

        /// <summary>Raw-surface twin of <see cref="ReadOutputChannel"/>: one
        /// output channel off the Extended slot's combined RawHidState,
        /// normalized the same way (buttons 0 or 1, triggers 0..1, sticks
        /// 0..1 with 0.5 at rest).
        ///
        /// <para>The arm this replaced returned a flat zero for every
        /// channel, on the grounds that an Extended slot has no Xbox-shape
        /// combined state. The raw state IS that slot's combined output, as
        /// EvaluateSlotMacrosExtended's own banner says, and the editor
        /// offers these channels on Extended slots. So every formula
        /// variable bound to one read zero forever and the condition it
        /// belonged to could not come true.</para>
        ///
        /// <para>The button arms read raw index N-1 for the channel the
        /// picker prints as Button N, the same numbering
        /// MacroOutputChannelNames uses. Axis arms go through the
        /// layout-aware index map, because a layout that is not two sticks
        /// and two triggers puts them elsewhere. The D-pad reads the first
        /// POV hat, where an Extended layout carries it, with the 45 degree
        /// window that makes a diagonal assert both directions exactly as
        /// the Xbox twin's two D-pad bits do.</para></summary>
        private static float ReadOutputChannelRaw(MacroOutputChannel ch, in RawHidState raw)
        {
            switch (ch)
            {
                case MacroOutputChannel.A:     return RawButtonValue(in raw, 0);
                case MacroOutputChannel.B:     return RawButtonValue(in raw, 1);
                case MacroOutputChannel.X:     return RawButtonValue(in raw, 2);
                case MacroOutputChannel.Y:     return RawButtonValue(in raw, 3);
                case MacroOutputChannel.LB:    return RawButtonValue(in raw, 4);
                case MacroOutputChannel.RB:    return RawButtonValue(in raw, 5);
                case MacroOutputChannel.Back:  return RawButtonValue(in raw, 6);
                case MacroOutputChannel.Start: return RawButtonValue(in raw, 7);
                case MacroOutputChannel.LS:    return RawButtonValue(in raw, 8);
                case MacroOutputChannel.RS:    return RawButtonValue(in raw, 9);
                case MacroOutputChannel.Guide: return RawButtonValue(in raw, 10);
                case MacroOutputChannel.DpadUp:    return RawPovValue(in raw, 0);
                case MacroOutputChannel.DpadRight: return RawPovValue(in raw, 9000);
                case MacroOutputChannel.DpadDown:  return RawPovValue(in raw, 18000);
                case MacroOutputChannel.DpadLeft:  return RawPovValue(in raw, 27000);
                case MacroOutputChannel.LT: return ReadAxisAsVolumeRaw(in raw, MacroAxisTarget.LeftTrigger);
                case MacroOutputChannel.RT: return ReadAxisAsVolumeRaw(in raw, MacroAxisTarget.RightTrigger);
                case MacroOutputChannel.LX: return ReadAxisAsVolumeRaw(in raw, MacroAxisTarget.LeftStickX);
                case MacroOutputChannel.LY: return ReadAxisAsVolumeRaw(in raw, MacroAxisTarget.LeftStickY);
                case MacroOutputChannel.RX: return ReadAxisAsVolumeRaw(in raw, MacroAxisTarget.RightStickX);
                case MacroOutputChannel.RY: return ReadAxisAsVolumeRaw(in raw, MacroAxisTarget.RightStickY);
                default: return 0f;
            }
        }

        private static float RawButtonValue(in RawHidState raw, int index)
            => raw.IsButtonPressed(index) ? 1f : 0f;

        /// <summary>One D-pad direction off the first POV hat. The window is
        /// 45 degrees each way, so a diagonal answers for both of its
        /// directions, matching the two D-pad bits an Xbox-shape diagonal
        /// sets.</summary>
        private static float RawPovValue(in RawHidState raw, int targetCd)
            => HatValue(raw.Povs, 0, targetCd);

        /// <summary><see cref="RawPovValue"/> for any of the hats.</summary>
        internal static float HatValue(int[] hats, int index, int targetCd)
        {
            if (hats == null || (uint)index >= (uint)hats.Length) return 0f;
            int held = hats[index];
            if (held < 0) return 0f;
            int diff = Math.Abs(held - targetCd);
            if (diff > 18000) diff = 36000 - diff;
            return diff <= 4500 ? 1f : 0f;
        }

        /// <summary>Maps a <see cref="MacroAxisTarget"/> to a raw-device axis
        /// index using the standard SDL gamepad layout (X/Y/Z = LX/LY/LT,
        /// rotZ/rotZ' approximated by rotX/rotY for RX/RY/RT).</summary>
        internal static int AxisTargetToDeviceIndex(MacroAxisTarget t) => t switch
        {
            MacroAxisTarget.LeftStickX  => 0,
            MacroAxisTarget.LeftStickY  => 1,
            MacroAxisTarget.LeftTrigger => 2,
            MacroAxisTarget.RightStickX => 3,
            MacroAxisTarget.RightStickY => 4,
            MacroAxisTarget.RightTrigger=> 5,
            _ => -1
        };

        /// <summary>Resolves an online device by GUID only when it is assigned to
        /// <paramref name="slotIndex"/>. A macro must fire from its own virtual
        /// controller's devices, never from a device on another VC. Without this a
        /// macro copied to a slot that does not have its trigger device would still
        /// fire from that foreign device (#112).</summary>
        private Engine.Data.UserDevice FindSlotDeviceByInstanceGuid(Guid instanceGuid, int slotIndex)
        {
            if (instanceGuid == Guid.Empty) return null;
            if (SettingsManager.FindSettingByInstanceGuidAndSlot(instanceGuid, slotIndex) == null) return null;
            return FindFirstDeviceByInstanceGuid(instanceGuid);
        }

        // ── Device-free trigger entries (#9 B-9) ──
        //
        // A TriggerInputEntry with Guid.Empty means "the device on the
        // macro's slot", the macro-side mirror of the mapping engine's
        // empty MappingSource.DeviceGuid contract (the Workshop translator
        // emits it on every binding). Where a mapping row evaluates against
        // every device feeding the slot and max/OR-combines, a device-free
        // entry is satisfied when ANY online device on the macro's slot
        // satisfies it. A slot with no online devices satisfies nothing,
        // matching the offline-concrete-device behavior.
        //
        // The slot's devices are resolved once per evaluator call into
        // scratch arrays (poll thread only, no steady-state allocation).
        // The guid snapshot happens under the UserSettings lock and the
        // device resolution OUTSIDE it: FindFirstDeviceByInstanceGuid
        // takes UserDevices.SyncRoot, and the lock order is UserDevices
        // before UserSettings, never nested the other way.

        private Guid[] _slotTriggerGuidScratch = new Guid[8];
        private int _slotTriggerGuidCount;
        private Engine.Data.UserDevice[] _slotTriggerDeviceScratch = new Engine.Data.UserDevice[8];
        private int _slotTriggerDeviceCount;
        private int _slotTriggerDeviceSlot = -1;

        /// <summary>The slot's online Web Menus phones (#471), kept beside the
        /// devices that answer. A phone reads a device-free menu cell trigger
        /// only when no device on the slot answers, the mapping side's rule
        /// (InputManager.PhoneStandsIn).</summary>
        private Engine.Data.UserDevice[] _slotTriggerPhoneScratch = new Engine.Data.UserDevice[2];
        private int _slotTriggerPhoneCount;

        /// <summary>Fills the scratch with the slot's online devices on
        /// first need per evaluator call (the evaluators reset
        /// <see cref="_slotTriggerDeviceSlot"/> on entry) and returns the
        /// count. Repeat calls for the same slot re-serve the fill.</summary>
        private int EnsureSlotTriggerDevices(int slotIndex)
        {
            if (_slotTriggerDeviceSlot == slotIndex) return _slotTriggerDeviceCount;
            _slotTriggerDeviceSlot = slotIndex;
            _slotTriggerGuidCount = 0;
            _slotTriggerDeviceCount = 0;
            _slotTriggerPhoneCount = 0;

            var settings = SettingsManager.UserSettings;
            if (settings == null) return 0;
            lock (settings.SyncRoot)
            {
                foreach (var us in settings.Items)
                {
                    if (us.MapTo != slotIndex) continue;
                    if (_slotTriggerGuidCount == _slotTriggerGuidScratch.Length)
                        Array.Resize(ref _slotTriggerGuidScratch, _slotTriggerGuidScratch.Length * 2);
                    _slotTriggerGuidScratch[_slotTriggerGuidCount++] = us.InstanceGuid;
                }
            }

            for (int i = 0; i < _slotTriggerGuidCount; i++)
            {
                var ud = FindFirstDeviceByInstanceGuid(_slotTriggerGuidScratch[i]);
                if (ud == null || !ud.IsOnline || ud.InputState == null) continue;
                // (#431) Device-free entries mean whichever controller is on
                // the slot. Rows that never answer that wildcard stay out of
                // the scratch. Named entries never come through here.
                if (!InputDeviceType.AnswersAnyDeviceSources(ud.CapType))
                {
                    if (ud.CapType == InputDeviceType.WebMenus)
                    {
                        if (_slotTriggerPhoneCount == _slotTriggerPhoneScratch.Length)
                            Array.Resize(ref _slotTriggerPhoneScratch, _slotTriggerPhoneScratch.Length * 2);
                        _slotTriggerPhoneScratch[_slotTriggerPhoneCount++] = ud;
                    }
                    continue;
                }
                if (_slotTriggerDeviceCount == _slotTriggerDeviceScratch.Length)
                    Array.Resize(ref _slotTriggerDeviceScratch, _slotTriggerDeviceScratch.Length * 2);
                _slotTriggerDeviceScratch[_slotTriggerDeviceCount++] = ud;
            }
            return _slotTriggerDeviceCount;
        }

        /// <summary>Per-device axis trigger entry test, extracted from the
        /// Gamepad-path inline loop so the device-free resolution can run
        /// the SAME math against each slot device. Semantics unchanged:
        /// the entry's Invert / HalfAxis / Bidirectional / DeadZone flags
        /// applied uniformly to any axis index, exactly as before.</summary>
        private static bool TriggerAxisEntryActive(Engine.Data.UserDevice ud, MacroItem.TriggerInputEntry e)
        {
            if (ud == null || !ud.IsOnline || !TryReadAxis(ud, e.AxisIndex, out int value)) return false;

            return TriggerAxisValueActive(value, e);
        }

        /// <summary>The entry's test of an axis that stands at
        /// <paramref name="av"/>.</summary>
        private static bool TriggerAxisValueActive(int av, MacroItem.TriggerInputEntry e)
        {
            double thresh = Math.Max(e.DeadZone, 1) / 100.0;
            if (e.HalfAxis)
            {
                if (e.Bidirectional)
                {
                    // Either side of center past deadzone counts:
                    // |av − 32768| > 32767 * thresh. Invert is
                    // irrelevant here (mirroring around center
                    // covers both directions already).
                    int delta = av - 32768;
                    if (delta < 0) delta = -delta;
                    return delta > (int)(32767 * thresh);
                }
                if (e.Invert)
                    return av < (int)(32767 * (1.0 - thresh));
                return av > (int)(32768 + 32767 * thresh);
            }
            int hi = (int)(thresh * 65535);
            if (e.Invert)
                return av < 65535 - hi;
            return av > hi;
        }

        /// <summary>A device-free entry of an "(Any Device)" name holds the
        /// number the name folds to in the gamepad layout
        /// (MacroItem.TryBuildTriggerEntry). Only a device in that layout has
        /// the control there: button 0 of a mouse is no A. False for any
        /// other device. <paramref name="own"/> is the placement of a
        /// controller that numbers its inputs its own way and is laid out as
        /// a gamepad, and null for the rest.</summary>
        private static bool HasGamepadControls(Engine.Data.UserDevice ud, out Engine.Common.GamepadPlacement own)
        {
            own = null;
            if (!SpeaksGamepadLayout(ud)) return false;
            own = PlacementOf(ud);
            return true;
        }

        /// <summary>The number in a placed input ("Button 7"), or -1 when it
        /// is none of <paramref name="kind"/>.</summary>
        private static int OwnNumber(string placed, string kind)
            => placed != null && placed.StartsWith(kind, StringComparison.Ordinal)
               && int.TryParse(placed.AsSpan(kind.Length), out int number) ? number : -1;

        private static bool ButtonDown(Engine.Data.UserDevice ud, int button)
            => ud?.InputState?.Buttons is { } buttons && (uint)button < (uint)buttons.Length && buttons[button];

        private bool AnySlotDeviceAxisEntryActive(int slotIndex, MacroItem.TriggerInputEntry e)
        {
            int n = EnsureSlotTriggerDevices(slotIndex);
            int axIdx = e.AxisIndex;
            for (int i = 0; i < n; i++)
            {
                var ud = _slotTriggerDeviceScratch[i];
                if (!HasGamepadControls(ud, out var own)) continue;
                if (own != null)
                {
                    string placed = own.Axis(axIdx);
                    // A trigger the controller presses as a button stands at
                    // one of its ends.
                    int button = OwnNumber(placed, "Button ");
                    if (button >= 0)
                    {
                        if (TriggerAxisValueActive(ButtonDown(ud, button) ? 65535 : 0, e)) return true;
                        continue;
                    }
                    int axis = OwnNumber(placed, "Axis ");
                    if (axis >= 0 && ud.InputState?.Axis is { } axes && axis < axes.Length
                        && DeviceHasAxis(ud, axis, ud.InputState) && TriggerAxisValueActive(axes[axis], e)) return true;
                    continue;
                }
                // A device without the axis holds 0 there, which the inverted
                // and half-axis tests read as deflected (#431 at input grain).
                // An entry that names its device reads it as it is.
                if (!DeviceHasAxis(ud, axIdx, ud.InputState)) continue;
                if (TriggerAxisEntryActive(ud, e)) return true;
            }
            return false;
        }

        private bool AnySlotDeviceButtonDown(int slotIndex, int rawButton)
        {
            int n = EnsureSlotTriggerDevices(slotIndex);
            for (int i = 0; i < n; i++)
                if (TriggerButtonOn(_slotTriggerDeviceScratch[i], rawButton, out _)) return true;
            return false;
        }

        /// <summary>Whether <paramref name="ud"/> holds the button of a
        /// device-free entry, and the device's own number of it. The "(Any
        /// Device)" names fold to 0 to 15 without 11, which are a gamepad's
        /// (<see cref="HasGamepadControls"/>). Any device answers the rest,
        /// the click of a touchpad (16) among them.</summary>
        private static bool TriggerButtonOn(Engine.Data.UserDevice ud, int rawButton, out int own)
        {
            own = rawButton;
            if (rawButton is >= 0 and <= 15 and not 11)
            {
                if (ud == null || !HasGamepadControls(ud, out var placement)) return false;
                if (placement != null) own = OwnNumber(placement.Button(rawButton), "Button ");
            }
            return ButtonDown(ud, own);
        }

        /// <summary>True when any online device on the slot holds the hat
        /// within 22.5 degrees of <paramref name="targetCd"/>. The first hat
        /// is the D-pad of the "(Any Device)" names, a gamepad's
        /// (<see cref="HasGamepadControls"/>). The hat reads
        /// in the held frame (#392): the recorder stores the grip-rotated
        /// angle, so the live read rotates the same way.</summary>
        private bool AnySlotDevicePovActive(int slotIndex, int povIdx, int targetCd)
        {
            int n = EnsureSlotTriggerDevices(slotIndex);
            for (int i = 0; i < n; i++)
            {
                var device = _slotTriggerDeviceScratch[i];
                if (povIdx == 0)
                {
                    if (!HasGamepadControls(device, out var own)) continue;
                    if (own is { DPad: false })
                    {
                        int direction = targetCd switch { 0 => 0, 18000 => 1, 27000 => 2, 9000 => 3, _ => -1 };
                        if (ButtonDown(device, OwnNumber(own.DPadButton(direction), "Button "))) return true;
                        continue;
                    }
                }
                var povs = device.InputState?.Povs;
                if (povs == null || povIdx < 0 || povIdx >= povs.Length || povs[povIdx] < 0)
                    continue;
                int held = PadForge.Engine.Common.Mapping.SourceCoercion.GripPov(
                    device.InstanceGuidString, slotIndex, povs[povIdx]);
                int diff = Math.Abs(held - targetCd);
                if (diff > 18000) diff = 36000 - diff;
                if (diff <= 2250) return true;
            }
            return false;
        }

        /// <summary>Device-free gesture entry test: the entry fires when
        /// the gesture is asserted for ANY online device on the slot. Uses
        /// the devices' cached guid strings so the poll path stays
        /// allocation-free like the concrete-guid path.</summary>
        private bool AnySlotDeviceGestureFired(int slotIndex, MacroItem.TriggerInputEntry e)
        {
            int n = EnsureSlotTriggerDevices(slotIndex);
            if (e.GestureDescriptor.StartsWith("Mouse Gesture ", StringComparison.Ordinal))
            {
                var mouseProvider = PadForge.Engine.Common.Mapping.SourceCoercion.MouseGestureFiredProvider;
                if (mouseProvider == null) return false;
                if (!TryResolveMouseGestureKey(e.GestureDescriptor, out string mgKey)) return false;
                for (int i = 0; i < n; i++)
                    if (mouseProvider(slotIndex, _slotTriggerDeviceScratch[i].InstanceGuidString, mgKey))
                        return true;
                return false;
            }

            var provider = PadForge.Engine.Common.Mapping.SourceCoercion.TouchpadGestureFiredProvider;
            if (provider == null) return false;
            if (!e.TryGetGestureParts(out int padIdx, out string gestureName)) return false;
            for (int i = 0; i < n; i++)
                if (provider(slotIndex, _slotTriggerDeviceScratch[i].InstanceGuidString, padIdx, gestureName))
                    return true;
            return false;
        }

        /// <summary>Resolves a "Mouse Gesture {buttonIndex} {Name}"
        /// descriptor to the recognizer's precomposed fired-set key, so
        /// the poll path never composes strings. Extracted from the
        /// gesture checker's inline parse so the device-free loop shares
        /// it.</summary>
        private static bool TryResolveMouseGestureKey(string desc, out string mgKey)
        {
            mgKey = null;
            const int prefixLen = 14; // "Mouse Gesture ".Length
            if (desc.Length < prefixLen + 3) return false;
            int btn = desc[prefixLen] - '0';
            if (btn < 0 || btn >= PadForge.Engine.Mouse.MouseGestureContext.ButtonCount
                || desc[prefixLen + 1] != ' ') return false;
            int gIdx =
                desc.EndsWith(" Left", StringComparison.Ordinal) ? 0 :
                desc.EndsWith(" Right", StringComparison.Ordinal) ? 1 :
                desc.EndsWith(" Up", StringComparison.Ordinal) ? 2 :
                desc.EndsWith(" Down", StringComparison.Ordinal) ? 3 :
                desc.EndsWith(" Click", StringComparison.Ordinal) ? 4 : -1;
            if (gIdx < 0) return false;
            mgKey = PadForge.Engine.Mouse.MouseGestureRecognizer.Keys[btn][gIdx];
            return true;
        }

        // ── Descriptor trigger entries (#9 B-9) ──

        /// <summary>Threshold percent handed to the descriptor-entry button
        /// read as the global fallback (the entry's cached MappingSource
        /// leaves DeadZone unset). 50 matches the mapping engine's
        /// MappingSource.DeadZone default and the legacy axis-trigger
        /// default, so a descriptor trigger fires where a mapping row with
        /// default deadzone would. Gyro ignores it and keeps the engine's
        /// own rate threshold.</summary>
        private const int DescriptorTriggerThresholdPercent = 50;

        /// <summary>
        /// Checks whether every descriptor entry on the macro's trigger is
        /// currently active (#9 B-9). Evaluated through the SAME reader the
        /// mapping grid uses (SourceCoercion.EvaluateForButtonTarget), so
        /// abstract "Gamepad ..." spellings canonicalize inside the read and
        /// the gyro / touchpad families get the identical per-(device, slot)
        /// tuning, thresholds, and engage gates a mapping row gets. Same
        /// multi-device AND shape as the button / POV / gesture checkers;
        /// device-free entries resolve per slot device.
        /// </summary>
        private bool CheckDescriptorTrigger(MacroItem macro)
        {
            var entries = macro.GetTriggerInputEntries();
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                var src = e.DescriptorSource;
                if (src == null) continue;
                if (e.DeviceGuid == Guid.Empty)
                {
                    if (!AnySlotDeviceDescriptorActive(macro.PadIndex, src)) return false;
                }
                else
                {
                    var ud = FindSlotDeviceByInstanceGuid(e.DeviceGuid, macro.PadIndex);
                    if (ud == null || !ud.IsOnline || ud.InputState == null) return false;
                    if (!PadForge.Engine.Common.Mapping.SourceCoercion.EvaluateForButtonTarget(
                            ud.InputState, src, DescriptorTriggerThresholdPercent,
                            macro.PadIndex, ud.InstanceGuidString))
                        return false;
                }
            }
            return true;
        }

        private bool AnySlotDeviceDescriptorActive(int slotIndex, PadForge.Engine.Data.MappingSource src)
        {
            int n = EnsureSlotTriggerDevices(slotIndex);
            for (int i = 0; i < n; i++)
            {
                var ud = _slotTriggerDeviceScratch[i];
                // A device without an axis the trigger reads holds 0 there:
                // a stick ring on a touchpad read as pushed to the rim.
                if (!HasAxesFor(ud, src, ud.InputState)) continue;
                if (PadForge.Engine.Common.Mapping.SourceCoercion.EvaluateForButtonTarget(
                        ud.InputState, src, DescriptorTriggerThresholdPercent,
                        slotIndex, ud.InstanceGuidString))
                    return true;
            }
            // (#471) A Web Menus phone alone on the slot reads a menu cell
            // trigger under its own identity, as its mapping pass does.
            if (n == 0 && _slotTriggerPhoneCount > 0
                && PadForge.Engine.Common.Mapping.SourceCoercion.IsMenuItemDescriptor(src.Descriptor))
            {
                for (int i = 0; i < _slotTriggerPhoneCount; i++)
                {
                    var ud = _slotTriggerPhoneScratch[i];
                    // The phone has no axes: a cell whose gate reads a stick
                    // is one it cannot press.
                    if (!HasAxesFor(ud, src, ud.InputState)) continue;
                    if (PadForge.Engine.Common.Mapping.SourceCoercion.EvaluateForButtonTarget(
                            ud.InputState, src, DescriptorTriggerThresholdPercent,
                            slotIndex, ud.InstanceGuidString))
                        return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Checks whether every raw-button entry on the macro's trigger is
        /// currently pressed on its respective assigned device. Walks the
        /// multi-device <see cref="MacroItem.GetTriggerInputEntries"/> list
        /// first; falls back to the legacy single-device
        /// <see cref="MacroItem.TriggerDeviceGuid"/> + <c>TriggerRawButtons</c>
        /// path if the entry list is empty (e.g. macros saved by an older
        /// PadForge version that pre-dated multi-device support).
        /// </summary>
        private bool CheckRawButtonTrigger(MacroItem macro)
        {
            var entries = macro.GetTriggerInputEntries();
            if (entries.Count > 0)
            {
                // Multi-device path. EVERY button entry must be active on
                // its own device for the trigger to fire.
                for (int i = 0; i < entries.Count; i++)
                {
                    var e = entries[i];
                    if (e.RawButton < 0) continue; // POV entries handled by CheckRawPovTrigger
                    if (e.DeviceGuid == Guid.Empty)
                    {
                        // Device-free entry (#9 B-9): ANY online device on
                        // the macro's slot holding the button satisfies it.
                        if (!AnySlotDeviceButtonDown(macro.PadIndex, e.RawButton)) return false;
                        continue;
                    }
                    var ud = FindSlotDeviceByInstanceGuid(e.DeviceGuid, macro.PadIndex);
                    if (ud == null || !ud.IsOnline || ud.InputState?.Buttons == null) return false;
                    var btns = ud.InputState.Buttons;
                    if (e.RawButton >= btns.Length || !btns[e.RawButton]) return false;
                }
                return true;
            }

            // Legacy single-device fallback.
            var udLegacy = FindSlotDeviceByInstanceGuid(macro.TriggerDeviceGuid, macro.PadIndex);
            if (udLegacy == null || !udLegacy.IsOnline || udLegacy.InputState == null)
                return false;

            var buttons = udLegacy.InputState.Buttons;
            var rawIndices = macro.TriggerRawButtons;
            for (int i = 0; i < rawIndices.Length; i++)
            {
                int idx = rawIndices[i];
                if (idx < 0 || idx >= buttons.Length || !buttons[idx])
                    return false;
            }
            return true;
        }

        /// <summary>
        /// Checks whether every POV-entry on the macro's trigger is currently
        /// active on its respective assigned device. Same multi-device-first
        /// fallback shape as <see cref="CheckRawButtonTrigger"/>. Each entry
        /// must match within 22.5 degrees of its stored centidegrees. The hat
        /// reads in the held frame (#392), the same rotation the mapping
        /// rows and the recorder apply, so a stored Up fires from the press
        /// that points up on a sideways remote.
        ///
        /// <para>An entry recorded from the virtual controller reads
        /// <paramref name="outputHats"/>. The Gamepad evaluator has none: its
        /// D-pad is among the buttons.</para>
        /// </summary>
        private bool CheckRawPovTrigger(MacroItem macro, int[] outputHats = null)
        {
            var entries = macro.GetTriggerInputEntries();
            if (entries.Count > 0)
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    var e = entries[i];
                    if (string.IsNullOrEmpty(e.Pov)) continue; // button entries handled separately
                    if (!MacroItem.ParsePovTrigger(e.Pov, out int idx, out int targetCd)) return false;
                    if (e.DeviceGuid == MacroItem.TriggerInputEntry.VirtualController)
                    {
                        if (HatValue(outputHats, idx, targetCd) == 0f) return false;
                        continue;
                    }
                    if (e.DeviceGuid == Guid.Empty)
                    {
                        // Device-free entry (#9 B-9): ANY online device on
                        // the macro's slot in the sector satisfies it.
                        if (!AnySlotDevicePovActive(macro.PadIndex, idx, targetCd)) return false;
                        continue;
                    }
                    var ud = FindSlotDeviceByInstanceGuid(e.DeviceGuid, macro.PadIndex);
                    if (ud == null || !ud.IsOnline || ud.InputState?.Povs == null) return false;
                    var povs = ud.InputState.Povs;
                    if (idx < 0 || idx >= povs.Length || povs[idx] < 0) return false;
                    int held = PadForge.Engine.Common.Mapping.SourceCoercion.GripPov(
                        ud.InstanceGuidString, macro.PadIndex, povs[idx]);
                    int diff = Math.Abs(held - targetCd);
                    if (diff > 18000) diff = 36000 - diff;
                    if (diff > 2250) return false;
                }
                return true;
            }

            // Legacy single-device fallback, the same held-frame read.
            var udLegacy = FindSlotDeviceByInstanceGuid(macro.TriggerDeviceGuid, macro.PadIndex);
            if (udLegacy == null || !udLegacy.IsOnline || udLegacy.InputState == null)
                return false;

            var legacyPovs = udLegacy.InputState.Povs;
            if (legacyPovs == null) return false;

            foreach (var entry in macro.TriggerPovs)
            {
                if (!MacroItem.ParsePovTrigger(entry, out int idx, out int targetCd))
                    return false;
                if (idx < 0 || idx >= legacyPovs.Length || legacyPovs[idx] < 0)
                    return false;
                int held = PadForge.Engine.Common.Mapping.SourceCoercion.GripPov(
                    udLegacy.InstanceGuidString, macro.PadIndex, legacyPovs[idx]);
                int diff = Math.Abs(held - targetCd);
                if (diff > 18000) diff = 36000 - diff;
                if (diff > 2250) return false;
            }
            return true;
        }

        /// <summary>
        /// Checks whether every touchpad-gesture entry on the macro's
        /// trigger is currently firing on its respective assigned device
        /// (#177). Evaluates through the SAME provider hook the mapping
        /// grid's gesture descriptors read
        /// (SourceCoercion.TouchpadGestureFiredProvider, wired by
        /// InputService to this InputManager's per-(slot, device, pad)
        /// GestureContexts), so the Touchpad group's enable gates govern
        /// macros and mappings identically and held spots / one-shot
        /// swipes behave exactly as they do on a mapping row.
        /// </summary>
        private bool CheckGestureTrigger(MacroItem macro)
        {
            var provider = PadForge.Engine.Common.Mapping.SourceCoercion.TouchpadGestureFiredProvider;
            if (provider == null) return false;

            var entries = macro.GetTriggerInputEntries();
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (string.IsNullOrEmpty(e.GestureDescriptor)) continue;
                if (e.DeviceGuid == Guid.Empty)
                {
                    // Device-free entry (#9 B-9): the gesture must be
                    // asserted for ANY online device on the macro's slot.
                    // The provider lookups run with each candidate device's
                    // resolved guid, never the bare empty guid (the
                    // providers are keyed by a concrete (slot, device, pad)
                    // triple, so the bare form always missed; same seam the
                    // 1087f9bb mapping fix closed). Online gating is
                    // inherent: only online slot devices are enumerated.
                    if (!AnySlotDeviceGestureFired(macro.PadIndex, e)) return false;
                    continue;
                }
                // Same online/assignment gate the button and POV checkers
                // apply. Without it a disconnect mid-touch leaves the
                // device's gesture context frozen with the held spot key
                // still in the fired set (Step 2 stops ticking offline
                // devices, and release only happens inside
                // GestureRecognizer.Update), so the macro would latch
                // active forever on a controller that is gone.
                var ud = FindSlotDeviceByInstanceGuid(e.DeviceGuid, macro.PadIndex);
                if (ud == null || !ud.IsOnline) return false;
                // Mouse gestures (issue #200) share the entry shape but a
                // different provider and no pad index. Same online gate
                // above (a frozen offline context must not latch).
                if (e.GestureDescriptor.StartsWith("Mouse Gesture ", StringComparison.Ordinal))
                {
                    var mouseProvider = PadForge.Engine.Common.Mapping.SourceCoercion.MouseGestureFiredProvider;
                    if (mouseProvider == null) return false;
                    // "Mouse Gesture {buttonIndex} {Name}". The fired key is
                    // looked up from the recognizer's precomposed table so
                    // this poll path never composes strings.
                    if (!TryResolveMouseGestureKey(e.GestureDescriptor, out string mgKey)) return false;
                    if (!mouseProvider(macro.PadIndex, e.DeviceGuidString, mgKey))
                        return false;
                    continue;
                }
                // Parts are parsed once and cached on the entry: this
                // runs per macro per polling tick, and the button /
                // POV siblings are allocation-free on this path.
                if (!e.TryGetGestureParts(out int padIdx, out string gestureName))
                    return false;
                if (!provider(macro.PadIndex, e.DeviceGuidString, padIdx, gestureName))
                    return false;
            }
            return true;
        }

        /// <summary>Returns true for action types that run every frame without advancing.</summary>
        private static bool IsContinuousAction(MacroActionType type) =>
            type is MacroActionType.SystemVolume or MacroActionType.AppVolume
                 or MacroActionType.MouseMove or MacroActionType.MouseScroll
                 or MacroActionType.RepeatKeyWhileHeld
                 or MacroActionType.RepeatVcButtonWhileHeld
                 or MacroActionType.RepeatVcAxisWhileHeld
                 or MacroActionType.VoiceListenWhileHeld
                 or MacroActionType.MagnifierWhileHeld
                 or MacroActionType.TouchControllerWhileHeld;

        /// <summary>Where the part that a run plays begins: behind the Combo
        /// Break it went on from, else at the top. A break that is the last
        /// step has nothing behind it.</summary>
        private static int PartStart(MacroItem macro)
            => macro.ComboResumeIndex < macro.Actions.Count ? macro.ComboResumeIndex : 0;

        /// <summary>True when every step from the start of the run's part
        /// (<see cref="PartStart"/>) is continuous, i.e. the run can never
        /// complete a sequence pass and only a release can end it. A Combo
        /// Break further down ends it, so with one this is false. Used by both
        /// stop blocks to give such runs until-release semantics regardless of
        /// the authored RepeatMode.</summary>
        private static bool PartIsContinuous(MacroItem macro)
        {
            var acts = macro.Actions;
            if (acts.Count == 0) return false;
            for (int i = PartStart(macro); i < acts.Count; i++)
                if (!IsContinuousAction(acts[i].Type)) return false;
            return true;
        }

        /// <summary>Whether the stop at the release is this run's end: its
        /// repeat is Until Release, or the steps of its part are all
        /// continuous and no next press ends them. An On Release run starts
        /// with the trigger up, so that stop would end it before its first
        /// step.</summary>
        private static bool StopsAtTheRelease(MacroItem macro)
            => macro.RepeatMode == MacroRepeatMode.UntilRelease
                || (macro.RepeatMode != MacroRepeatMode.UntilNextPress && PartIsContinuous(macro));

        /// <summary>
        /// Advances and executes the macro's action sequence.
        /// Continuous actions (MouseMove, MouseScroll, SystemVolume, AppVolume) all run
        /// every frame regardless of position, so that MouseMove X and MouseMove Y in the
        /// same macro both execute simultaneously. A Combo Break splits the sequence into
        /// parts of one press each, and a continuous action runs with its own part.
        /// </summary>
        private void ExecuteMacroActions(ref Gamepad gp, MacroItem macro, MacroTriggerMode mode)
        {
            // 1. Run the continuous actions of the part under way every frame.
            for (int i = PartStart(macro); i < macro.Actions.Count; i++)
            {
                var ca = macro.Actions[i];
                if (ca.Type == MacroActionType.ComboBreak) break;
                if (!IsContinuousAction(ca.Type)) continue;
                ExecuteSingleAction(ref gp, macro, ca);
            }

            // 2. Process the current sequential action (skip over continuous ones).
            sequenceRestart:
            while (macro.CurrentActionIndex < macro.Actions.Count)
            {
                var action = macro.Actions[macro.CurrentActionIndex];
                if (IsContinuousAction(action.Type))
                {
                    // Already handled above — skip to next.
                    AdvanceAction(macro);
                    continue;
                }
                // Execute the sequential action.
                ExecuteSequentialAction(ref gp, macro, action);
                return;
            }

            // 3. Sequence complete — handle repeat or stop.
            // If all actions are continuous, we stay "executing" and keep running them.
            // A repeat plays the same part again: what stands behind the
            // Combo Break the run went on from, or from the top.
            int first = PartStart(macro);
            bool allContinuous = true;
            for (int i = first; i < macro.Actions.Count; i++)
            {
                if (!IsContinuousAction(macro.Actions[i].Type))
                { allContinuous = false; break; }
            }
            if (allContinuous)
            {
                // A run that started with the trigger ALREADY UP (ShortPress,
                // deferred SinglePress) has no future release to stop it, so
                // an all-continuous sequence must complete after its single
                // pass regardless of RepeatMode (round four, R4: the
                // round-three flag-clear-only shape stopped UntilRelease but
                // left the hidden default Once pulsing forever). A held run
                // keeps running as before and stops on release.
                if (macro.RunReleasedFireToCompletion)
                {
                    ClearLatchesOfReleasedFire(macro);
                    macro.IsExecuting = false;
                    macro.CurrentActionIndex = 0;
                    macro.ComboResumeIndex = 0;
                    macro.RunReleasedFireToCompletion = false;
                    ClearAxisYields(macro);
                }
                return; // Keep running. Continuous actions handled above.
            }

            // #238: Toggle and Turbo repeat until-release regardless of the
            // authored RepeatMode. Staying on THIS branch (instead of
            // stopping and re-starting via shouldStart next tick) is what
            // makes RepeatDelayMs pace the passes: the stop-then-restart
            // path re-fires immediately, unpaced.
            bool repeatsUntilRelease =
                (macro.RepeatMode == MacroRepeatMode.UntilRelease
                 || macro.RepeatMode == MacroRepeatMode.UntilNextPress
                 || mode == MacroTriggerMode.Toggle
                 || mode == MacroTriggerMode.Turbo)
                && !macro.RunReleasedFireToCompletion;

            // Pace BEFORE consuming a repeat. The pass is over, but the
            // interval is not, and a tick spent waiting is not a pass. The
            // decrement used to run on every such tick, so a fixed count of
            // N drained across N idle ticks and only the first pass ever
            // fired. The run reached this block again each tick because a
            // finished sequence leaves CurrentActionIndex past the end.
            double sincePass = (DateTime.UtcNow - macro.ActionStartTime).TotalMilliseconds;
            if ((macro.RemainingRepeats > 1 || repeatsUntilRelease)
                && sincePass < macro.RepeatDelayMs)
                return;

            macro.RemainingRepeats--;
            if (macro.RemainingRepeats > 0 || repeatsUntilRelease)
            {
                macro.CurrentActionIndex = first;
                macro.ActionStartTime = DateTime.UtcNow;
                goto sequenceRestart; // Re-enter to execute first action this frame
            }
            else
            {
                macro.IsExecuting = false;
                macro.CurrentActionIndex = 0;
                // #237: normal completion re-arms the combo from the top
                // and releases any yield latches. A While Held or Always
                // macro that is still held starts again by itself, with the
                // same part.
                macro.ComboResumeIndex = macro.WasTriggerActive
                    && mode is MacroTriggerMode.WhileHeld or MacroTriggerMode.Always ? first : 0;
                if (macro.RunReleasedFireToCompletion) ClearLatchesOfReleasedFire(macro);
                macro.RunReleasedFireToCompletion = false;
                ClearAxisYields(macro);
            }
        }

        /// <summary>The cause a device's axis carries on this pass, which an
        /// action that reads it by its own ID (an Input Device axis source,
        /// a pressure-scaled rate) folds into its output: the device need not
        /// be on the macro's slot, so the slot's cause does not cover it.
        /// Own when no program fed that axis.</summary>
        private OutputCause DeviceAxisCause(MacroAction action)
        {
            int axis = action.SourceDeviceAxisIndex;
            if (action.SourceDeviceGuid == Guid.Empty || axis < 0) return OutputCause.Own;
            var mark = ProgramMarkOf(action.SourceDeviceGuid);
            return mark != null && (mark.Whole || mark.Controls.Contains(('a', axis))) ? mark.Cause : OutputCause.Own;
        }

        /// <summary>The cause a latch's output goes with: the latch's, and
        /// the pressure axis's when the latch reads one
        /// (<paramref name="readsPressure"/>).</summary>
        private OutputCause LatchOutputCause(MacroAction a, bool readsPressure)
            => readsPressure && a.PressureScaledRate ? a.LatchCause.And(DeviceAxisCause(a)) : a.LatchCause;

        /// <summary>The idle branch of the polling loop sleeps 50 ms after
        /// each pass.</summary>
        private const int IdlePassesPerSecond = 20;

        /// <summary>How long the pass under way is, from the start of the one
        /// before it, in Stopwatch ticks. The polling loop sets it for an
        /// active pass, and <see cref="EvaluateConnectionMacros"/> for an idle
        /// one.</summary>
        internal long PassTicks = Stopwatch.Frequency / PadForge.Engine.Common.Mapping.SourceCoercion.ReferencePassHz;

        /// <summary>The pass under way in passes of the default polling rate,
        /// which a Mouse Move or Mouse Scroll step's Sensitivity counts in: 1
        /// at 1000 Hz, 2 at 500 Hz, 50 while the engine idles. A stall counts
        /// for 50 ms at most, as it does for a mouse mapping. A run that starts
        /// with the trigger up and plays nothing but such steps ends with its
        /// one pass, so that pass is a tap's whole move and counts 1 at every
        /// rate.</summary>
        private float ReferencePasses(MacroItem macro)
            => macro.RunReleasedFireToCompletion && PartIsContinuous(macro) ? 1f
                : KeyboardMouseVirtualController.ClampSubmitDt((double)PassTicks / Stopwatch.Frequency)
                    * PadForge.Engine.Common.Mapping.SourceCoercion.ReferencePassHz;

        /// <summary>Executes a single continuous action (no advance logic).</summary>
        private void ExecuteSingleAction(ref Gamepad gp, MacroItem macro, MacroAction action)
        {
            bool useDevice = action.AxisSource == MacroAxisSource.InputDevice;
            var runCause = _currentMacroCause;
            if (useDevice || action.PressureScaledRate) _currentMacroCause = runCause.And(DeviceAxisCause(action));
            try
            {
                ExecuteSingleActionWithCause(ref gp, macro, action, useDevice);
            }
            finally
            {
                _currentMacroCause = runCause;
            }
        }

        private void ExecuteSingleActionWithCause(ref Gamepad gp, MacroItem macro, MacroAction action, bool useDevice)
        {
            switch (action.Type)
            {
                case MacroActionType.SystemVolume:
                {
                    float vol = useDevice ? ReadAxisFromDevice(action)
                        : ReadAxisAsVolume(in gp, action.AxisTarget);
                    if (action.InvertAxis) vol = 1f - vol;
                    PostSystemVolume(vol * (action.VolumeLimit / 100f), action.ShowVolumeOsd);
                    break;
                }
                case MacroActionType.AppVolume:
                    if (!string.IsNullOrEmpty(action.ProcessName))
                    {
                        float vol = useDevice ? ReadAxisFromDevice(action)
                            : ReadAxisAsVolume(in gp, action.AxisTarget);
                        if (action.InvertAxis) vol = 1f - vol;
                        PostAppVolume(vol * (action.VolumeLimit / 100f), action.ProcessName);
                    }
                    break;
                case MacroActionType.MouseMove:
                {
                    float deflection = useDevice ? ReadAxisFromDeviceAsMouse(action)
                        : ReadAxisAsMouse(in gp, action.AxisTarget);
                    if (action.InvertAxis) deflection = -deflection;
                    action.MouseAccumulator += deflection * action.MouseSensitivity * ReferencePasses(macro);
                    int delta = (int)action.MouseAccumulator;
                    action.MouseAccumulator -= delta;
                    bool isY = useDevice
                        ? false // Device axis doesn't map to X/Y — user controls direction via axis index
                        : action.AxisTarget is MacroAxisTarget.LeftStickY or MacroAxisTarget.RightStickY;
                    SendMouseMoveInput(isY ? 0 : delta, isY ? -delta : 0);
                    break;
                }
                case MacroActionType.MouseScroll:
                {
                    float deflection = useDevice ? ReadAxisFromDeviceAsMouse(action)
                        : ReadAxisAsMouse(in gp, action.AxisTarget);
                    if (action.InvertAxis) deflection = -deflection;
                    action.MouseAccumulator += deflection * action.MouseSensitivity * ReferencePasses(macro);
                    int delta = (int)action.MouseAccumulator;
                    action.MouseAccumulator -= delta;
                    if (delta != 0)
                        SendMouseScrollInput(delta * 120);
                    break;
                }
                case MacroActionType.RepeatKeyWhileHeld:
                    ExecuteRepeatKeyWhileHeld(macro, action);
                    break;
                case MacroActionType.VoiceListenWhileHeld:
                    // Push-to-talk (issue #315): a heartbeat per frame while
                    // held. Release needs no callback because the gate decays
                    // ~100 ms after the last beat.
                    PadForge.Services.VoiceMacroService.NoteListenHeld();
                    break;
                case MacroActionType.MagnifierWhileHeld:
                    // The magnifier while held (#585): Voice Listen While
                    // Held's heartbeat, which lapses after the last beat.
                    NoteMagnifierHeld();
                    break;
                case MacroActionType.TouchControllerWhileHeld:
                    // The Touch Controller's pad while held (#599): the
                    // magnifier's heartbeat.
                    NoteTouchControllerHeld();
                    break;
                case MacroActionType.RepeatVcButtonWhileHeld:
                    // Turbo for a VC button (issue #9 wave 1b): the ON half of
                    // the square wave ORs the target into the combined output
                    // exactly like a ButtonPress; the OFF half writes nothing,
                    // so the button reads released (gp is rebuilt per frame).
                    if (TickRepeatVcButtonPhase(action, ReadTurboPressure(macro, action)))
                    {
                        gp.Buttons |= action.ButtonFlags;
                        _macroPassOutputButtons |= action.ButtonFlags; // R1 overlay
                    }
                    break;
                case MacroActionType.RepeatVcAxisWhileHeld:
                    // Axis turbo (v18): the same square wave asserting an
                    // axis-natured target (trigger pull, stick direction)
                    // on the ON half. gp is rebuilt per frame, so the OFF
                    // half reads released. #237 yield gate applies like
                    // the plain hold.
                    if (TickRepeatVcButtonPhase(action, ReadTurboPressure(macro, action)) && !AxisWriteYields(in _preMacroGp, action))
                        ApplyAxisHoldAction(ref gp, action);
                    break;
            }
        }

        /// <summary>Continuous autofire for RepeatKeyWhileHeld (issue #9): while the
        /// macro trigger is held this runs every frame, and once the per-action
        /// interval has elapsed it sends one full KeyDown+KeyUp pulse for each
        /// parsed key. The timing state lives on the action (default MinValue) so
        /// the first held frame fires immediately, then firing is rate-limited to
        /// one pulse per <see cref="MacroAction.IntervalMs"/>.</summary>
        private void ExecuteRepeatKeyWhileHeld(MacroItem macro, MacroAction action)
        {
            if (!ShouldFireOneShot(action, action.IntervalMs, ReadTurboPressure(macro, action)))
                return;
            var keyCodes = action.ParsedKeyCodes;
            if (keyCodes.Length == 0) return;
            for (int k = 0; k < keyCodes.Length; k++)
                SendKeyInput((ushort)keyCodes[k], keyUp: false);
            for (int k = keyCodes.Length - 1; k >= 0; k--)
                SendKeyInput((ushort)keyCodes[k], keyUp: true);
        }

        // ─── Pressure-scaled turbo (#290) ───────────────────────────────────
        //
        // The rate follows a physical analog source (DS3 button pressure on
        // Axis 6-15, any trigger) between two endpoints, interpolated in RATE
        // space with a phase accumulator. Both references that instead divide
        // a period by the live analog value needed repairs for it: antimicrox
        // special-cases d == 0 (joygradientbutton.cpp:104) and credits elapsed
        // time to hide the mid-cycle discontinuity (:108-112), and
        // DS4MapperTest's unguarded DurationMs / ButtonDistance
        // (ButtonAction.cs:445) free-runs at maximum rate on a zero distance
        // because (int)+inf is int.MinValue. An accumulator has no divide and
        // no mid-cycle period change, the same shape as DS4Windows'
        // stick-to-wheel (Mapping.cs:5022-5051) and JoyShockMapper's scroll
        // (Stick.cpp:15-80).

        /// <summary>Resolves the pressure-scaled turbo's 0..1 pressure from a
        /// raw axis reading (#393, discussion #386). Direction comes from the
        /// TRIGGER, never from a knob of its own: a macro that fires on a
        /// stick half already says which half.
        /// <list type="number">
        /// <item>A trigger entry on the pressure source's axis, on the same
        /// device or device-free (Guid.Empty, the "(Any device)" pick):
        /// Half Axis reads the deflection from center into the half the
        /// entry selects (Invert = the lower half, Either = both sides). A
        /// full-axis entry is trigger-style and reads raw / 65535 (Invert
        /// flips it).</item>
        /// <item>Otherwise a legacy slot axis target on the corresponding
        /// gamepad axis (the AxisTargetToDeviceIndex table): Positive and
        /// Negative read the deflection from center into that half, Any reads
        /// raw / 65535. The two count as the virtual controller does, so on one
        /// whose sticks count up, Positive on a stick's Y is the device's lower
        /// half.</item>
        /// <item>Otherwise raw / 65535, byte-identical to the #290 read, so a
        /// pressure source that is not the macro's trigger (a trigger or a
        /// DualShock 3 pressure axis on a button-triggered macro) keeps
        /// exactly what it shipped with.</item>
        /// </list>
        /// The bug this replaces: the read was always raw / 65535, the
        /// stick's absolute position, so a push toward the low end read as
        /// FALLING pressure and a gentle upward push repeated faster than a
        /// hard one. Every direction now ramps 0 at rest to 1 at full push,
        /// which is what the ramp endpoints, the curve, and the rate blend
        /// were written against. The volume and mouse actions keep
        /// ReadAxisFromDevice, where absolute position is the meaning.</summary>
        /// <param name="slotCountsYUp">True for an Xbox or PlayStation
        /// controller, whose sticks count their Y up.</param>
        internal static float ResolveTurboPressure01(MacroItem macro, MacroAction action, int raw, bool slotCountsYUp = false)
        {
            if (raw < 0) raw = 0; else if (raw > 65535) raw = 65535;
            float absolute = raw / 65535f;
            if (macro == null || action == null || action.SourceDeviceAxisIndex < 0)
                return absolute;

            // 1. A multi-device trigger entry on the pressure source's axis.
            //    A device-free entry (Guid.Empty, the picker's "(Any
            //    device)" form from TryBuildTriggerEntry) names the axis on
            //    whichever slot device supplies it, so it matches any
            //    source device, the same contract the trigger evaluation
            //    gives it. Requiring an exact device match here skipped
            //    every such entry and fell through to the absolute read.
            var entries = macro.GetTriggerInputEntries();
            if (entries != null)
            {
                // A device-PINNED entry outranks a device-free one on the same
                // axis. Returning on the first match let "(Any device)" win
                // purely on list order, and the two entries can carry opposite
                // Invert, so the pressure read backward for a user who had
                // pinned the entry to this pad (#393).
                ViewModels.MacroItem.TriggerInputEntry pinned = null, anyDevice = null;
                for (int i = 0; i < entries.Count; i++)
                {
                    var e = entries[i];
                    if (e == null || e.AxisIndex != action.SourceDeviceAxisIndex) continue;
                    if (e.DeviceGuid == action.SourceDeviceGuid) { pinned = e; break; }
                    if (e.DeviceGuid == Guid.Empty && anyDevice == null) anyDevice = e;
                }

                var pick = pinned ?? anyDevice;
                if (pick != null)
                {
                    if (!pick.HalfAxis)
                        return pick.Invert ? 1f - absolute : absolute;
                    if (pick.Bidirectional)
                        return Math.Min(1f, Math.Abs(raw - 32768) / 32768f);
                    return pick.Invert
                        ? Math.Max(0f, (32768 - raw) / 32768f)
                        : Math.Max(0f, (raw - 32768) / 32767f);
                }
            }

            // 2. A legacy slot axis target on the corresponding gamepad axis.
            var targets = macro.TriggerAxisTargets;
            if (targets != null)
            {
                for (int i = 0; i < targets.Length; i++)
                {
                    if (AxisTargetToDeviceIndex(targets[i]) != action.SourceDeviceAxisIndex) continue;
                    // A trigger rests at 0 and only pulls, so its pressure is
                    // the absolute read whatever direction it carries (the
                    // AxisTriggerPasses rule).
                    if (targets[i] is MacroAxisTarget.LeftTrigger or MacroAxisTarget.RightTrigger)
                        return absolute;
                    var dir = macro.GetAxisDirection(i);
                    if (dir == MacroAxisDirection.Any) return absolute;
                    bool turned = slotCountsYUp && targets[i] is MacroAxisTarget.LeftStickY or MacroAxisTarget.RightStickY;
                    return (dir == MacroAxisDirection.Positive) != turned
                        ? Math.Max(0f, (raw - 32768) / 32767f)
                        : Math.Max(0f, (32768 - raw) / 32768f);
                }
            }

            // 3. Not the trigger's axis: the absolute read, as shipped.
            return absolute;
        }

        /// <summary>The action's live 0..1 pressure when its gate is on,
        /// otherwise 0 (unused by the legacy paths).</summary>
        private float ReadTurboPressure(MacroItem macro, MacroAction action)
        {
            if (!action.PressureScaledRate) return 0f;
            if (action.SourceDeviceGuid == Guid.Empty || action.SourceDeviceAxisIndex < 0) return 0f;
            return TryReadAxis(FindFirstDeviceByInstanceGuid(action.SourceDeviceGuid), action.SourceDeviceAxisIndex, out int raw)
                ? ResolveTurboPressure01(macro, action, raw, slotCountsYUp: !_macroWalkIsRaw) : 0f;
        }

        /// <summary>Pressure-scaled repeat rate in Hz (#290):
        /// <see cref="MacroAction.SlowIntervalMs"/> at zero pressure,
        /// <see cref="MacroAction.IntervalMs"/> (the legacy knob, now the
        /// FAST end) at full press, linearly in rate between. The pressure
        /// first remaps through the start/end endpoints (below start = slow,
        /// at end and beyond = fast), THEN the curve shapes it, matching the
        /// codebase's range-before-exponent order (SourceCoercion's Steam
        /// curve cluster). Slow is floored at fast and the endpoint span at
        /// 1% so misordered pairs can never invert or divide by zero.</summary>
        internal static double PressureTurboRateHz(MacroAction action, float pressure01)
        {
            float a = pressure01 < 0f ? 0f : (pressure01 > 1f ? 1f : pressure01);
            float start = action.PressureStartPercent / 100f;
            float span = action.PressureEndPercent / 100f - start;
            if (span < 0.01f) span = 0.01f;
            a = (a - start) / span;
            if (a < 0f) a = 0f; else if (a > 1f) a = 1f;
            float shaped = PadForge.Engine.Common.Mapping.SourceCoercion.ApplyOutputCurve(a, action.TurboRateCurve);
            if (shaped < 0f) shaped = 0f; else if (shaped > 1f) shaped = 1f;
            double fastMs = Math.Max(action.IntervalMs, 1);
            double slowMs = Math.Max(action.SlowIntervalMs, fastMs);
            double slowHz = 1000.0 / slowMs;
            return slowHz + shaped * (1000.0 / fastMs - slowHz);
        }

        /// <summary>Advances the pressure accumulator by the wall-clock dt at
        /// the current rate. dt is clamped to 100 ms so a stall (window drag,
        /// debugger, device wedge) resumes cleanly instead of dumping a burst
        /// of accumulated cycles. MinValue stamp = fresh activation.</summary>
        private static void AdvanceTurboPhase(MacroAction action, float pressure01, DateTime now)
        {
            double dt = (now - action.TurboLastTickUtc).TotalSeconds;
            action.TurboLastTickUtc = now;
            if (dt < 0) dt = 0; else if (dt > 0.1) dt = 0.1;
            action.TurboPhase += PressureTurboRateHz(action, pressure01) * dt;
        }

        /// <summary>One-shot pacing shared by RepeatKeyWhileHeld and the
        /// ToggleWheel detent latch: true when a pulse should fire this
        /// frame. Legacy path (gate off) is the original elapsed-time check,
        /// bit-identical. Pressure path fires once per accumulated cycle
        /// (phase >= 1.0), immediately on a fresh activation, mirroring the
        /// legacy MinValue contract.</summary>
        internal static bool ShouldFireOneShot(MacroAction action, int fastIntervalMs, float pressure01)
        {
            var now = DateTime.UtcNow;
            if (!action.PressureScaledRate)
            {
                if ((now - action.RepeatKeyLastFireUtc).TotalMilliseconds < fastIntervalMs)
                    return false;
                action.RepeatKeyLastFireUtc = now;
                return true;
            }
            if (action.TurboLastTickUtc == DateTime.MinValue)
            {
                action.TurboLastTickUtc = now;
                action.TurboPhase = 0;
                return true;
            }
            AdvanceTurboPhase(action, pressure01, now);
            if (action.TurboPhase >= 1.0)
            {
                action.TurboPhase -= 1.0;
                // Stall residue past the clamp still fires at most once.
                if (action.TurboPhase >= 1.0) action.TurboPhase = 0;
                return true;
            }
            return false;
        }

        /// <summary>Advances the RepeatVcButtonWhileHeld square wave (issue #9
        /// wave 1b) and returns the current phase: true while the target
        /// button should be written this frame. 50 % duty cycle with period
        /// <see cref="MacroAction.IntervalMs"/>, so a game polling at any
        /// sane rate sees a full press AND a full release inside each
        /// interval (a one-pass pulse, 1 ms at the default rate, would be invisible to a 60 Hz
        /// poll, which is why this is a phase, not a RepeatKey-style one-shot).
        /// Timing state lives on the action like <see cref="MacroAction.RepeatKeyLastFireUtc"/>;
        /// the MinValue default flips the phase ON on the first held frame.
        /// Internal for the PadForge.Tests dispatch pins (the legacy overload
        /// keeps its original signature; pressure rides the two-arg core).</summary>
        internal static bool TickRepeatVcButtonPhase(MacroAction action)
            => TickRepeatVcButtonPhase(action, 0f);

        /// <summary>The square-wave core with the pressure injected (#290).
        /// Gate off: the original half-interval timestamp flip, bit-identical.
        /// Gate on: the phase accumulator toggles each half cycle (0.5), so
        /// the 50% duty survives every rate change with no re-phasing credit,
        /// and a fresh activation flips ON immediately like the legacy
        /// MinValue contract.</summary>
        internal static bool TickRepeatVcButtonPhase(MacroAction action, float pressure01)
        {
            var now = DateTime.UtcNow;
            if (!action.PressureScaledRate)
            {
                if ((now - action.RepeatVcLastToggleUtc).TotalMilliseconds >= action.IntervalMs * 0.5)
                {
                    action.RepeatVcLastToggleUtc = now;
                    action.RepeatVcPulseOn = !action.RepeatVcPulseOn;
                }
                return action.RepeatVcPulseOn;
            }
            if (action.TurboLastTickUtc == DateTime.MinValue)
            {
                action.TurboLastTickUtc = now;
                action.TurboPhase = 0;
                action.RepeatVcPulseOn = true;
                return true;
            }
            AdvanceTurboPhase(action, pressure01, now);
            if (action.TurboPhase >= 0.5)
            {
                action.TurboPhase -= 0.5;
                // Stall residue past the clamp still toggles at most once.
                if (action.TurboPhase >= 0.5) action.TurboPhase = 0;
                action.RepeatVcPulseOn = !action.RepeatVcPulseOn;
            }
            return action.RepeatVcPulseOn;
        }

        /// <summary>Where Set Chroma Color sends its color (#468): the slot's
        /// per-frame assertion, which the Chroma worker paints onto the Razer
        /// devices assigned to the slot (#494). A seam so a test can watch
        /// both dispatch loops without the process-wide assertion state.</summary>
        internal static Action<int, byte, byte, byte> MacroChromaSink =
            PadForge.Common.Input.Peripherals.PeripheralOutputs.AssertChromaMacro;

        /// <summary>Each slot's Set Chroma Color for the frame being
        /// evaluated, packed 0x00RRGGBB, or -1. Two macros current at once
        /// leave the last one evaluated here, and the sink hears only that
        /// color once the slot's macros are done, so the color a reader sees
        /// never flips between the two within a frame. Poll thread only.</summary>
        private readonly int[] _frameChroma = CreateFrameChroma();
        private bool _frameChromaAny;

        private static int[] CreateFrameChroma()
        {
            var colors = new int[MaxPads];
            System.Array.Fill(colors, -1);
            return colors;
        }

        private void NoteChromaColor(int slot, byte r, byte g, byte b)
        {
            if ((uint)slot >= (uint)_frameChroma.Length) return;
            _frameChroma[slot] = (r << 16) | (g << 8) | b;
            _frameChromaAny = true;
        }

        /// <summary>Hands the frame's Set Chroma Color of each slot to the
        /// sink, once.</summary>
        private void FlushChromaColors()
        {
            if (!_frameChromaAny) return;
            _frameChromaAny = false;
            for (int slot = 0; slot < _frameChroma.Length; slot++)
            {
                int rgb = _frameChroma[slot];
                if (rgb < 0) continue;
                _frameChroma[slot] = -1;
                MacroChromaSink(slot, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            }
        }

        /// <summary>Where Show Dreamcast Screen sends its pictures (#469): the
        /// screen service's queue, taking the slot, the pictures, the frame
        /// time and the repeat count. A seam so a test can watch both dispatch
        /// loops.</summary>
        internal static Action<int, string, int, int> MacroDreamcastSink = PadForge.Services.DreamcastScreenService.RequestShow;

        /// <summary>Where the four keyboard screen actions go (#519): the
        /// screen service's queue, with the slot whose screens they play on,
        /// the Dreamcast sink's rule. Seams so a test can watch both dispatch
        /// loops.</summary>
        internal static Action<int, PadForge.Common.Input.KeyboardScreens.KeyboardScreenKind, int, string, int, int> MacroKeyboardScreenShowSink
            = PadForge.Services.KeyboardScreenService.RequestShow;
        internal static Action<int, PadForge.Common.Input.KeyboardScreens.KeyboardScreenKind, int, PadForge.Services.KeyboardScreenMode> MacroKeyboardScreenModeSink
            = PadForge.Services.KeyboardScreenService.RequestMode;
        internal static Action<PadForge.Services.KeyboardScreenStopwatchAction> MacroStopwatchSink
            = PadForge.Services.KeyboardScreenService.RequestStopwatch;
        internal static Action<int, int, PadForge.Services.KeyboardScreenPanDirection, int> MacroKeyboardScreenPanSink
            = PadForge.Services.KeyboardScreenService.RequestPan;

        /// <summary>Executes a sequential (non-continuous) action with advance logic.</summary>
        private void ExecuteSequentialAction(ref Gamepad gp, MacroItem macro, MacroAction action)
        {
            double actionElapsed = (DateTime.UtcNow - macro.ActionStartTime).TotalMilliseconds;

            switch (action.Type)
            {
                case MacroActionType.ButtonPress:
                    gp.Buttons |= action.ButtonFlags;
                    _macroPassOutputButtons |= action.ButtonFlags; // R1 overlay
                    if (actionElapsed >= action.DurationMs)
                        AdvanceAction(macro);
                    break;

                case MacroActionType.ButtonRelease:
                    gp.Buttons &= (ushort)~action.ButtonFlags;
                    // A same-pass release must not be re-asserted by the overlay.
                    _macroPassOutputButtons &= (ushort)~action.ButtonFlags;
                    AdvanceAction(macro);
                    break;

                case MacroActionType.KeyPress:
                {
                    var keyCodes = action.ParsedKeyCodes;
                    if (keyCodes.Length == 0) { AdvanceAction(macro); break; }
                    // One-shot latch, not the actionElapsed < 1 convention
                    // (M5, the CycleTapList fired-latch pattern): a loaded
                    // frame can arrive later than 1 ms after the action
                    // became current, especially behind a Delay leg, which
                    // swallowed the Down while the Up still fired.
                    if (_pressDownSent.Add(action))
                    {
                        action.PressedKeys = _currentMacroSlotRestricted ? null : keyCodes;
                        action.PressedButton = null;
                        for (int k = 0; k < keyCodes.Length; k++)
                            SendKeyInput((ushort)keyCodes[k], keyUp: false);
                    }
                    if (actionElapsed >= action.DurationMs)
                    {
                        ReleasePendingPress(action); // re-arms it for the next pass
                        AdvanceAction(macro);
                    }
                    break;
                }

                case MacroActionType.KeyRelease:
                {
                    var keyCodes = action.ParsedKeyCodes;
                    for (int k = keyCodes.Length - 1; k >= 0; k--)
                        SendKeyInput((ushort)keyCodes[k], keyUp: true);
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.TextBlock:
                    if (ExecuteTextBlockAction(action, actionElapsed))
                        AdvanceAction(macro);
                    break;

                case MacroActionType.Delay:
                    if (actionElapsed >= action.DurationMs)
                        AdvanceAction(macro);
                    break;

                case MacroActionType.AxisSet:
                    ApplyAxisAction(ref gp, action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.AxisHold:
                    // Timed axis assert (v15): the value is re-written every
                    // frame while the action is current, the ButtonPress
                    // shape. gp is rebuilt per frame, so once the duration
                    // elapses (or an UntilRelease macro stops) the axis
                    // reads released again like a lifted button. The #237
                    // yield gate runs BEFORE the write so the physical
                    // pipeline's value survives when the user moves.
                    if (!AxisWriteYields(in _preMacroGp, action))
                        ApplyAxisHoldAction(ref gp, action);
                    if (actionElapsed >= action.DurationMs)
                        AdvanceAction(macro);
                    break;

                case MacroActionType.AxisAdd:
                    // Relative deflection (#237): summed with the mapped
                    // value every frame while current, the AxisHold
                    // duration shape. No yield gate: relative IS the
                    // compose-with-physical mode.
                    ApplyAxisAddAction(ref gp, action);
                    if (actionElapsed >= action.DurationMs)
                        AdvanceAction(macro);
                    break;

                case MacroActionType.SetChromaColor:
                    // Chroma color (#468): asserted every frame while
                    // current, the AxisHold duration shape, so the color
                    // leaves when the action ends. It paints the Razer
                    // devices assigned to this macro's controller (#494).
                    // The frame's last color goes out after the walk.
                    NoteChromaColor(macro.PadIndex, action.LightbarR, action.LightbarG, action.LightbarB);
                    if (actionElapsed >= action.DurationMs)
                        AdvanceAction(macro);
                    break;

                case MacroActionType.ShowDreamcastScreen:
                    // Dreamcast screen (#469): a single-frame fire like Play
                    // Sound. The screen service plays the pictures on the
                    // Dreamcast pads in Bliss-Box ports that feed this slot,
                    // then hands each port back to its own setting.
                    MacroDreamcastSink(macro.PadIndex, action.DreamcastFrames,
                        action.DreamcastFrameMs, action.DreamcastRepeat);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ShowKeyboardScreen:
                    // Keyboard screens (#519): single-frame fires, the
                    // Dreamcast screen's shape. The screen service plays,
                    // switches, times and pans on its own tick, on the
                    // screens whose rows feed this slot.
                    MacroKeyboardScreenShowSink(macro.PadIndex, action.ScreenKind, action.ScreenOverlayNumber, action.ScreenFrames,
                        action.ScreenFrameMs, action.ScreenRepeat);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.KeyboardScreenMode:
                    MacroKeyboardScreenModeSink(macro.PadIndex, action.ScreenKind, action.ScreenOverlayNumber, action.ScreenMode);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.Stopwatch:
                    MacroStopwatchSink(action.StopwatchAction);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.PanKeyboardScreen:
                    MacroKeyboardScreenPanSink(macro.PadIndex, action.ScreenOverlayNumber, action.PanDirection, action.PanStep);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.AxisScale:
                    // Proportional deflection (#251): multiplies the axis's
                    // current combined value, the AxisAdd shape otherwise.
                    // No yield gate: proportional composes with physical by
                    // construction.
                    ApplyAxisScaleAction(ref gp, action);
                    if (actionElapsed >= action.DurationMs)
                        AdvanceAction(macro);
                    break;

                case MacroActionType.ComboBreak:
                    // #237: park the sequence after this fire; the next
                    // trigger press resumes from the following action.
                    // A trigger that is down on this pass must release first
                    // (the start gate honors AwaitReleaseAfterBreak). One
                    // that is up has released, and the very next pass can
                    // bring its press.
                    macro.ComboResumeIndex = macro.CurrentActionIndex + 1;
                    macro.AwaitReleaseAfterBreak = macro.WasTriggerActive;
                    macro.IsExecuting = false;
                    macro.CurrentActionIndex = 0;
                    ClearAxisYields(macro);
                    break;

                case MacroActionType.MouseWheelTap:
                    // One discrete wheel detent per fire (v15): a single
                    // WHEEL_DELTA tick, horizontal when the action says so.
                    ExecuteMouseWheelTap(action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.MouseNudge:
                    // One fixed-pixel cursor nudge per fire (v16): the
                    // signed delta joins the accumulate-and-flush mouse
                    // lane once, so the injector thread batches it with
                    // whatever else is pending and the poll thread stays
                    // syscall-free.
                    ExecuteMouseNudge(action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.CycleTapList:
                    // Steam's Scroll Wheel List (v16): fire the NEXT step
                    // and advance the per-action index. VC-button / VC-axis
                    // parts assert for the action's DurationMs so a game
                    // poll sees them. Injection parts fire on the first
                    // frame. The executor owns the index advance (wrap /
                    // dead-end rules live there).
                    if (ExecuteCycleTapList(ref gp, action, actionElapsed, recordOverlay: true))
                        AdvanceAction(macro);
                    break;

                case MacroActionType.MouseButtonPress:
                    // One-shot latch, the KeyPress rationale above (M5).
                    if (_pressDownSent.Add(action))
                    {
                        var button = action.MouseButton;
                        action.PressedKeys = null;
                        action.PressedButton = _currentMacroSlotRestricted ? null : button;
                        SendMouseButtonInput(button, down: true);
                    }
                    if (actionElapsed >= action.DurationMs)
                    {
                        ReleasePendingPress(action); // re-arms it for the next pass
                        AdvanceAction(macro);
                    }
                    break;

                case MacroActionType.MouseButtonRelease:
                    SendMouseButtonInput(action.MouseButton, down: false);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ToggleTouchpadOverlay:
                    ToggleTouchpadOverlayRequested = true;
                    PadForge.Services.UiWake.Request();
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ToggleScreenOverlay:
                    RequestScreenOverlayToggle(action.ScreenOverlayNumber);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ToggleCrosshair:
                    RequestCrosshairToggle(action.CrosshairNumber);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ToggleMagnifier:
                    RequestMagnifierToggle();
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ToggleTouchController:
                    RequestTouchControllerToggle();
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ShowTouchControllerPad:
                    RequestTouchControllerPad(action.TouchControllerPadStep, action.TouchControllerPadName);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ProfileShortcut:
                    RunProfileShortcutAction(action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ProblemRecording:
                    RunProblemRecordingAction(action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.LightbarColor:
                {
                    // Single-frame fire — write the override into PSConfig
                    // and advance immediately. The fade (Reactive) or
                    // hold (Sticky) plays out via the synthesizer reading
                    // PSConfig on each subsequent dispatch tick, so the
                    // macro doesn't need to stay "current" while the
                    // lightbar is visibly transitioning.
                    ApplyLightbarColorAction(macro, action);
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.Rumble:
                {
                    // Same single-frame-fire shape as LightbarColor: stamp
                    // the override and advance. The FFB pipeline reads
                    // MacroRumbleOverrides[slot] on each subsequent tick
                    // and combines via max() with the game's rumble.
                    ApplyRumbleAction(macro, action);
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.RumbleStop:
                {
                    int slotIndex = macro.PadIndex;
                    if (slotIndex >= 0 && slotIndex < MaxPads)
                        MacroRumbleOverrides[slotIndex].Clear();
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.RumbleTrigger:
                {
                    // Trigger-channel sibling of Rumble (#102). Stamps the slot's
                    // MacroTriggerRumbleOverrides; the routing pass max-combines it
                    // into the trigger channel on each subsequent tick.
                    ApplyTriggerRumbleAction(macro, action);
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.RumbleTriggerStop:
                {
                    int slotIndex = macro.PadIndex;
                    if (slotIndex >= 0 && slotIndex < MaxPads)
                        MacroTriggerRumbleOverrides[slotIndex].Clear();
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.TriggerEffect:
                {
                    // Single-frame fire like Rumble (#531): hold the
                    // program in the slot's store and advance. The
                    // dispatcher writes it, and its time, the macro's
                    // release or a Stop ends it.
                    ApplyTriggerEffectAction(macro, action);
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.TriggerEffectStop:
                {
                    int slotIndex = macro.PadIndex;
                    if (slotIndex >= 0 && slotIndex < MaxPads)
                        MacroTriggerEffects[slotIndex].Stop(action.TriggerEffectSide);
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.SetKeyColors:
                    // Single-frame fire like Adaptive Trigger Effect (#557):
                    // hold the colors in the slot's store and advance. The
                    // dispatcher paints them, and their time, the macro's
                    // release or a Clear Key Colors ends them.
                    ApplyKeyColorsAction(macro, action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ClearKeyColors:
                    ApplyClearKeyColorsAction(macro, action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.PlaySound:
                {
                    // Single-frame fire like Rumble: hand the file to the
                    // sound service (non-blocking; uncached files decode on
                    // the thread pool) and advance. The macro object is the
                    // loop key so trigger release / SoundStop can stop what
                    // this macro started; looping starts are idempotent per
                    // (macro, file) so an Until-Release list restart can't
                    // stack instances.
                    SoundMacroService.Play(macro.PadIndex, macro,
                        action.SoundFilePath, action.SoundVolume, action.SoundLoop);
                    if (action.SoundLoop) NoteSoundLoop(macro, action.SoundFilePath);
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.SoundStop:
                {
                    SoundMacroService.StopSlot(macro.PadIndex);
                    for (int l = _soundLoops.Count - 1; l >= 0; l--)
                        if (_soundLoops[l].Slot == macro.PadIndex) _soundLoops.RemoveAt(l);
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.LightbarColorClear:
                {
                    int slotIndex = macro.PadIndex;
                    if (slotIndex >= 0 && slotIndex < MaxPads)
                    {
                        // Slot-level fan-out: every per-device config on
                        // the slot clears its override.
                        foreach (var devCfg in EnumerateSlotDeviceConfigs(slotIndex))
                            devCfg.ClearMacroOverride();
                    }
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.LightbarModeSet:
                {
                    int slotIndex = macro.PadIndex;
                    if (slotIndex >= 0 && slotIndex < MaxPads)
                    {
                        // Slot-level fan-out: switch every device's mode
                        // to the action's target. Each device renders
                        // that mode using its OWN per-device config
                        // (its own RGB / palette / decay).
                        foreach (var devCfg in EnumerateSlotDeviceConfigs(slotIndex))
                            ApplyLightbarModeSetMigrated(devCfg, action.LightbarTargetMode);
                    }
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.SwitchLayer:
                {
                    // One-shot layer switch (#377): the macro's own slot,
                    // the #254 identity. The helper validates the mask and
                    // writes the shift runtime with the Latch discipline.
                    int slotIndex = macro.PadIndex;
                    if (slotIndex >= 0 && slotIndex < MaxPads)
                        ApplyMacroLayerSwitch(slotIndex, action.SwitchLayerMask);
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.OpenMenu:
                    // Open Menu (#630) on the macro's own slot. A Switch Layer
                    // step before it has already switched, so the menu can be
                    // one of the new layer.
                    OpenMenuFromMacro(macro.PadIndex, action.OpenMenuId);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.HeadphoneVolumeUp:
                case MacroActionType.HeadphoneVolumeDown:
                {
                    int slotIndex = macro.PadIndex;
                    if (slotIndex >= 0 && slotIndex < MaxPads)
                    {
                        // Slot-level fan-out, the LightbarModeSet pattern:
                        // step every device's configured jack volume. The
                        // dispatcher's change gating turns the edit into a
                        // one-shot AllowHeadphoneVolume write.
                        int delta = action.Type == MacroActionType.HeadphoneVolumeUp
                            ? HeadphoneVolumeMacroStep : -HeadphoneVolumeMacroStep;
                        foreach (var devCfg in EnumerateSlotDeviceConfigs(slotIndex))
                            devCfg.HeadphoneVolume = Math.Clamp(devCfg.HeadphoneVolume + delta, 0, 100);
                    }
                    AdvanceAction(macro);
                    break;
                }


                case MacroActionType.LightbarModeCycle:
                {
                    ApplyLightbarModeCycleAction(macro, action);
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.PointerModeCycle:
                {
                    ApplyPointerModeCycleAction(macro, action);
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.PointerModeSet:
                {
                    ApplyPointerModeSetAction(macro, action);
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.GuideLedBrightness:
                {
                    ApplyGuideLedBrightnessAction(macro, action);
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.SetGyroEngaged:
                    SetGyroEngagedFromMacro(macro, action.SetGyroEngagedMode);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.MouseRecenter:
                {
                    // System-wide cursor write (#108): snap the desktop cursor to
                    // the primary-monitor center on press. centerX = "not Y-only",
                    // centerY = "not X-only", so X+Y recenters both.
                    var m = action.CursorRecenterMode;
                    if (!_currentMacroSlotRestricted)
                        CursorControlService.Active?.RecenterCursor(
                        m != CursorRecenterMode.YOnly, m != CursorRecenterMode.XOnly, _currentMacroCause);
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.MouseFixPosition:
                {
                    // Toggle the sticky cursor pin (#109). The 200 Hz service
                    // thread enforces the target each tick while engaged.
                    if (!_currentMacroSlotRestricted)
                        CursorControlService.Active?.TogglePin(
                        action.CursorPinMode, action.CursorPinX, action.CursorPinY, _currentMacroCause, macro);
                    else
                        LetPointerGo(macro, action);
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.MouseLimitRegion:
                {
                    // Toggle the cursor region clamp (#110). The service keeps the
                    // cursor inside the inset rectangle each tick while engaged.
                    if (!_currentMacroSlotRestricted)
                    {
                        // On and Off name the state outright, which is what an
                        // engage and release pair needs: two flips invert
                        // whenever a leg is delayed, dropped or canceled. Toggle
                        // stays the default, so a hand-authored one-button clamp
                        // is unchanged.
                        var cursor = CursorControlService.Active;
                        if (action.LatchDirection == ViewModels.MacroLatchDirection.Toggle)
                            cursor?.ToggleClamp(action.CursorClampMode,
                                action.CursorClampInsetX, action.CursorClampInsetY,
                                action.CursorClampOffsetX, action.CursorClampOffsetY, _currentMacroCause, macro);
                        else
                            cursor?.SetClamp(action.LatchDirection == ViewModels.MacroLatchDirection.On,
                                action.CursorClampMode,
                                action.CursorClampInsetX, action.CursorClampInsetY,
                                action.CursorClampOffsetX, action.CursorClampOffsetY, _currentMacroCause, macro);
                    }
                    else
                        LetPointerGo(macro, action);
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.MoveMouseToScreenPosition:
                    // System-wide cursor warp (#9): one SetCursorPos to the fixed
                    // target on press. Coord is already clamped on-screen by the
                    // action's MouseX / MouseY setters.
                    if (!_currentMacroSlotRestricted)
                        CursorControlService.Active?.MoveCursorTo(action.MouseX, action.MouseY, _currentMacroCause);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.DisconnectController:
                    ExecuteDisconnectControllerAction(macro, action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.RunProgram:
                    ExecuteRunProgramAction(action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ToggleVcButton:
                    // Write the volatile latch (issue #9 wave 1b, direction
                    // #561). The per-frame latch application in
                    // EvaluateSlotMacros writes the target button while
                    // latched, independent of the macro's execution state, so
                    // the button stays down across trigger releases until a
                    // later fire unlatches.
                    ApplyVcButtonLatchWrite(macro, action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ToggleKey:
                    // Write the volatile key latch (issue #9 wave 1b;
                    // direction audit #2 M4): Toggle flips, the hold-pair
                    // legs Set / Clear.
                    ApplyKeyLatchWrite(macro, action);
                    AdvanceAction(macro);
                    break;

                // v18 latch family: mouse buttons, axis-natured VC targets,
                // and wheel detents write the same volatile latch shape; the
                // per-frame effect lives in ApplyMacroLatches plus the
                // mouse-button reconcile.
                case MacroActionType.ToggleMouseButton:
                    ApplyMouseLatchWrite(macro, action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ToggleVcAxis:
                    action.VcAxisToggleLatched = !action.VcAxisToggleLatched;
                    action.LatchCause = _currentMacroCause;
                    if (action.VcAxisToggleLatched) ResetLatchPulsePhase(action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.AxisSetLatched:
                    // #251 ladder step: SET semantics, not a flip. Clear the
                    // sibling steps on the same axis first so a ladder
                    // REPLACES the value press by press, then latch self.
                    // The latch pass applies the value each frame, parked or
                    // not, which is what makes a combo-break ladder hold.
                    ExecuteAxisSetLatched(macro, action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.AxisLatchRelease:
                    // #251 nullify key: clear axis latches (ladder steps and
                    // axis toggles) for the target, or ALL axes on None,
                    // across every macro the evaluator is walking.
                    ExecuteAxisLatchRelease(action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ToggleWheel:
                    action.WheelToggleLatched = !action.WheelToggleLatched;
                    action.LatchCause = _currentMacroCause;
                    if (action.WheelToggleLatched)
                    {
                        action.RepeatKeyLastFireUtc = DateTime.MinValue;
                        ResetPressureTurboPhase(action);
                    }
                    AdvanceAction(macro);
                    break;

                case MacroActionType.GyroRecenter:
                    ApplyGyroRecenterAction(macro);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.CenterMouseSteering:
                    ApplyCenterMouseSteeringAction(macro);
                    AdvanceAction(macro);
                    break;
            }
        }

        /// <summary>Set Axis (Latched) fire (#251): clears the sibling
        /// ladder steps on the same axis, then latches this step. SET
        /// semantics, so a ladder replaces the value instead of flipping
        /// like Toggle Axis.</summary>
        private static void ExecuteAxisSetLatched(MacroItem macro, MacroAction action)
        {
            var actions = macro.Actions;
            for (int i = 0; i < actions.Count; i++)
            {
                var sib = actions[i];
                if (sib == null || ReferenceEquals(sib, action)) continue;
                // The clear-set matches Release Axis Latches' type list
                // (audit 2026-07-25, C29): the latch pass applies actions
                // in list order with last-write-wins, so a latched Toggle
                // Axis LATER in the list permanently overwrote the ladder
                // step, making it read dead. Both types share the axis
                // latch namespace.
                if ((sib.Type == MacroActionType.AxisSetLatched
                        || sib.Type == MacroActionType.ToggleVcAxis)
                    && sib.AxisTarget == action.AxisTarget)
                    sib.VcAxisToggleLatched = false;
            }
            action.VcAxisToggleLatched = true;
            ResetLatchPulsePhase(action);
        }

        /// <summary>Release Axis Latches fire (#251): clears Set Axis
        /// (Latched) and Toggle Axis latches for the action's axis, or ALL
        /// axes when the target is None, across every macro the current
        /// evaluator call is walking (the slot's full set).</summary>
        private void ExecuteAxisLatchRelease(MacroAction action)
        {
            var all = _evalMacros;
            if (all == null) return;
            for (int m = 0; m < all.Length; m++)
            {
                var mac = all[m];
                if (mac == null) continue;
                var acts = mac.Actions;
                for (int i = 0; i < acts.Count; i++)
                {
                    var a2 = acts[i];
                    if (a2 == null) continue;
                    if (a2.Type != MacroActionType.AxisSetLatched
                        && a2.Type != MacroActionType.ToggleVcAxis) continue;
                    if (action.AxisTarget != MacroAxisTarget.None
                        && a2.AxisTarget != action.AxisTarget) continue;
                    a2.VcAxisToggleLatched = false;
                }
            }
        }

        /// <summary>Arms a latch's turbo phase so a fresh latch starts its
        /// pulse train on the ON half immediately (v18 pulse-while-latched:
        /// MinValue timing plus phase OFF makes the first ApplyMacroLatches
        /// tick flip it ON).</summary>
        private static void ResetLatchPulsePhase(MacroAction action)
        {
            if (!action.PulseWhileLatched) return;
            action.RepeatVcPulseOn = false;
            action.RepeatVcLastToggleUtc = DateTime.MinValue;
            ResetPressureTurboPhase(action);
        }

        /// <summary>Re-arms the pressure-turbo accumulator (#290) wherever
        /// the legacy pulse state resets: MinValue marks a fresh activation,
        /// which fires/flips ON on its first tick.</summary>
        private static void ResetPressureTurboPhase(MacroAction action)
        {
            action.TurboPhase = 0;
            action.TurboLastTickUtc = DateTime.MinValue;
        }

        /// <summary>True while an UntilRelease macro's pending stop sits
        /// inside its release-linger window (translator v22, Steam's
        /// activator delay_end on autofire). Arms the window on the first
        /// released tick; the caller clears
        /// <see cref="MacroItem.ReleaseLingerStartUtc"/> on every
        /// trigger-active tick, which is the re-press cancel.</summary>
        private static bool WithinReleaseLinger(MacroItem macro)
        {
            if (macro.ReleaseLingerMs <= 0) return false;
            var now = DateTime.UtcNow;
            if (macro.ReleaseLingerStartUtc == DateTime.MinValue)
                macro.ReleaseLingerStartUtc = now;
            return (now - macro.ReleaseLingerStartUtc).TotalMilliseconds < macro.ReleaseLingerMs;
        }

        /// <summary>Stops any executing macro that shares the starting
        /// leg's nonzero <see cref="MacroItem.PairId"/> (audit #2 M6). The
        /// materializer's hold pairs are the only PairId authors: the
        /// press leg SETs the latch, the OnRelease twin runs Delay + Clear.
        /// Without the cancel, a re-press during that Delay leaves the
        /// stale Clear in flight and it releases the NEW hold when the
        /// delay elapses. Stopping the twin mid-sequence is the
        /// UntilRelease stop shape: latches stay where they are, and a
        /// press leg the twin left down gets the up it owes.</summary>
        private void CancelExecutingPairTwin(MacroItem[] macros, MacroItem self)
        {
            for (int i = 0; i < macros.Length; i++)
            {
                var twin = macros[i];
                if (twin == null || ReferenceEquals(twin, self)) continue;
                if (twin.PairId != self.PairId || !twin.IsExecuting) continue;
                ReleasePendingPresses(twin);
                twin.IsExecuting = false;
                twin.CurrentActionIndex = 0;
                // #237: a canceled twin's combo state dies with it.
                twin.ComboResumeIndex = 0;
                twin.AwaitReleaseAfterBreak = false;
                twin.RunReleasedFireToCompletion = false;
                ClearAxisYields(twin);
            }
        }

        /// <summary>ToggleKey latch write shared by both dispatch twins
        /// (audit #2 M4): Toggle flips (issue #9 wave 1b behavior), On
        /// sets, Off clears. The per-frame reconcile in EvaluateMacros
        /// sends the actual KeyDown / KeyUp when the desired set changes.
        /// The hold pairs Set on press and Clear on release instead of
        /// flipping, because a two-macro flip decomposition alternates or
        /// sticks; Off also clears the twin's latches, since each leg's
        /// latch state lives on its own action instance and the press
        /// leg's Set is what holds the key down.</summary>
        private void ApplyKeyLatchWrite(MacroItem macro, MacroAction action)
        {
            action.LatchCause = _currentMacroCause;
            switch (action.LatchDirection)
            {
                case MacroLatchDirection.On:
                    // Idempotent: a re-fire (the press leg's UntilRelease
                    // sequence restart) must not restart the pulse train.
                    if (!action.KeyToggleLatched)
                    {
                        action.KeyToggleLatched = true;
                        ResetLatchPulsePhase(action);
                    }
                    break;
                case MacroLatchDirection.Off:
                    action.KeyToggleLatched = false;
                    ClearPairTwinLatches(macro, MacroActionType.ToggleKey);
                    ClearMatchingLatches(macro, action);
                    break;
                default:
                    action.KeyToggleLatched = !action.KeyToggleLatched;
                    if (action.KeyToggleLatched) ResetLatchPulsePhase(action);
                    break;
            }
        }

        /// <summary>ToggleMouseButton twin of
        /// <see cref="ApplyKeyLatchWrite"/> (audit #2 M4), shared by both
        /// dispatch switches. The per-frame mouse-button reconcile sends
        /// the boundary transitions.</summary>
        private void ApplyMouseLatchWrite(MacroItem macro, MacroAction action)
        {
            action.LatchCause = _currentMacroCause;
            switch (action.LatchDirection)
            {
                case MacroLatchDirection.On:
                    if (!action.MouseToggleLatched)
                    {
                        action.MouseToggleLatched = true;
                        ResetLatchPulsePhase(action);
                    }
                    break;
                case MacroLatchDirection.Off:
                    action.MouseToggleLatched = false;
                    ClearPairTwinLatches(macro, MacroActionType.ToggleMouseButton);
                    ClearMatchingLatches(macro, action);
                    break;
                default:
                    action.MouseToggleLatched = !action.MouseToggleLatched;
                    // Arm the turbo phase like every other latch (M3): a
                    // fresh latch must start its pulse train on the ON half.
                    if (action.MouseToggleLatched) ResetLatchPulsePhase(action);
                    break;
            }
        }

        /// <summary>ToggleVcButton twin of <see cref="ApplyKeyLatchWrite"/>
        /// (#561), shared by both dispatch switches. A sequence that holds a
        /// virtual button across other steps sets it here and clears it later,
        /// where flipping would leave each action's own latch set.</summary>
        private void ApplyVcButtonLatchWrite(MacroItem macro, MacroAction action)
        {
            action.LatchCause = _currentMacroCause;
            switch (action.LatchDirection)
            {
                case MacroLatchDirection.On:
                    if (!action.VcToggleLatched)
                    {
                        action.VcToggleLatched = true;
                        ResetLatchPulsePhase(action);
                    }
                    break;
                case MacroLatchDirection.Off:
                    action.VcToggleLatched = false;
                    ClearPairTwinLatches(macro, MacroActionType.ToggleVcButton);
                    ClearMatchingLatches(macro, action);
                    break;
                default:
                    action.VcToggleLatched = !action.VcToggleLatched;
                    if (action.VcToggleLatched) ResetLatchPulsePhase(action);
                    break;
            }
        }

        /// <summary>An Off that names the same output as an On elsewhere
        /// (#561). Each action keeps its own latch, so "key down, wait, key up"
        /// as two actions never released, and neither did a release written as
        /// its own macro. A hold pair's legs reach only their own macro here,
        /// because two pairs holding one key must not release each other. A
        /// macro outside a pair reaches the slot's whole set, as Release Axis
        /// Latches does.</summary>
        private void ClearMatchingLatches(MacroItem macro, MacroAction off)
        {
            var all = _evalMacros;
            if (macro.PairId != 0 || all == null)
            {
                ClearMatchingLatchesIn(macro, off);
                return;
            }
            for (int m = 0; m < all.Length; m++)
            {
                if (all[m] != null) ClearMatchingLatchesIn(all[m], off);
            }
        }

        private static void ClearMatchingLatchesIn(MacroItem macro, MacroAction off)
        {
            var actions = macro.Actions;
            for (int i = 0; i < actions.Count; i++)
            {
                var a = actions[i];
                if (a == null || ReferenceEquals(a, off) || a.Type != off.Type) continue;
                switch (off.Type)
                {
                    case MacroActionType.ToggleKey:
                        if (a.KeyCode == off.KeyCode) a.KeyToggleLatched = false;
                        break;
                    case MacroActionType.ToggleMouseButton:
                        if (a.MouseButton == off.MouseButton) a.MouseToggleLatched = false;
                        break;
                    case MacroActionType.ToggleVcButton:
                        if (a.ButtonFlags == off.ButtonFlags) a.VcToggleLatched = false;
                        break;
                }
            }
        }

        /// <summary>Clears the given latch type on every macro sharing the
        /// firing leg's nonzero PairId (audit #2 M4). The next frame's
        /// desired-set rebuild stops seeing the key / button and the
        /// reconcile sends the release. Sweeps the slot's own snapshot:
        /// hold-pair legs always ride one slot.</summary>
        private void ClearPairTwinLatches(MacroItem self, MacroActionType type)
        {
            if (self.PairId == 0) return;
            int slot = self.PadIndex;
            if ((uint)slot >= (uint)MaxPads) return;
            var macros = MacroSnapshots[slot];
            if (macros == null) return;
            for (int i = 0; i < macros.Length; i++)
            {
                var twin = macros[i];
                if (twin == null || ReferenceEquals(twin, self) || twin.PairId != self.PairId)
                    continue;
                var actions = twin.Actions;
                for (int a = 0; a < actions.Count; a++)
                {
                    var act = actions[a];
                    if (act == null || act.Type != type) continue;
                    if (type == MacroActionType.ToggleKey)
                        act.KeyToggleLatched = false;
                    else if (type == MacroActionType.ToggleVcButton)
                        act.VcToggleLatched = false;
                    else
                        act.MouseToggleLatched = false;
                }
            }
        }

        /// <summary>Resolves a Disconnect Controller action's victims (#162)
        /// and hands the radio I/O to the threadpool. Resolution stays on the
        /// polling thread (dictionary walks only); the IOCTL never runs here
        /// because the polling thread must not block on I/O. Victims are
        /// filtered to online, Bluetooth-pathed devices with a parseable
        /// serial. Unlike the DS4Windows DisconnectBT gate (synced +
        /// !isCharging + ConnectionType.BT), there is NO charging gate here
        /// (see the AddDisconnectCandidate note below for why).</summary>
        private void ExecuteDisconnectControllerAction(MacroItem macro, MacroAction action)
        {
            var targets = new System.Collections.Generic.List<DisconnectTarget>();

            switch (action.DisconnectTarget)
            {
                case MacroDisconnectTarget.SpecificDevice:
                    AddDisconnectCandidate(targets,
                        SettingsManager.FindDeviceByInstanceGuid(action.DisconnectDeviceGuid));
                    break;

                case MacroDisconnectTarget.SlotDevices:
                {
                    var guids = new System.Collections.Generic.List<Guid>();
                    var settings = SettingsManager.UserSettings;
                    if (settings != null)
                    {
                        lock (settings.SyncRoot)
                        {
                            foreach (var us in settings.Items)
                                if (us != null && us.MapTo == macro.PadIndex)
                                    guids.Add(us.InstanceGuid);
                        }
                    }
                    foreach (var g in guids)
                        AddDisconnectCandidate(targets, SettingsManager.FindDeviceByInstanceGuid(g));
                    break;
                }

                case MacroDisconnectTarget.AllDevices:
                {
                    var devices = SettingsManager.UserDevices;
                    if (devices != null)
                    {
                        UserDevice[] snapshot;
                        lock (devices.SyncRoot)
                        {
                            snapshot = new UserDevice[devices.Items.Count];
                            devices.Items.CopyTo(snapshot, 0);
                        }
                        foreach (var ud in snapshot)
                            AddDisconnectCandidate(targets, ud);
                    }
                    break;
                }

                case MacroDisconnectTarget.TriggeringDevice:
                default:
                {
                    var seen = new System.Collections.Generic.HashSet<Guid>();
                    foreach (var entry in macro.GetTriggerInputEntries())
                        if (entry.DeviceGuid != Guid.Empty) seen.Add(entry.DeviceGuid);
                    if (seen.Count == 0 && macro.TriggerDeviceGuid != Guid.Empty)
                        seen.Add(macro.TriggerDeviceGuid); // legacy single-device trigger
                    foreach (var g in seen)
                        AddDisconnectCandidate(targets, SettingsManager.FindDeviceByInstanceGuid(g));
                    break;
                }
            }

            if (targets.Count == 0)
                return; // nothing eligible (USB, or no trigger device)

            DisconnectTarget[] victims = targets.ToArray();
            System.Threading.Tasks.Task.Run(() =>
            {
                foreach (var t in victims)
                    // Resolve the native handle HERE, not at capture time. The
                    // Switch 2 lane writes through it, and the wrapper frees and
                    // zeroes its gamepad on close, which a captured copy does not
                    // follow. A pad that dropped while an earlier victim was being
                    // powered off (devnode cycling and the radio probe both take
                    // seconds) handed the library a dangling pointer. Reading the
                    // live property yields zero after a close, which the lane
                    // treats as no session and falls back to its direct path.
                    PadForge.Common.Input.BluetoothLinkHelper.TryDisconnectDevice(
                        t.VendorId, t.ProductId, t.DevicePath, t.Serial, t.BthInstanceIds,
                        t.Source?.GamepadHandle ?? IntPtr.Zero);
            });
        }

        /// <summary>One disconnect victim (#162): everything the device-aware
        /// dispatch needs, captured on the polling thread.</summary>
        private readonly struct DisconnectTarget
        {
            public readonly ushort VendorId;
            public readonly ushort ProductId;
            public readonly string DevicePath;
            public readonly string Serial;
            public readonly string[] BthInstanceIds;
            /// <summary>The wrapper, not its native pointer. The dispatch runs
            /// off the polling thread, and only the wrapper knows whether its
            /// gamepad is still open by the time the worker gets there.</summary>
            public readonly ISdlInputDevice Source;
            public DisconnectTarget(ushort vid, ushort pid, string path, string serial, string[] bthIds, ISdlInputDevice source)
            { VendorId = vid; ProductId = pid; DevicePath = path; Serial = serial; BthInstanceIds = bthIds; Source = source; }
        }

        /// <summary>Applies the #162 eligibility gates (online, wireless per
        /// IsDisconnectTarget) and captures the disconnect dispatch fields.
        /// No serial gate: the Steam and Xbox lanes work without one, and the
        /// BR/EDR fallback rejects an empty serial itself. No charging gate
        /// either, a deliberate divergence from DS4Windows: a charging pad is
        /// exactly the pad sitting idle within reach of a power-off chord,
        /// and the user's explicit command should be obeyed (hardware round,
        /// 2026-07-02: a plugged-in DualSense was correctly reported charging
        /// and wrongly dropped from every target mode). Disconnecting
        /// Bluetooth does not interrupt charging.</summary>
        private static void AddDisconnectCandidate(
            System.Collections.Generic.List<DisconnectTarget> targets, UserDevice ud)
        {
            if (ud == null || !ud.IsOnline) return;
            if (!PadForge.Common.Input.BluetoothLinkHelper.IsDisconnectTarget(ud.DevicePath, ud.VendorId, ud.ProdId, ud.SerialNumber)) return;
            string link = PadForge.Common.Input.BluetoothLinkHelper.LinkKey(ud.DevicePath, ud.SerialNumber);
            foreach (var t in targets)
                if (PadForge.Common.Input.BluetoothLinkHelper.LinkKey(t.DevicePath, t.Serial) == link) return;
            targets.Add(new DisconnectTarget(ud.VendorId, ud.ProdId, ud.DevicePath,
                ud.SerialNumber ?? string.Empty, ud.HidHideInstanceIds?.ToArray(),
                ud.Device));
        }

        /// <summary>Launches the action's external program (user request). Runs on the
        /// thread pool, NOT the macro/poll thread: ShellExecute can block for
        /// milliseconds and would collapse the poll rate. Fire and forget. The macro
        /// does not wait for exit. A bad path is swallowed so a mistyped command never
        /// tears down the input engine.</summary>
        private static void ExecuteRunProgramAction(MacroAction action)
        {
            string path = action.ProgramPath?.Trim();
            if (string.IsNullOrEmpty(path)) return;
            string args = action.ProgramArgs ?? string.Empty;
            string workDir = action.ProgramWorkingDir?.Trim() ?? string.Empty;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var psi = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = path,
                        Arguments = args,
                        UseShellExecute = true,
                    };
                    if (!string.IsNullOrEmpty(workDir))
                        psi.WorkingDirectory = workDir;
                    PadForge.Common.ShellLaunch.Start(psi);
                }
                catch { /* bad path or blocked launch: the user owns this; never crash the engine */ }
            });
        }

        /// <summary>Enumerates every per-device DeviceSlotConfig
        /// on the slot. Macro lightbar actions are slot-level: a macro
        /// belongs to the slot, not to a device pill, so a macro's color /
        /// mode / clear push uniformly to every assigned device. The
        /// Lighting group follows the picked device pill. A mode
        /// change pushed by a macro re-renders each device using its
        /// own LightbarMode / palette / colors. Falls back to the
        /// anchor slot config when the per-device dictionary hasn't
        /// been wired yet (early startup).</summary>
        private System.Collections.Generic.IEnumerable<DeviceSlotConfig> EnumerateSlotDeviceConfigs(int slotIndex)
        {
            if (slotIndex < 0 || slotIndex >= MaxPads) yield break;
            var perDev = _perDeviceSlotConfigs[slotIndex];
            if (perDev != null && perDev.Count > 0)
            {
                foreach (var kvp in perDev)
                {
                    if (kvp.Value != null) yield return kvp.Value;
                }
                yield break;
            }
            var anchor = _deviceSlotConfigs[slotIndex];
            if (anchor != null) yield return anchor;
        }

        /// <summary>Pushes a LightbarColor action's override into every
        /// per-device PSConfig on the target slot. Resolves the color
        /// source (Fixed / RandomHue / PaletteStep) once and writes the
        /// same RGB + Hold/Fade timing to every device — macro is
        /// slot-level so all assigned devices flash uniformly. Sticky
        /// uses <c>DateTime.MaxValue</c> for the expiry; Reactive uses
        /// now + hold + fade.</summary>
        private void ApplyLightbarColorAction(MacroItem macro, MacroAction action)
        {
            int slotIndex = macro.PadIndex;
            if (slotIndex < 0 || slotIndex >= MaxPads) return;
            // The colors of a controller that is turned off have ended
            // (Step 5), and its macros run on until the interface hands over
            // the ones that can turn a controller on.
            if (!SettingsManager.SlotEnabled[slotIndex] && !CanTurnAControllerOn(macro)) return;

            // Resolve the color ONCE for the whole slot so every device
            // gets the same flash. Sticky always uses Fixed; Reactive resolves
            // by the color source (PaletteStep falls back to the slot's palette
            // when the per-macro palette is empty).
            byte r, g, b;
            if (action.LightbarHoldMode == MacroLightbarHoldMode.Sticky)
            {
                r = action.LightbarR;
                g = action.LightbarG;
                b = action.LightbarB;
            }
            else
            {
                int ci = action.LightbarCycleIndex;
                (r, g, b) = ResolveOverrideLightbarColor(slotIndex, action.LightbarColorSource,
                    action.LightbarR, action.LightbarG, action.LightbarB, action.LightbarPaletteCsv,
                    ref ci, slotPaletteFallback: true);
                action.LightbarCycleIndex = ci;
            }

            DateTime now = DateTime.UtcNow;
            DateTime holdEnd, expiresAt;
            if (action.LightbarHoldMode == MacroLightbarHoldMode.Sticky)
            {
                holdEnd = DateTime.MaxValue;
                expiresAt = DateTime.MaxValue;
            }
            else
            {
                int holdMs = Math.Max(action.LightbarHoldMs, 0);
                int fadeMs = Math.Max(action.LightbarFadeMs, 0);
                // Force at least 1 ms so the override registers as active
                // — Hold=0/Fade=0 would otherwise expire on the same tick.
                if (holdMs == 0 && fadeMs == 0) holdMs = 1;
                holdEnd = now.AddMilliseconds(holdMs);
                expiresAt = holdEnd.AddMilliseconds(fadeMs);
            }

            // Slot-level fan-out: every per-device PSConfig gets the
            // same color and timing. Devices that aren't assigned to a
            // physical Sony device still receive the override write —
            // harmless, the dispatcher's device loop only writes to
            // online Sony devices.
            foreach (var psCfg in EnumerateSlotDeviceConfigs(slotIndex))
            {
                psCfg.MacroOverrideR = r;
                psCfg.MacroOverrideG = g;
                psCfg.MacroOverrideB = b;
                psCfg.MacroOverrideHoldMode = action.LightbarHoldMode;
                psCfg.MacroOverrideHolder = action.LightbarHoldMode == MacroLightbarHoldMode.Sticky ? macro : null;
                psCfg.MacroOverrideStartUtc = now;
                psCfg.MacroOverrideHoldEndUtc = holdEnd;
                psCfg.MacroOverrideExpiresAtUtc = expiresAt;
            }
        }

        /// <summary>Resolves the RGB for an override lightbar fire from a color source,
        /// shared by the macro lightbar action and the steering-lock lightbar cue. Fixed →
        /// the given RGB; RandomHue → a fresh random hue; PaletteStep → the next entry of
        /// <paramref name="paletteCsv"/>, advancing <paramref name="cycleIndex"/>. When the
        /// palette is empty: macros (<paramref name="slotPaletteFallback"/> = true) fall back
        /// to the slot's Lighting group palette. A dedicated palette (steering) does not. It
        /// resolves to off so the empty selection is visibly inert.</summary>
        private (byte r, byte g, byte b) ResolveOverrideLightbarColor(
            int slotIndex, MacroLightbarColorSource source,
            byte fr, byte fg, byte fb, string paletteCsv, ref int cycleIndex, bool slotPaletteFallback)
        {
            if (source == MacroLightbarColorSource.RandomHue)
            {
                int h = _macroLightbarRng.Next(0, 360);
                HsvToRgb(h, 1.0, 1.0, out byte rr, out byte gg, out byte bb);
                return (rr, gg, bb);
            }
            if (source == MacroLightbarColorSource.PaletteStep)
            {
                var palette = ParseMacroPaletteCsv(paletteCsv);
                if (palette.Length == 0 && slotPaletteFallback)
                {
                    foreach (var devCfg in EnumerateSlotDeviceConfigs(slotIndex))
                    {
                        palette = devCfg.SnapshotLightbarPalette();
                        if (palette.Length > 0) break;
                    }
                }
                if (palette.Length > 0)
                {
                    int idx = (cycleIndex % palette.Length + palette.Length) % palette.Length;
                    var entry = palette[idx];
                    cycleIndex = idx + 1;
                    return (entry.R, entry.G, entry.B);
                }
                return (0, 0, 0);
            }
            return (fr, fg, fb); // Fixed
        }

        /// <summary>Pushes a Rumble action's override into the slot's
        /// <see cref="MacroRumbleOverride"/>. Reactive holds use the
        /// action's <c>RumbleHoldMs</c> + <c>RumbleFadeMs</c> for the
        /// hold + decay-fade window; Sticky holds latch at full strength
        /// until a <see cref="MacroActionType.RumbleStop"/> action runs.
        /// Both motors are scaled per <c>RumbleStrengthLeft/Right</c>
        /// (0..100 percent).</summary>
        private void ApplyRumbleAction(MacroItem macro, MacroAction action)
        {
            int slotIndex = macro.PadIndex;
            if (slotIndex < 0 || slotIndex >= MaxPads) return;

            byte left = (byte)Math.Clamp(action.RumbleStrengthLeft, 0, 100);
            byte right = (byte)Math.Clamp(action.RumbleStrengthRight, 0, 100);
            var ovr = MacroRumbleOverrides[slotIndex];

            if (action.RumbleHoldMode == MacroRumbleHoldMode.Sticky)
            {
                ovr.FireSticky(left, right, macro);
            }
            else
            {
                int holdMs = Math.Max(action.RumbleHoldMs, 0);
                int fadeMs = Math.Max(action.RumbleFadeMs, 0);
                // Mirror the lightbar Reactive minimum-1ms guard so a
                // Hold=0 / Fade=0 pulse still registers active for at
                // least one tick.
                if (holdMs == 0 && fadeMs == 0) holdMs = 1;
                ovr.FireReactive(left, right, holdMs, fadeMs);
            }
        }

        /// <summary>Trigger-channel sibling of <see cref="ApplyRumbleAction"/>
        /// (issue #102). Pushes the action's strength / hold-mode / duration into
        /// the slot's <see cref="MacroTriggerRumbleOverrides"/>, which the routing
        /// pass max-combines into the trigger channel. Reuses the same
        /// <c>RumbleStrengthLeft/Right</c> and hold fields (an action is either a
        /// main-motor or trigger rumble, never both).</summary>
        private void ApplyTriggerRumbleAction(MacroItem macro, MacroAction action)
        {
            int slotIndex = macro.PadIndex;
            if (slotIndex < 0 || slotIndex >= MaxPads) return;

            byte left = (byte)Math.Clamp(action.RumbleStrengthLeft, 0, 100);
            byte right = (byte)Math.Clamp(action.RumbleStrengthRight, 0, 100);
            var ovr = MacroTriggerRumbleOverrides[slotIndex];

            if (action.RumbleHoldMode == MacroRumbleHoldMode.Sticky)
            {
                ovr.FireSticky(left, right, macro);
            }
            else
            {
                int holdMs = Math.Max(action.RumbleHoldMs, 0);
                int fadeMs = Math.Max(action.RumbleFadeMs, 0);
                if (holdMs == 0 && fadeMs == 0) holdMs = 1;
                ovr.FireReactive(left, right, holdMs, fadeMs);
            }
        }

        /// <summary>Plays an Adaptive Trigger Effect action (#531): the
        /// #529 encoder's block for the action's effect and values, held on
        /// the slot for its time, until the macro's trigger releases, or
        /// until a Stop. Values the encoder refuses (an end zone not past its
        /// start) play nothing, and the editor says so.</summary>
        private void ApplyTriggerEffectAction(MacroItem macro, MacroAction action)
        {
            int slotIndex = macro.PadIndex;
            if (slotIndex < 0 || slotIndex >= MaxPads) return;
            var block = ViewModels.TriggerEffectCatalog.Encode(action.TriggerEffectMode, action.TriggerEffectValues);
            if (block == null) return;
            long until = action.TriggerEffectHold == ViewModels.MacroTriggerEffectHold.Duration
                ? Environment.TickCount64 + Math.Max(1, action.TriggerEffectMs)
                : long.MaxValue;
            object owner = action.TriggerEffectHold == ViewModels.MacroTriggerEffectHold.UntilRelease ? macro : null;
            MacroTriggerEffects[slotIndex].Play(block, action.TriggerEffectSide, until, owner, macro);
        }

        /// <summary>Ends the effects a macro holds until its trigger
        /// releases, its key colors among them (#557). One volatile read
        /// each while it holds none.</summary>
        private void ReleaseHeldTriggerEffects(MacroItem macro)
        {
            int slotIndex = macro.PadIndex;
            if (slotIndex < 0 || slotIndex >= MaxPads) return;
            var held = MacroTriggerEffects[slotIndex];
            if (held.AnyOwned) held.ReleaseOwner(macro);
            var colors = MacroKeyColors[slotIndex];
            if (colors.AnyOwned) colors.ReleaseOwner(macro);
        }

        /// <summary>Set Key Colors (#557): the action's lights, color, style
        /// and other lights, held on the slot for its time, until the
        /// macro's trigger releases, or until a Clear Key Colors. An action
        /// that names no light plays nothing.</summary>
        private void ApplyKeyColorsAction(MacroItem macro, MacroAction action)
        {
            int slotIndex = macro.PadIndex;
            if (slotIndex < 0 || slotIndex >= MaxPads) return;
            var targets = action.KeyColorTargetsParsed;
            if (targets.Length == 0) return;
            long now = Environment.TickCount64;
            var hold = action.EffectiveKeyColorHold;
            long until = hold == ViewModels.MacroKeyColorHold.Duration ? now + Math.Max(1, action.KeyColorMs) : long.MaxValue;
            object owner = hold == ViewModels.MacroKeyColorHold.UntilRelease ? macro : null;
            MacroKeyColors[slotIndex].Play(action, targets,
                (action.LightbarR << 16) | (action.LightbarG << 8) | action.LightbarB,
                action.KeyColorStyle, action.KeyColorRest,
                (action.KeyRestR << 16) | (action.KeyRestG << 8) | action.KeyRestB,
                now, until, owner, macro);
        }

        /// <summary>Clear Key Colors (#557): ends the key colors running on
        /// the slot that light one of the action's lights, or all of them
        /// when it names none.</summary>
        private void ApplyClearKeyColorsAction(MacroItem macro, MacroAction action)
        {
            int slotIndex = macro.PadIndex;
            if (slotIndex < 0 || slotIndex >= MaxPads) return;
            var colors = MacroKeyColors[slotIndex];
            if (colors.Any) colors.Clear(action.KeyColorTargetsParsed);
        }

        /// <summary>Parses "RRGGBB,RRGGBB,..." into palette entries.
        /// Mirrors <c>MacroAction.ParsePaletteCsv</c>; kept here so the
        /// Step 4b dispatch path doesn't reach into MacroAction's private
        /// parser.</summary>
        private static LightbarPaletteEntry[] ParseMacroPaletteCsv(string csv)
        {
            if (string.IsNullOrWhiteSpace(csv)) return Array.Empty<LightbarPaletteEntry>();
            var list = new System.Collections.Generic.List<LightbarPaletteEntry>();
            foreach (var raw in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (raw.Length != 6) continue;
                if (byte.TryParse(raw.AsSpan(0, 2), System.Globalization.NumberStyles.HexNumber, null, out var r)
                 && byte.TryParse(raw.AsSpan(2, 2), System.Globalization.NumberStyles.HexNumber, null, out var g)
                 && byte.TryParse(raw.AsSpan(4, 2), System.Globalization.NumberStyles.HexNumber, null, out var b))
                {
                    list.Add(new LightbarPaletteEntry { R = r, G = g, B = b });
                }
            }
            return list.ToArray();
        }

        /// <summary>PointerModeCycle applier hook (issue #203). InputService
        /// points this at a dispatcher hop that writes the target mode into
        /// every IR device's PadSetting on the slot, updates the Pointer group
        /// VM, and marks settings dirty. The write happens ON THE DISPATCHER
        /// deliberately: the 30 Hz UI tick copies the VM's PointerMode over
        /// PadSetting (SaveViewModelToPadSetting), so a poll-thread write
        /// here could be reverted by a tick already mid-execution. Keeping
        /// both writers on the dispatcher serializes them. The lightbar
        /// sibling has no such seam because it mutates reference-shared
        /// DeviceSlotConfig objects.</summary>
        internal static Action<int, string> PointerModeCycleApply;

        /// <summary>Advances the action's pointer-mode cycle (issue #203)
        /// and hands the target mode to
        /// <see cref="PointerModeCycleApply"/> for the dispatcher-side
        /// write. Advancing the volatile index here keeps the cycle
        /// deterministic even when fires outpace the dispatcher.</summary>
        private void ApplyPointerModeCycleAction(MacroItem macro, MacroAction action)
        {
            int slotIndex = macro.PadIndex;
            if (slotIndex < 0 || slotIndex >= MaxPads) return;

            var modes = action.ParsedPointerCycleModes();
            if (modes.Length == 0) return;

            int idx = ((action.PointerCycleIndex % modes.Length) + modes.Length) % modes.Length;
            action.PointerCycleIndex = idx + 1;
            PointerModeCycleApply?.Invoke(slotIndex, modes[idx]);
        }

        /// <summary>Writes one fixed pointer mode through the same
        /// dispatcher-side apply as the cycle action (issue #203
        /// follow-up): the delegate is mode-agnostic, so the set action
        /// is pure target selection.</summary>
        private void ApplyPointerModeSetAction(MacroItem macro, MacroAction action)
        {
            int slotIndex = macro.PadIndex;
            if (slotIndex < 0 || slotIndex >= MaxPads) return;

            PointerModeCycleApply?.Invoke(slotIndex, action.NormalizedPointerSetMode());
        }

        /// <summary>Hands a macro Guide LED brightness write (#209) to the
        /// app layer: (slot index, percent 0-100). The delegate walks the
        /// slot's mapped devices on the dispatcher and routes each through
        /// the Xbox GIP writer or the Steam home-LED hint. The write is
        /// transient, never persisted into DeviceSlotConfig, so a
        /// flash-on-engage macro doesn't dirty settings on every fire.</summary>
        internal static Action<int, int> GuideLedApply;

        /// <summary>Fires the slot-level Guide LED brightness apply for a
        /// GuideLedBrightness action (#209), the LED sibling of
        /// <see cref="ApplyPointerModeSetAction"/>.</summary>
        private void ApplyGuideLedBrightnessAction(MacroItem macro, MacroAction action)
        {
            int slotIndex = macro.PadIndex;
            if (slotIndex < 0 || slotIndex >= MaxPads) return;

            GuideLedApply?.Invoke(slotIndex, action.GuideLedPercent);
        }

        /// <summary>App-layer hop for the GyroRecenter action's gravity
        /// re-seed (issue #9 wave 1b, B-18): (slot index). InputService
        /// points this at a handler that drops the per-device gravity
        /// low-pass entries for every device mapped to the slot, so the
        /// estimator re-seeds from the instantaneous accelerometer sample on
        /// its next tick (the same fast-converge path a fresh connect takes).
        /// Invoked SYNCHRONOUSLY on the polling thread; the handler must only
        /// touch state guarded by its own lock.</summary>
        internal static Action<int> GyroRecenterApply;

        /// <summary>Executes a GyroRecenter action (issue #9 wave 1b, B-18):
        /// zeroes every accumulated gyro-aim reference the slot holds. The
        /// engine-side resets run inline because those caches are polling-
        /// thread-only (this IS the polling thread); the gravity estimator
        /// lives in the app layer behind a lock and rides the
        /// <see cref="GyroRecenterApply"/> hook. Concretely:
        /// SourceCoercion's dual-threshold smoothing window + EMA rate
        /// history for the slot, the slot runtime's captured MotionLean
        /// neutral orientation (re-captured from the next real gravity
        /// sample), and the app-side gravity filter re-seed.</summary>
        private void ApplyGyroRecenterAction(MacroItem macro)
        {
            int slotIndex = macro.PadIndex;
            if (slotIndex < 0 || slotIndex >= MaxPads) return;

            PadForge.Engine.Common.Mapping.SourceCoercion.ResetGyroAimStateForSlot(slotIndex);
            GetSlotSourceKindRuntime(slotIndex)?.ResetMotionNeutral();
            GyroRecenterApply?.Invoke(slotIndex);
            // The Motion Pitch, Yaw and Roll rows' turn returns to level, or
            // to the real controller's attitude when one is mapped (#475).
            // The motion stage runs after this pass, so it lands this poll.
            RequestMotionRowsLevel(slotIndex);
        }

        /// <summary>Executes a CenterMouseSteering action (#600): every
        /// wheel the slot's "Mouse Travel" inputs hold goes back to center.
        /// The reset runs inline, as GyroRecenter's engine-side resets do:
        /// the wheels are the slot runtime's and only the polling thread
        /// writes them, which this is. The mapping pass of this poll has
        /// run, so the mouse steers from center on the next one.</summary>
        private void ApplyCenterMouseSteeringAction(MacroItem macro)
        {
            int slotIndex = macro.PadIndex;
            if (slotIndex < 0 || slotIndex >= MaxPads) return;

            GetSlotSourceKindRuntime(slotIndex)?.CenterMouseTravel();
        }

        /// <summary>Advances the action's cycle position and writes the
        /// resulting <c>LightbarMode</c> into every per-device PSConfig
        /// on the slot. Slot-level fan-out: every assigned device
        /// switches to the same mode in lockstep, then renders that
        /// mode using its own per-device LightbarRed/G/B / palette /
        /// decay. No-op when the action's cycle list is empty.</summary>
        private void ApplyLightbarModeCycleAction(MacroItem macro, MacroAction action)
        {
            int slotIndex = macro.PadIndex;
            if (slotIndex < 0 || slotIndex >= MaxPads) return;

            var modes = action.ParsedCycleModes();
            if (modes.Length == 0) return;

            int idx = ((action.LightbarCycleIndex % modes.Length) + modes.Length) % modes.Length;
            LightbarMode target = modes[idx];
            foreach (var psCfg in EnumerateSlotDeviceConfigs(slotIndex))
                // Through the same conversion the Set action uses. The default
                // cycle list carries the legacy input-reactive values, and
                // writing one straight into the mode parked the config in a
                // pre-4.0 shape the loader migrates on the next read: the same
                // cycle step rendered one way live and another way after a
                // restart, and the legacy fixed base flashed the base color
                // where the overlay reads the reactive one.
                ApplyLightbarModeSetMigrated(psCfg, target);
            action.LightbarCycleIndex = idx + 1;
        }

        // RNG for the RandomHue color source. Shared across slots —
        // the cost is one Next(0,360) per macro fire which is trivial.
        private static readonly Random _macroLightbarRng = new Random();

        /// <summary>HSV → RGB. Matches the converter in
        /// <see cref="UserEffectsDispatcher"/> so a Reactive RandomHue
        /// macro flash uses the same color distribution as the
        /// existing InputReactive lightbar mode.</summary>
        private static void HsvToRgb(double h, double s, double v, out byte r, out byte g, out byte b)
        {
            h = ((h % 360) + 360) % 360;
            double c = v * s;
            double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
            double m = v - c;
            double rp, gp, bp;
            if (h < 60)       { rp = c; gp = x; bp = 0; }
            else if (h < 120) { rp = x; gp = c; bp = 0; }
            else if (h < 180) { rp = 0; gp = c; bp = x; }
            else if (h < 240) { rp = 0; gp = x; bp = c; }
            else if (h < 300) { rp = x; gp = 0; bp = c; }
            else              { rp = c; gp = 0; bp = x; }
            r = (byte)Math.Round((rp + m) * 255);
            g = (byte)Math.Round((gp + m) * 255);
            b = (byte)Math.Round((bp + m) * 255);
        }

        /// <summary>Resets mouse accumulators on all actions when a macro
        /// starts/restarts. Instance method because the press fired-latch
        /// set lives on the manager (see <see cref="_pressDownSent"/>).</summary>
        private void ResetMouseAccumulators(MacroItem macro)
        {
            foreach (var action in macro.Actions)
            {
                action.MouseAccumulator = 0f;
                // Press fired-latch (M5): a run interrupted between a press
                // leg's Down and its DurationMs must re-arm, or the restart
                // would skip the Down entirely.
                _pressDownSent.Remove(action);
                // TextBlock emission cursor rides the same lifecycle: a run
                // interrupted mid-string (trigger released on an Until-Release
                // macro) must start over from the first character, never
                // resume from where it stopped.
                action.TextEmitCursor = 0;
                // RepeatVcButtonWhileHeld phase rides it too (issue #9 wave
                // 1b): each fresh hold starts at the ON phase immediately
                // (MinValue flips on the first tick) instead of resuming
                // mid-wave from the previous hold.
                action.RepeatVcLastToggleUtc = DateTime.MinValue;
                action.RepeatVcPulseOn = false;
                ResetPressureTurboPhase(action);
                // CycleTapList injection latch (v16): a run interrupted
                // mid-hold must not swallow the next fire's one-shot
                // parts. The cycle POSITION deliberately survives (that
                // is the whole primitive). Only the latch re-arms.
                action.CycleInjectionFired = false;
            }
        }

        /// <summary>
        /// Advances to the next action in the macro sequence.
        /// </summary>
        private static void AdvanceAction(MacroItem macro)
        {
            // #237: leaving an action re-arms its yield latch so the next
            // activation starts un-yielded.
            if (macro.CurrentActionIndex >= 0 && macro.CurrentActionIndex < macro.Actions.Count)
                _axisYielded.Remove(macro.Actions[macro.CurrentActionIndex]);
            macro.CurrentActionIndex++;
            macro.ActionStartTime = DateTime.UtcNow;
        }

        /// <summary>
        /// Applies an AxisSet action to the gamepad. Sticks take AxisValue as the
        /// signed stick value. Triggers read it on the PULL scale (0..32767 =
        /// 0..100%), the same as every other trigger write here, so the percent
        /// the editor shows lands the same pull on every slot type. A button
        /// pressure target (#530) reads the same pull scale as a pressure.
        /// </summary>
        private void ApplyAxisAction(ref Gamepad gp, MacroAction action)
        {
            int pressureIndex = action.AxisTarget.PressureIndex();
            if (pressureIndex >= 0)
            {
                WritePressure(ref gp, pressureIndex, PressureFromPull(action.AxisValue));
                return;
            }
            switch (action.AxisTarget)
            {
                case MacroAxisTarget.LeftStickX:
                    gp.ThumbLX = action.AxisValue;
                    break;
                case MacroAxisTarget.LeftStickY:
                    gp.ThumbLY = action.AxisValue;
                    break;
                case MacroAxisTarget.RightStickX:
                    gp.ThumbRX = action.AxisValue;
                    break;
                case MacroAxisTarget.RightStickY:
                    gp.ThumbRY = action.AxisValue;
                    break;
                case MacroAxisTarget.LeftTrigger:
                    gp.LeftTrigger = TriggerPullFromAxisValue(action.AxisValue);
                    break;
                case MacroAxisTarget.RightTrigger:
                    gp.RightTrigger = TriggerPullFromAxisValue(action.AxisValue);
                    break;
            }
        }

        /// <summary>
        /// Applies an AxisHold action to the gamepad (v15). Sticks share
        /// AxisSet's signed-short write. Triggers read AxisValue on the
        /// PULL scale (0..32767 = 0..100%) and double it onto the 0..65535
        /// output so a full pull is expressible, the same as AxisSet. A
        /// button pressure target goes through AxisSet's write.
        /// </summary>
        private void ApplyAxisHoldAction(ref Gamepad gp, MacroAction action)
        {
            switch (action.AxisTarget)
            {
                case MacroAxisTarget.LeftTrigger:
                    gp.LeftTrigger = TriggerPullFromAxisValue(action.AxisValue);
                    break;
                case MacroAxisTarget.RightTrigger:
                    gp.RightTrigger = TriggerPullFromAxisValue(action.AxisValue);
                    break;
                default:
                    ApplyAxisAction(ref gp, action);
                    break;
            }
        }

        /// <summary>0..32767 pull scale to the 0..65535 trigger output;
        /// 32767 maps exactly to 65535 (full pull).</summary>
        private static ushort TriggerPullFromAxisValue(short value)
        {
            if (value <= 0) return 0;
            int scaled = value * 2 + 1;
            return (ushort)Math.Min(scaled, 65535);
        }

        // ── Button pressure targets (#530) ──
        //
        // The two virtual DualShock 3 presets send how hard ten buttons
        // are pressed (discussion #476). A pressure target writes the press
        // and the pressure together: above 0 presses the button at that
        // pressure and 0 releases it. PCSX2 reads any pressure above 0 as a
        // press and sets the press from it (PadDualshock2::Set), and
        // HIDMaestro sends a pressed button at pressure 0 as fully pressed
        // (HMGamepadState's pressure rule), so 0 can only mean released.

        /// <summary>~12.5% of a full press, the trigger yield's share.</summary>
        private const int YieldPressureThreshold = 32;

        /// <summary>The Gamepad button a pressure rides, in
        /// ButtonPressureState order.</summary>
        internal static ushort PressureButtonBit(int index) => index switch
        {
            0 => Gamepad.A,
            1 => Gamepad.B,
            2 => Gamepad.X,
            3 => Gamepad.Y,
            4 => Gamepad.LEFT_SHOULDER,
            5 => Gamepad.RIGHT_SHOULDER,
            6 => Gamepad.DPAD_UP,
            7 => Gamepad.DPAD_DOWN,
            8 => Gamepad.DPAD_LEFT,
            9 => Gamepad.DPAD_RIGHT,
            _ => 0,
        };

        /// <summary>The pull scale (0..32767 = 0..100%) as a pressure, 0 to
        /// 255, rounded. Any pull above 0 is at least 1, PressureByte's
        /// rule, so a light press never rounds to a release.</summary>
        internal static int PressureFromPull(int value)
        {
            if (value <= 0) return 0;
            return Math.Clamp((value * 255 + 16383) / 32767, 1, 255);
        }

        /// <summary>What a button's pressure is now: its pressure while
        /// pressed, 255 for a press with no pressure behind it (a digital
        /// press, which HIDMaestro sends at full strength), 0 while
        /// released.</summary>
        internal static int CurrentPressure(in Gamepad gp,
            in PadForge.Engine.Common.ButtonPressureState pressure, int index)
        {
            if ((gp.Buttons & PressureButtonBit(index)) == 0) return 0;
            byte p = pressure[index];
            return p == 0 ? 255 : p;
        }

        /// <summary>Writes a button pressure and its press. The pass's output
        /// overlay follows the bit, as ButtonPress and ButtonRelease keep it,
        /// so a consumed trigger cannot erase the press and the pass's last
        /// write stands. Nothing outside the three-argument evaluator.</summary>
        private void WritePressure(ref Gamepad gp, int index, int value)
        {
            if (!_macroPressureLive) return;
            ushort bit = PressureButtonBit(index);
            if (bit == 0) return;
            byte v = (byte)Math.Clamp(value, 0, 255);
            _macroPressure[index] = v;
            if (v > 0)
            {
                gp.Buttons |= bit;
                _macroPassOutputButtons |= bit;
            }
            else
            {
                gp.Buttons &= (ushort)~bit;
                _macroPassOutputButtons &= (ushort)~bit;
            }
        }

        // ── #237 absolute-deflection yield (reWASD "Absolute deflection") ──
        //
        // Actions whose write is currently suppressed because the physical
        // input moved their target past the yield threshold. LATCHED for
        // the remainder of the activation ("the combo will go back to
        // zero, and now your stick will have a higher priority"), cleared
        // when the action advances, the macro stops, or the engine stops.
        private static readonly HashSet<MacroAction> _axisYielded = new();

        /// <summary>~12.5% stick deflection: above any sane deadzone's
        /// noise floor, low enough that a deliberate push always yields.</summary>
        private const int YieldStickThreshold = 4096;

        /// <summary>~12.5% trigger pull on the 0..65535 output scale.</summary>
        private const int YieldTriggerThreshold = 8192;

        /// <summary>True when this frame's macro write must be suppressed:
        /// the action opts in via <see cref="MacroAction.AxisYieldToPhysical"/>
        /// and the target's ALREADY-MAPPED value (the physical pipeline's
        /// result, present in <paramref name="gp"/> because Step 4b runs
        /// after the mapping steps) exceeds the yield threshold, or did at
        /// any earlier frame of this activation (latched). A button pressure
        /// target (#530) measures the pressure from before the pass.</summary>
        private bool AxisWriteYields(in Gamepad gp, MacroAction action)
        {
            if (!action.AxisYieldToPhysical) return false;
            if (_axisYielded.Contains(action)) return true;
            int pressureIndex = action.AxisTarget.PressureIndex();
            bool moved = pressureIndex >= 0
                ? CurrentPressure(in gp, in _preMacroPressure, pressureIndex) > YieldPressureThreshold
                : action.AxisTarget switch
                {
                    MacroAxisTarget.LeftStickX => Math.Abs((int)gp.ThumbLX) > YieldStickThreshold,
                    MacroAxisTarget.LeftStickY => Math.Abs((int)gp.ThumbLY) > YieldStickThreshold,
                    MacroAxisTarget.RightStickX => Math.Abs((int)gp.ThumbRX) > YieldStickThreshold,
                    MacroAxisTarget.RightStickY => Math.Abs((int)gp.ThumbRY) > YieldStickThreshold,
                    MacroAxisTarget.LeftTrigger => gp.LeftTrigger > YieldTriggerThreshold,
                    MacroAxisTarget.RightTrigger => gp.RightTrigger > YieldTriggerThreshold,
                    _ => false,
                };
            if (moved) _axisYielded.Add(action);
            return moved;
        }

        /// <summary>Extended twin of <see cref="AxisWriteYields"/>. Raw
        /// yield check against the per-tick entry snapshot (see
        /// _preMacroRawAxes): earlier macros' writes this frame are never
        /// mistaken for physical input.</summary>
        private bool AxisWriteYieldsRawValueAt(int axisIndex, MacroAction action)
        {
            if (axisIndex < 0 || axisIndex >= _preMacroRawAxes.Length) return false;
            return AxisWriteYieldsRawValue(action, _preMacroRawAxes[axisIndex]);
        }

        /// <summary>Value-based core of the raw yield test, shared with the
        /// pre-latch snapshot path. Extended TRIGGER channels rest at
        /// short.MinValue (the signed word frame,
        /// Step3.UpdateOutputStates.cs:~1324), so deflection is measured
        /// from that rest point; sticks rest at 0 and keep the plain
        /// magnitude test. Without the split, |rest| = 32768
        /// instant-latched the yield on every trigger activation.</summary>
        private static bool AxisWriteYieldsRawValue(MacroAction action, short value)
        {
            if (!action.AxisYieldToPhysical) return false;
            if (_axisYielded.Contains(action)) return true;
            bool isTrigger = action.AxisTarget == MacroAxisTarget.LeftTrigger
                || action.AxisTarget == MacroAxisTarget.RightTrigger;
            // Deflection-from-rest is already on the same 0..65535 span
            // the Gamepad path compares (audit: the earlier *2 conflated
            // the AxisAdd pull scale with this normalized span and made
            // the raw yield trip at 25% instead of 12.5%).
            bool moved = isTrigger
                ? value + 32768 > YieldTriggerThreshold
                : Math.Abs((int)value) > YieldStickThreshold;
            if (moved) _axisYielded.Add(action);
            return moved;
        }

        /// <summary>Re-arms every yield latch of the macro's actions (macro
        /// stopped, completed, or was canceled).</summary>
        private static void ClearAxisYields(MacroItem macro)
        {
            if (_axisYielded.Count == 0 || macro?.Actions == null) return;
            for (int i = 0; i < macro.Actions.Count; i++)
                _axisYielded.Remove(macro.Actions[i]);
        }

        /// <summary>Relative axis deflection (#237, reWASD "Relative
        /// deflection"): ADDS the signed value onto whatever the mapping
        /// pipeline already wrote, clamped to the target's range. Sticks
        /// add in the signed short frame; triggers add on the pull scale
        /// (AxisValue 32767 = +100% pull, negative subtracts). A button
        /// pressure target (#530) adds onto its current pressure, a digital
        /// press counting as full.</summary>
        private void ApplyAxisAddAction(ref Gamepad gp, MacroAction action)
        {
            int pressureIndex = action.AxisTarget.PressureIndex();
            if (pressureIndex >= 0)
            {
                int add = (int)Math.Round(action.AxisValue * 255.0 / 32767.0);
                WritePressure(ref gp, pressureIndex,
                    Math.Clamp(CurrentPressure(in gp, in _macroPressure, pressureIndex) + add, 0, 255));
                return;
            }
            switch (action.AxisTarget)
            {
                case MacroAxisTarget.LeftStickX:
                    gp.ThumbLX = (short)Math.Clamp(gp.ThumbLX + action.AxisValue, short.MinValue, short.MaxValue);
                    break;
                case MacroAxisTarget.LeftStickY:
                    gp.ThumbLY = (short)Math.Clamp(gp.ThumbLY + action.AxisValue, short.MinValue, short.MaxValue);
                    break;
                case MacroAxisTarget.RightStickX:
                    gp.ThumbRX = (short)Math.Clamp(gp.ThumbRX + action.AxisValue, short.MinValue, short.MaxValue);
                    break;
                case MacroAxisTarget.RightStickY:
                    gp.ThumbRY = (short)Math.Clamp(gp.ThumbRY + action.AxisValue, short.MinValue, short.MaxValue);
                    break;
                case MacroAxisTarget.LeftTrigger:
                    gp.LeftTrigger = (ushort)Math.Clamp(gp.LeftTrigger + action.AxisValue * 2, 0, 65535);
                    break;
                case MacroAxisTarget.RightTrigger:
                    gp.RightTrigger = (ushort)Math.Clamp(gp.RightTrigger + action.AxisValue * 2, 0, 65535);
                    break;
            }
        }

        /// <summary>Proportional deflection (#251): scales the axis's
        /// current combined value by (1 + AxisValue/32767). -50% halves,
        /// +50% amplifies half again, -100% zeroes, clamped to full scale.
        /// Triggers scale their unsigned pull directly; sticks scale the
        /// signed deflection, so direction is preserved. A button pressure
        /// target (#530) scales its current pressure, a digital press
        /// counting as full, the job PCSX2's Pressure Modifier does
        /// (PadDualshock2::Set). A pressed button scaled by any factor above
        /// 0 stays pressed, at 1 at the least, because 0 would release it.</summary>
        private void ApplyAxisScaleAction(ref Gamepad gp, MacroAction action)
        {
            double factor = 1.0 + action.AxisValue / 32767.0;
            if (factor < 0) factor = 0;
            int pressureIndex = action.AxisTarget.PressureIndex();
            if (pressureIndex >= 0)
            {
                int current = CurrentPressure(in gp, in _macroPressure, pressureIndex);
                int scaled = (int)Math.Clamp(Math.Round(current * factor), 0, 255);
                if (scaled == 0 && current > 0 && factor > 0) scaled = 1;
                WritePressure(ref gp, pressureIndex, scaled);
                return;
            }
            switch (action.AxisTarget)
            {
                case MacroAxisTarget.LeftStickX:
                    gp.ThumbLX = (short)Math.Clamp(gp.ThumbLX * factor, short.MinValue, short.MaxValue);
                    break;
                case MacroAxisTarget.LeftStickY:
                    gp.ThumbLY = (short)Math.Clamp(gp.ThumbLY * factor, short.MinValue, short.MaxValue);
                    break;
                case MacroAxisTarget.RightStickX:
                    gp.ThumbRX = (short)Math.Clamp(gp.ThumbRX * factor, short.MinValue, short.MaxValue);
                    break;
                case MacroAxisTarget.RightStickY:
                    gp.ThumbRY = (short)Math.Clamp(gp.ThumbRY * factor, short.MinValue, short.MaxValue);
                    break;
                case MacroAxisTarget.LeftTrigger:
                    gp.LeftTrigger = (ushort)Math.Clamp(gp.LeftTrigger * factor, 0, 65535);
                    break;
                case MacroAxisTarget.RightTrigger:
                    gp.RightTrigger = (ushort)Math.Clamp(gp.RightTrigger * factor, 0, 65535);
                    break;
            }
        }

        /// <summary>One discrete mouse-wheel detent (v15): AxisValue is the
        /// signed tick count (0 reads as +1; positive = up / right), routed
        /// through the same accumulate-and-flush lanes the continuous
        /// scroll actions use so the poll thread stays syscall-free.</summary>
        private static void ExecuteMouseWheelTap(MacroAction action)
        {
            if (_currentMacroSlotRestricted) return; // gamepad-only peer: no scroll
            int ticks = action.AxisValue == 0 ? 1 : action.AxisValue;
            if (action.WheelHorizontal)
                AccumulateMouseScrollHInput(ticks * 120, _currentMacroCause);
            else
                AccumulateMouseScrollInput(ticks * 120, _currentMacroCause);
        }

        /// <summary>One fixed-pixel cursor nudge (v16): the signed
        /// NudgeDx/NudgeDy delta joins the same accumulate-and-flush lane
        /// the continuous MouseMove action feeds, exactly once per fire.
        /// The injector thread flushes it batched, so the poll thread
        /// stays syscall-free (the lane's whole point).</summary>
        private static void ExecuteMouseNudge(MacroAction action)
        {
            if (_currentMacroSlotRestricted) return; // gamepad-only peer: no mouse
            AccumulateMouseMoveInput(action.NudgeDx, action.NudgeDy, _currentMacroCause);
        }

        /// <summary>Steam's Scroll Wheel List step (v16). Executes the
        /// current step of the parsed cycle and returns true when the
        /// action may advance. Injection parts (key tap, mouse click,
        /// wheel tick) fire on the first frame only. VC-button and VC-axis
        /// parts assert every frame until DurationMs elapses, the
        /// ButtonPress shape, so a 60 Hz game poll sees the tap. The
        /// per-action <see cref="MacroAction.CycleIndex"/> advances here:
        /// wrap-on returns to step 0 past the end, wrap-off parks the
        /// index past the end and later fires produce nothing (Steam's
        /// "Wrap List - Off": no further output past the end, and the
        /// forward-only lowering has no back-step to free it, which the
        /// translator's group note covers).</summary>
        private bool ExecuteCycleTapList(ref Gamepad gp, MacroAction action, double actionElapsed,
            bool recordOverlay)
        {
            var steps = action.ParsedCycleSteps;
            if (steps.Length == 0) return true;
            int idx = action.CycleIndex;
            if (idx >= steps.Length)
            {
                if (!action.CycleWrap) return true; // parked past the end
                idx = 0;
                action.CycleIndex = 0;
            }
            var parts = steps[idx];
            bool held = false;
            // One-shot latch, not the actionElapsed < 1 convention: a
            // loaded frame can arrive later than 1 ms after the trigger
            // stamp, which would swallow the injection parts entirely.
            bool first = !action.CycleInjectionFired;
            action.CycleInjectionFired = true;
            for (int i = 0; i < parts.Length; i++)
            {
                var p = parts[i];
                switch (p.Kind)
                {
                    case 'K':
                        // One full tap, the RepeatKeyWhileHeld pulse shape.
                        if (first)
                        {
                            SendKeyInput((ushort)p.Value, keyUp: false);
                            SendKeyInput((ushort)p.Value, keyUp: true);
                        }
                        break;
                    case 'M':
                    {
                        if (first)
                        {
                            var btn = (MacroMouseButton)Math.Clamp(p.Value, 0, 4);
                            SendMouseButtonInput(btn, down: true);
                            SendMouseButtonInput(btn, down: false);
                        }
                        break;
                    }
                    case 'W':
                        if (first && !_currentMacroSlotRestricted)
                            AccumulateMouseScrollInput((p.Value == 0 ? 1 : p.Value) * 120, _currentMacroCause);
                        break;
                    case 'H':
                        if (first && !_currentMacroSlotRestricted)
                            AccumulateMouseScrollHInput((p.Value == 0 ? 1 : p.Value) * 120, _currentMacroCause);
                        break;
                    case 'B':
                        // The raw evaluator calls this helper with a THROWAWAY
                        // scratch Gamepad so 'B' parts no-op on an Extended
                        // slot, and feeding the shared accumulator there
                        // recorded an output bit never written to real state
                        // in a lane that never clears it (round five, X19).
                        // That is why the overlay is opt-in rather than
                        // unconditional.
                        //
                        // The gamepad lane DOES need the entry. A step's value
                        // is an unconstrained Xbox bitmask, so it can name the
                        // very bit the macro consumes as its trigger, and the
                        // strip then erases the step's own output with nothing
                        // in the overlay to restore it. Every other button
                        // writer here feeds the overlay for exactly this
                        // reason, as the strip's own banner requires.
                        gp.Buttons |= (ushort)p.Value;
                        if (recordOverlay) _macroPassOutputButtons |= (ushort)p.Value;
                        held = true;
                        break;
                    case 'A':
                        WriteCycleAxisPart(ref gp, p);
                        held = true;
                        break;
                }
            }
            if (held && actionElapsed < action.DurationMs)
                return false; // keep asserting the held parts
            action.CycleInjectionFired = false; // re-arm for the next step
            action.CycleIndex = idx + 1;
            if (action.CycleWrap && action.CycleIndex >= steps.Length)
                action.CycleIndex = 0;
            return true;
        }

        /// <summary>Writes one 'A' cycle part (v16): the AxisHold write
        /// shape (triggers on the doubled pull scale, sticks signed, a button
        /// pressure target (#530) on the pull scale as a pressure).</summary>
        private void WriteCycleAxisPart(ref Gamepad gp, CycleStepPart p)
        {
            int pressureIndex = ((MacroAxisTarget)p.Value).PressureIndex();
            if (pressureIndex >= 0)
            {
                WritePressure(ref gp, pressureIndex, PressureFromPull(p.Value2));
                return;
            }
            switch ((MacroAxisTarget)p.Value)
            {
                case MacroAxisTarget.LeftStickX:
                    gp.ThumbLX = p.Value2;
                    break;
                case MacroAxisTarget.LeftStickY:
                    gp.ThumbLY = p.Value2;
                    break;
                case MacroAxisTarget.RightStickX:
                    gp.ThumbRX = p.Value2;
                    break;
                case MacroAxisTarget.RightStickY:
                    gp.ThumbRY = p.Value2;
                    break;
                case MacroAxisTarget.LeftTrigger:
                    gp.LeftTrigger = TriggerPullFromAxisValue(p.Value2);
                    break;
                case MacroAxisTarget.RightTrigger:
                    gp.RightTrigger = TriggerPullFromAxisValue(p.Value2);
                    break;
            }
        }

        // ─────────────────────────────────────────────
        //  Custom Extended macro evaluation
        //  Mirrors EvaluateSlotMacros but operates on RawHidState
        //  with uint[] button words instead of ushort Gamepad.Buttons.
        // ─────────────────────────────────────────────

        // Internal for the PadForge.Tests dispatch pins.
        internal void EvaluateSlotMacrosExtended(ref RawHidState raw, MacroItem[] macros)
        {
            System.Array.Clear(_macroPassConsumedWords, 0, _macroPassConsumedWords.Length);
            _macroPassConsumedHats = 0;
            System.Array.Clear(_macroPassOutputWords, 0, _macroPassOutputWords.Length);
            _evalMacros = macros;   // #251 cross-macro latch release, see above
            _macroWalkIsRaw = true;
            TakeFireModes(macros);
            var chainCause = MacroChainCause(macros);
            // Resolve the slot's ACTUAL axis packing for this call (audit
            // 2026-07-25, C34). All macros in a snapshot share the slot.
            int laySlot = -1;
            for (int lm = 0; lm < macros.Length; lm++)
                if (macros[lm] != null) { laySlot = macros[lm].PadIndex; break; }
            // A default (0-stick/0-trigger) struct means "layout never
            // populated": fall back to the fixed map rather than resolving
            // every target to -1.
            if (laySlot >= 0 && laySlot < MaxPads
                && (SlotCustomLayouts[laySlot].Sticks > 0 || SlotCustomLayouts[laySlot].Triggers > 0))
                _currentRawLayout = SlotCustomLayouts[laySlot];
            else
                _currentRawLayout = null;
            for (int k = 0; k < _preMacroRawAxes.Length; k++)
                _preMacroRawAxes[k] = raw.Axes != null && k < raw.Axes.Length ? raw.Axes[k] : (short)0;
            // Fresh slot-device resolution per evaluator call (#9 B-9),
            // mirroring the Gamepad path.
            _slotTriggerDeviceSlot = -1;

            for (int m = 0; m < macros.Length; m++)
            {
                var macro = macros[m];
                if (macro == null || !macro.IsEnabled)
                {
                    // #237: disabling a macro resets its combo park and
                    // yield latches, so a re-enable starts from the top.
                    if (macro != null && (macro.ComboResumeIndex != 0 || macro.AwaitReleaseAfterBreak
                        || macro.TriggerPressStreak != 0 || macro.TriggerHoldFired
                        || macro.TriggerHoldStartUtc != DateTime.MinValue
                        || macro.RunReleasedFireToCompletion
                        || macro.ToggleTriggerLatched || macro.ToggleRawWasActive))
                    {
                        macro.ComboResumeIndex = 0;
                        macro.AwaitReleaseAfterBreak = false;
                        // #238: a disabled macro's press chain resets too,
                        // so re-enable inside the window starts fresh. The
                        // HoldForMs transients are the same family: without
                        // the reset, disable mid-hold and re-enable while
                        // still held fired instantly, crediting the
                        // disabled span with no rising edge.
                        macro.TriggerPressStreak = 0;
                        macro.TriggerLastPressUtc = DateTime.MinValue;
                        macro.TriggerHoldStartUtc = DateTime.MinValue;
                        macro.TriggerHoldFired = false;
                        macro.RunReleasedFireToCompletion = false;
                        // #238 Toggle: disabling drops the latch, so a
                        // re-enabled macro starts unlatched and the next
                        // press is a fresh latch-on, never a surprise
                        // latch-off.
                        macro.ToggleTriggerLatched = false;
                        macro.ToggleRawWasActive = false;
                        ClearAxisYields(macro);
                    }
                    // OUTSIDE the transient-reset guard on purpose (round
                    // five, X15): a disabled tick is an OBSERVATION GAP
                    // whether or not any transient happened to be set, and
                    // the guard above trips only when one was. Its own pin
                    // caught this: an idle macro disabled mid-hold kept a
                    // fresh stamp and re-armed a press it never saw.
                    if (macro != null)
                    {
                        macro.LastEvaluatedUtc = DateTime.MinValue;
                        macro.WasTriggerActive = false;
                    }
                    continue;
                }

                // The Fire Mode this pass took, as in the Gamepad loop.
                var mode = macro.EngineTriggerMode ?? macro.TriggerMode;
                int wait = macro.TriggerWait;

                // Skip macros with no trigger configured (unless Always /
                // CustomExpression mode).
                // #390: a CURRENT menu-cell stamp is a trigger too, and a
                // cell-only macro that has EVER been stamped keeps
                // evaluating from then on so its unstamped tick lands as a
                // release edge (OnRelease, ShortPress, SinglePress, the
                // OnPress re-arm, the ToggleKey overlay). Only the never-
                // stamped case (the -1 sentinel) skips, the Gamepad twin's
                // exact rule.
                bool menuCellHeld = macro.MenuTriggerTick == MacroPassTick;
                bool hasButtons = macro.UsesRawTrigger || macro.UsesCustomTrigger || macro.TriggerButtons != 0;
                bool hasOwnTrigger = mode == MacroTriggerMode.Always
                    || mode == MacroTriggerMode.CustomExpression
                    || macro.UsesAxisTrigger || macro.UsesPovTrigger || hasButtons
                    || macro.UsesGestureTrigger || macro.UsesDescriptorTrigger;
                if (!hasOwnTrigger && !menuCellHeld && !macro.IsExecuting)
                {
                    // A stamp keeps the macro evaluating for exactly as long as
                    // the release edge needs, then retires. MenuTriggerTick has
                    // no other clear site anywhere, so leaving it set meant a
                    // macro fired once from a menu cell evaluated on every pass
                    // of both loops for the rest of the session, at the poll
                    // rate, even after the user deleted the cell.
                    if (macro.MenuTriggerTick >= 0 && !macro.WasTriggerActive)
                        macro.MenuTriggerTick = -1;

                    if (macro.MenuTriggerTick < 0 && !MacroHoldsLiveState(macro, mode))
                    {
                        // Reset the edge fields on the way out, the same way the
                        // disabled-macro skip above does. Skipping without them
                        // froze a stale WasTriggerActive, and the first press
                        // after the macro got a trigger again read as already
                        // held and did nothing.
                        macro.WasTriggerActive = false;
                        macro.LastEvaluatedUtc = DateTime.MinValue;
                        macro.FireModeIsNew = false;
                        continue;
                    }
                }

                // Check trigger condition. Buttons, POVs, gestures, descriptors,
                // AND axes must all be active together. A fired menu cell
                // naming this macro ORs in as an independent source (#390).
                bool triggerActive;
                if (!hasOwnTrigger)
                    triggerActive = menuCellHeld;
                else if (mode == MacroTriggerMode.Always)
                    triggerActive = true;
                else if (mode == MacroTriggerMode.CustomExpression)
                    triggerActive = HeldByAPressThatCounts(macro, mode, wait, EvaluateCustomExpressionTriggerExtended(macro, in raw), menuCellHeld) || menuCellHeld;
                else
                {
                    bool buttonOk = true;
                    bool povOk = true;
                    bool gestureOk = true;
                    bool descriptorOk = true;
                    bool axisOk = true;

                    if (hasButtons)
                    {
                        if (macro.UsesRawTrigger)
                            buttonOk = CheckRawButtonTrigger(macro);
                        else if (macro.UsesCustomTrigger)
                            buttonOk = CheckCustomButtonTrigger(raw, macro);
                        else
                            buttonOk = false; // Xbox bitmask triggers don't apply to custom Extended
                    }
                    if (macro.UsesPovTrigger)
                        povOk = CheckRawPovTrigger(macro, raw.Povs);
                    if (macro.UsesGestureTrigger)
                        gestureOk = CheckGestureTrigger(macro);
                    if (macro.UsesDescriptorTrigger)
                        descriptorOk = CheckDescriptorTrigger(macro);
                    if (macro.UsesAxisTrigger)
                    {
                        float threshold = macro.TriggerAxisThreshold / 100f;
                        // Legacy slot-combined axes. Direction-aware, mirroring
                        // the Gamepad twin: the old form ignored
                        // GetAxisDirection entirely, so a recorded Negative
                        // trigger got the Positive comparison and was therefore
                        // ACTIVE at rest and released when the user pushed.
                        for (int ai = 0; ai < macro.TriggerAxisTargets.Length; ai++)
                        {
                            var axTarget = macro.TriggerAxisTargets[ai];
                            var dir = macro.GetAxisDirection(ai);
                            float val = ReadAxisAsVolumeRaw(in raw, axTarget);

                            if (!AxisTriggerPasses(axTarget, dir, val, threshold))
                            { axisOk = false; break; }
                        }
                    }

                    // Per-device axis entries, same block the Gamepad path runs.
                    // UsesAxisTrigger is true when EITHER the legacy array is
                    // non-empty OR any TriggerInputEntry carries an axis
                    // (MacroItem.cs:2086-2092), so an entry-ONLY axis trigger
                    // used to run the legacy loop for zero iterations, leave
                    // axisOk at its default true, and drop the axis condition
                    // out of triggerActive entirely.
                    if (axisOk)
                    {
                        var axisEntries = macro.GetTriggerInputEntries();
                        for (int i = 0; i < axisEntries.Count; i++)
                        {
                            var e = axisEntries[i];
                            if (e.AxisIndex < 0) continue;
                            bool active;
                            if (e.DeviceGuid == Guid.Empty)
                                active = AnySlotDeviceAxisEntryActive(macro.PadIndex, e);
                            else
                            {
                                var ud = FindSlotDeviceByInstanceGuid(e.DeviceGuid, macro.PadIndex);
                                active = TriggerAxisEntryActive(ud, e);
                            }
                            if (!active) { axisOk = false; break; }
                        }
                    }

                    triggerActive = HeldByAPressThatCounts(macro, mode, wait,
                            buttonOk && povOk && gestureOk && descriptorOk && axisOk, menuCellHeld)
                        || menuCellHeld;
                }

                // Shift-layer gate (translator v25), mirroring the Gamepad
                // path: applied before the latch so re-engage is a fresh
                // rising edge.
                bool layerOpen = MacroLayerGateOpen(macro);
                // DC20: a menu commit made by leaving a layer is gated by
                // that layer, for that commit's trigger alone.
                if (!layerOpen) triggerActive = triggerActive && LayerExitCommitOpensMacro(macro, mode, menuCellHeld);
                if (macro.FireModeIsNew) TakeTriggerAsItIs(macro, mode, triggerActive);

                // Toggle mode (#238): a trigger-level latch. Each raw
                // rising edge flips it, and downstream sees the LATCH as
                // the trigger state, so the WhileHeld-shape evaluation,
                // holds, and the release-stop all key on "pressed again"
                // instead of the physical release. A press while the
                // sequence waits at a Combo Break goes on behind it and
                // leaves the latch on. One that finds no step behind the
                // break flips it. Layer close clears the latch (the gated
                // trigger already reads inactive above, so a press inside a
                // closed layer cannot flip it either).
                bool pressAtBreak = false;
                if (mode == MacroTriggerMode.Toggle)
                {
                    bool press = triggerActive && !macro.ToggleRawWasActive;
                    macro.ToggleRawWasActive = triggerActive;
                    if (!layerOpen)
                        macro.ToggleTriggerLatched = false;
                    else if (press)
                    {
                        pressAtBreak = !macro.IsExecuting && macro.ComboResumeIndex > 0
                            && macro.ComboResumeIndex < macro.Actions.Count;
                        macro.ToggleTriggerLatched = pressAtBreak || !macro.ToggleTriggerLatched;
                        // Any other press starts or ends the sequence at the top.
                        if (!pressAtBreak && !macro.IsExecuting) macro.ComboResumeIndex = 0;
                    }
                    triggerActive = macro.ToggleTriggerLatched;
                }

                bool wasTriggerActive = macro.WasTriggerActive;
                // Continuity check BEFORE the latch, exactly like
                // wasTriggerActive (round four, R13/R14): the previous
                // sample is trustworthy only when it is RECENT. Any gap
                // (engine stop, this macro disabled, its slot idle-skipped,
                // a profile hot-retain) means an apparent edge on the first
                // tick back may have happened entirely unwatched, and On
                // Short Press must not arm from it. 250ms is two orders
                // above the poll cadence, so only real gaps trip it.
                var nowUtcForEdge = DateTime.UtcNow;
                bool edgeObserved =
                    (nowUtcForEdge - macro.LastEvaluatedUtc).TotalMilliseconds <= 250.0;
                macro.WasTriggerActive = triggerActive;
                macro.LastEvaluatedUtc = nowUtcForEdge;

                // Until Next Press: the next press ends the run and counts
                // for nothing else. It arms no double press or hold, and the
                // run cannot start again until it is released, the combo
                // break's wait. The press that started the run cannot end it:
                // the run starts below this check. A closed layer ends the
                // run too, as it ends an until-release run.
                bool nextPress = triggerActive && !wasTriggerActive;
                if (macro.IsExecuting && macro.RepeatMode == MacroRepeatMode.UntilNextPress
                    && (nextPress || !layerOpen))
                {
                    EndRunOnNextPress(macro);
                    macro.AwaitReleaseAfterBreak = triggerActive;
                    if (nextPress) wasTriggerActive = true;
                }

                bool shouldStart = false;
                switch (mode)
                {
                    case MacroTriggerMode.OnPress:
                        shouldStart = triggerActive && !wasTriggerActive;
                        break;
                    case MacroTriggerMode.OnRelease:
                        shouldStart = !triggerActive && wasTriggerActive;
                        break;
                    case MacroTriggerMode.WhileHeld:
                        shouldStart = triggerActive;
                        break;
                    case MacroTriggerMode.Toggle:
                        // #238: WhileHeld-style on the latch (transformed
                        // above), except at a Combo Break, where only a press
                        // starts. Toggle's and Turbo's forced until-release
                        // stop lives in the stop block and their repeat in
                        // the executor.
                        shouldStart = triggerActive && (pressAtBreak || macro.ComboResumeIndex == 0);
                        break;
                    case MacroTriggerMode.Turbo:
                        shouldStart = triggerActive;
                        break;
                    case MacroTriggerMode.Always:
                        shouldStart = !macro.IsExecuting && layerOpen;
                        break;
                    case MacroTriggerMode.CustomExpression:
                        shouldStart = triggerActive && !wasTriggerActive;
                        break;
                    case MacroTriggerMode.HoldForMs:
                        shouldStart = EvaluateHoldForMsTrigger(macro, triggerActive, wasTriggerActive);
                        break;
                    case MacroTriggerMode.ShortPress:
                        // #253: fires at the falling edge when the hold
                        // stayed under TriggerHoldMs, the HoldForMs twin.
                        shouldStart = EvaluateShortPressTrigger(macro, triggerActive, wasTriggerActive, layerOpen, edgeObserved);
                        break;
                    case MacroTriggerMode.DoublePress:
                        shouldStart = EvaluateDoublePressTrigger(macro, triggerActive, wasTriggerActive);
                        break;
                    case MacroTriggerMode.TriplePress:
                        shouldStart = EvaluateTriplePressTrigger(macro, triggerActive, wasTriggerActive);
                        break;
                    case MacroTriggerMode.SinglePress:
                        // A closed shift layer voids the pending single
                        // outright: the LayerMask contract says the trigger
                        // only counts while the layer is engaged, and the
                        // deferred fire would otherwise land AFTER the
                        // layer disengaged.
                        if (!layerOpen)
                        {
                            macro.TriggerPressStreak = 0;
                            macro.TriggerLastPressUtc = DateTime.MinValue;
                            shouldStart = false;
                        }
                        else
                        {
                            shouldStart = EvaluateSinglePressTrigger(macro, triggerActive, wasTriggerActive);
                        }
                        break;
                }

                // The end of a part's repeats, the Gamepad-path twin.
                if (!triggerActive && wasTriggerActive && !macro.IsExecuting && !macro.AwaitReleaseAfterBreak
                    && mode is MacroTriggerMode.WhileHeld or MacroTriggerMode.Always)
                    macro.ComboResumeIndex = 0;

                // #237 combo break guard, the Gamepad-path twin.
                // Toggle needs no guard: its triggerActive is the latch,
                // which the break leaves on, and only a press starts it
                // behind the break (the mode switch above).
                if (macro.AwaitReleaseAfterBreak && (mode == MacroTriggerMode.Toggle || !triggerActive))
                    macro.AwaitReleaseAfterBreak = false;

                var triggerCause = MacroTriggerCause(macro, mode, chainCause);
                if (shouldStart && !macro.IsExecuting && !macro.AwaitReleaseAfterBreak
                    // R5 (round four): an empty macro must never START. The
                    // advance routine is gated on Actions.Count > 0, so a
                    // start with zero actions wedged IsExecuting and the
                    // deferred-completion flag forever, and the consume gate
                    // then ate every later press of the trigger.
                    && macro.Actions.Count > 0)
                {
                    // Hold-pair twin cancel (audit #2 M6), mirroring the
                    // Gamepad-path start branch.
                    if (macro.PairId != 0)
                        CancelExecutingPairTwin(macros, macro);
                    macro.IsExecuting = true;
                    macro.RunCause = triggerCause;
                    // A deferred single firing with the button already up
                    // must run its sequence ONE full pass: the UntilRelease
                    // stop below would otherwise kill it the same frame
                    // (the release already happened) and a quick tap ran
                    // zero actions. The flag suppresses the release-stop
                    // until the pass completes.
                    macro.RunReleasedFireToCompletion =
                        (mode == MacroTriggerMode.SinglePress
                         || mode == MacroTriggerMode.ShortPress
                         || (mode == MacroTriggerMode.OnRelease && StopsAtTheRelease(macro)))
                        && !triggerActive;
                    // #237: resume from a combo-break park (0 = the top).
                    macro.CurrentActionIndex = macro.ComboResumeIndex;
                    macro.ActionStartTime = DateTime.UtcNow;
                    macro.RemainingRepeats = macro.RepeatMode == MacroRepeatMode.FixedCount
                        ? macro.RepeatCount : 1;
                    ResetMouseAccumulators(macro);
                }

                // An Always macro stops when its layer closes. Release
                // linger mirrors the Gamepad-path block (translator v22).
                if (triggerActive)
                    macro.ReleaseLingerStartUtc = DateTime.MinValue;
                // An adaptive trigger effect held until this macro's
                // trigger releases ends here (#531), whatever the run is
                // doing: the effect follows the trigger, not the run.
                else
                    ReleaseHeldTriggerEffects(macro);
                if (macro.IsExecuting &&
                    // #238: Toggle and Turbo carry until-release semantics
                    // regardless of the authored RepeatMode; for Toggle,
                    // triggerActive is the latch, so this fires on unlatch.
                    (macro.RepeatMode == MacroRepeatMode.UntilRelease
                     || mode == MacroTriggerMode.Toggle
                     || mode == MacroTriggerMode.Turbo
                     // An ALL-CONTINUOUS run (Repeat While Held turbos, mouse
                     // moves, volume follows) has no sequence completion to end
                     // it, so it carries until-release semantics regardless of
                     // the authored RepeatMode. Without this, WhileHeld +
                     // FixedCount + a turbo action started on a trigger pull
                     // and never stopped: the run outlived the release forever
                     // (owner report 2026-08-10, AxisTriggerReleaseReproTests).
                     // The executor's own comment promised "a held run ...
                     // stops on release"; this makes that true for every
                     // RepeatMode beyond UntilRelease. Until Next Press has
                     // its own end, the next press.
                     || (PartIsContinuous(macro) && macro.RepeatMode != MacroRepeatMode.UntilNextPress)) &&
                    !triggerActive
                    && !macro.RunReleasedFireToCompletion
                    && !WithinReleaseLinger(macro))
                {
                    macro.IsExecuting = false;
                    macro.CurrentActionIndex = 0;
                    // #237: an UntilRelease stop re-arms the combo from the
                    // top and releases any yield latches.
                    macro.ComboResumeIndex = 0;
                    ClearAxisYields(macro);
                    macro.ReleaseLingerStartUtc = DateTime.MinValue;
                    // Looping macro sounds are trigger-bound on this path:
                    // release stops them (one-shots play out).
                    StopLoopsOf(macro);
                    // A press leg the release cut short owes its up, and no
                    // later pass of this run will send it (EndMacroRun's drain).
                    ReleasePendingPresses(macro);
                }

                if (macro.IsExecuting && macro.Actions.Count == 0) EndMacroRun(macro); // X14 twin
                if (macro.IsExecuting && macro.Actions.Count > 0)
                {
                    macro.RunCause = triggerCause;
                    _currentMacroCause = macro.RunCause;
                    ExecuteMacroActionsExtended(ref raw, macro, mode);
                }
                if (!triggerActive && _soundLoops.Count > 0) StopLoopsAtRelease(macro, mode);

                // Consume trigger buttons. Toggle keys on the RAW button for
                // the same reason as the Gamepad loop above: its unlatch
                // press drives the latch false and clears IsExecuting, so
                // the gate went false exactly when the button was down and
                // the second press leaked through (audit 2026-07-24).
                bool consumeNowExtended = mode == MacroTriggerMode.Toggle
                    ? macro.ToggleRawWasActive
                    // ShortPress twin of the gamepad loop's rule (C18).
                    : mode == MacroTriggerMode.ShortPress
                        ? (triggerActive || macro.IsExecuting)
                        : (triggerActive && macro.IsExecuting);
                // Same rule as the Gamepad loop: Always and CustomExpression
                // never read their trigger words, so they never consume them.
                bool modeReadsTriggerExtended = mode != MacroTriggerMode.Always
                    && mode != MacroTriggerMode.CustomExpression;
                if (macro.ConsumeTriggerButtons && consumeNowExtended
                    && modeReadsTriggerExtended && macro.UsesCustomTrigger)
                {
                    // Accumulate; the strip lands once, after the walk (R2).
                    var tw = macro.TriggerCustomButtonWords;
                    if (raw.Buttons != null)
                        for (int w = 0; w < raw.Buttons.Length
                             && w < tw.Length && w < _macroPassConsumedWords.Length; w++)
                            _macroPassConsumedWords[w] |= tw[w];
                }
                if (macro.ConsumeTriggerButtons && consumeNowExtended && modeReadsTriggerExtended)
                    _macroPassConsumedHats |= OutputHatDirections(macro);

                // Toggle latches apply every frame while the macro is enabled
                // (issue #9 wave 1b). As on the Gamepad path, the consume is
                // deferred to one post-walk strip and latched words survive
                // via the output overlay, not via ordering (round five, X18).
                ApplyMacroLatchesRaw(ref raw, macro);
            }

            // Deferred consume with output overlay, the Gamepad loop's twin
            // (R1/R2): one strip after the walk, macro-generated words
            // re-asserted.
            if (raw.Buttons != null)
                for (int w = 0; w < raw.Buttons.Length && w < _macroPassConsumedWords.Length; w++)
                    if (_macroPassConsumedWords[w] != 0)
                        raw.Buttons[w] = (raw.Buttons[w] & ~_macroPassConsumedWords[w])
                                         | _macroPassOutputWords[w];
            if (_macroPassConsumedHats != 0 && raw.Povs != null)
                ReleaseHatDirections(raw.Povs, _macroPassConsumedHats);
            FlushChromaColors();
        }

        /// <summary>The D-pad directions of its own virtual controller that a
        /// macro's trigger names, four bits for each hat: up, right, down and
        /// left.</summary>
        private static uint OutputHatDirections(MacroItem macro)
        {
            uint directions = 0;
            var entries = macro.GetTriggerInputEntries();
            for (int i = 0; i < entries.Count; i++)
                if (entries[i].DeviceGuid == MacroItem.TriggerInputEntry.VirtualController
                    && MacroItem.ParsePovTrigger(entries[i].Pov, out int hat, out int cd)
                    && hat is >= 0 and < 4 && cd is >= 0 and < 36000)
                    directions |= 1u << (hat * 4 + cd / 9000);
            return directions;
        }

        /// <summary>Takes these directions out of the hats. Of a diagonal the
        /// other direction stays, as the other D-pad button does on an Xbox
        /// controller.</summary>
        private static void ReleaseHatDirections(int[] hats, uint directions)
        {
            for (int i = 0; i < hats.Length && i < 4; i++)
            {
                uint taken = (directions >> (i * 4)) & 15;
                if (taken == 0) continue;
                hats[i] = DirectionToContinuousPov(
                    up: (taken & 1) == 0 && HatValue(hats, i, 0) > 0f,
                    down: (taken & 4) == 0 && HatValue(hats, i, 18000) > 0f,
                    left: (taken & 8) == 0 && HatValue(hats, i, 27000) > 0f,
                    right: (taken & 2) == 0 && HatValue(hats, i, 9000) > 0f);
            }
        }

        /// <summary>Extended twin of <see cref="ApplyMacroLatches"/> (issue #9
        /// wave 1b): latched ToggleVcButton targets OR their wide button words
        /// into the raw state, latched ToggleKey actions contribute to the
        /// frame's desired latched-key set.</summary>
        private void ApplyMacroLatchesRaw(ref RawHidState raw, MacroItem macro)
        {
            var actions = macro.Actions;
            for (int i = 0; i < actions.Count; i++)
            {
                var a = actions[i];
                if (a == null) continue;
                if (a.Type == MacroActionType.ToggleVcButton)
                {
                    if (a.VcToggleLatched && LatchPhaseOn(macro, a) && raw.Buttons != null)
                    {
                        var cw = a.CustomButtonWords;
                        for (int w = 0; w < raw.Buttons.Length && w < cw.Length; w++)
                        {
                            raw.Buttons[w] |= cw[w];
                            if (w < _macroPassOutputWords.Length)
                                _macroPassOutputWords[w] |= cw[w]; // R1 overlay
                        }
                    }
                }
                else if (a.Type == MacroActionType.ToggleKey)
                {
                    if (a.KeyToggleLatched && LatchPhaseOn(macro, a) && !_currentMacroSlotRestricted)
                    {
                        var codes = a.ParsedKeyCodes;
                        for (int k = 0; k < codes.Length; k++)
                            DesireLatchedKey((ushort)codes[k], LatchOutputCause(a, a.PulseWhileLatched));
                    }
                }
                else if (a.Type == MacroActionType.ToggleVcAxis || a.Type == MacroActionType.AxisSetLatched)
                {
                    // #237 yield gate, the Gamepad-path twin's rationale.
                    if (a.VcAxisToggleLatched && LatchPhaseOn(macro, a) && raw.Axes != null)
                    {
                        int yIdx = MacroAxisTargetToRawIndex(a.AxisTarget);
                        bool yields = yIdx >= 0 && yIdx < _preMacroRawAxes.Length
                            && AxisWriteYieldsRawValue(a, _preMacroRawAxes[yIdx]);
                        if (!yields)
                            ApplyAxisActionRaw(ref raw, a);
                    }
                    if (!a.VcAxisToggleLatched)
                        _axisYielded.Remove(a);
                }
                else if (a.Type == MacroActionType.ToggleMouseButton)
                {
                    // LatchPhaseOn: the Gamepad-path twin's rationale (M3).
                    if (a.MouseToggleLatched && LatchPhaseOn(macro, a) && !_currentMacroSlotRestricted)
                        DesireLatchedMouseButton(a.MouseButton, LatchOutputCause(a, a.PulseWhileLatched));
                }
                else if (a.Type == MacroActionType.ToggleWheel)
                {
                    if (a.WheelToggleLatched && !_currentMacroSlotRestricted)
                    {
                        int interval = a.IntervalMs > 0 ? a.IntervalMs : 100;
                        if (ShouldFireOneShot(a, interval, ReadTurboPressure(macro, a)))
                        {
                            var runCause = _currentMacroCause;
                            _currentMacroCause = LatchOutputCause(a, readsPressure: true);
                            ExecuteMouseWheelTap(a);
                            _currentMacroCause = runCause;
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Checks whether all custom trigger buttons are currently pressed in the raw state.
        /// </summary>
        private static bool CheckCustomButtonTrigger(in RawHidState raw, MacroItem macro)
        {
            var tw = macro.TriggerCustomButtonWords;
            if (raw.Buttons == null) return false;
            bool anyTriggerBit = false;
            for (int w = 0; w < tw.Length; w++)
            {
                if (tw[w] == 0) continue;
                anyTriggerBit = true;
                if (w >= raw.Buttons.Length) return false;
                if ((raw.Buttons[w] & tw[w]) != tw[w]) return false;
            }
            return anyTriggerBit;
        }

        /// <summary>
        /// Executes macro actions against a RawHidState (custom Extended button words).
        /// Same parallel-continuous pattern as ExecuteMacroActions.
        /// </summary>
        private void ExecuteMacroActionsExtended(ref RawHidState raw, MacroItem macro, MacroTriggerMode mode)
        {
            // 1. Run the continuous actions of the part under way every frame.
            for (int i = PartStart(macro); i < macro.Actions.Count; i++)
            {
                var ca = macro.Actions[i];
                if (ca.Type == MacroActionType.ComboBreak) break;
                if (!IsContinuousAction(ca.Type)) continue;
                ExecuteSingleActionRaw(ref raw, macro, ca);
            }

            // 2. Process the current sequential action (skip over continuous ones).
            sequenceRestartRaw:
            while (macro.CurrentActionIndex < macro.Actions.Count)
            {
                var action = macro.Actions[macro.CurrentActionIndex];
                if (IsContinuousAction(action.Type))
                {
                    AdvanceAction(macro);
                    continue;
                }
                ExecuteSequentialActionRaw(ref raw, macro, action);
                return;
            }

            // 3. Sequence complete — handle repeat or stop.
            // A repeat plays the same part again: what stands behind the
            // Combo Break the run went on from, or from the top.
            int first = PartStart(macro);
            bool allContinuous = true;
            for (int i = first; i < macro.Actions.Count; i++)
            {
                if (!IsContinuousAction(macro.Actions[i].Type))
                { allContinuous = false; break; }
            }
            if (allContinuous)
            {
                // A run that started with the trigger ALREADY UP (ShortPress,
                // deferred SinglePress) has no future release to stop it, so
                // an all-continuous sequence must complete after its single
                // pass regardless of RepeatMode (round four, R4: the
                // round-three flag-clear-only shape stopped UntilRelease but
                // left the hidden default Once pulsing forever). A held run
                // keeps running as before and stops on release.
                if (macro.RunReleasedFireToCompletion)
                {
                    ClearLatchesOfReleasedFire(macro);
                    macro.IsExecuting = false;
                    macro.CurrentActionIndex = 0;
                    macro.ComboResumeIndex = 0;
                    macro.RunReleasedFireToCompletion = false;
                    ClearAxisYields(macro);
                }
                return; // Keep running. Continuous actions handled above.
            }

            // #238: Toggle and Turbo repeat until-release regardless of the
            // authored RepeatMode. Staying on THIS branch (instead of
            // stopping and re-starting via shouldStart next tick) is what
            // makes RepeatDelayMs pace the passes: the stop-then-restart
            // path re-fires immediately, unpaced.
            bool repeatsUntilRelease =
                (macro.RepeatMode == MacroRepeatMode.UntilRelease
                 || macro.RepeatMode == MacroRepeatMode.UntilNextPress
                 || mode == MacroTriggerMode.Toggle
                 || mode == MacroTriggerMode.Turbo)
                && !macro.RunReleasedFireToCompletion;

            // Pace BEFORE consuming a repeat. The pass is over, but the
            // interval is not, and a tick spent waiting is not a pass. The
            // decrement used to run on every such tick, so a fixed count of
            // N drained across N idle ticks and only the first pass ever
            // fired. The run reached this block again each tick because a
            // finished sequence leaves CurrentActionIndex past the end.
            double sincePass = (DateTime.UtcNow - macro.ActionStartTime).TotalMilliseconds;
            if ((macro.RemainingRepeats > 1 || repeatsUntilRelease)
                && sincePass < macro.RepeatDelayMs)
                return;

            macro.RemainingRepeats--;
            if (macro.RemainingRepeats > 0 || repeatsUntilRelease)
            {
                macro.CurrentActionIndex = first;
                macro.ActionStartTime = DateTime.UtcNow;
                goto sequenceRestartRaw; // Re-enter to execute first action this frame
            }
            else
            {
                macro.IsExecuting = false;
                macro.CurrentActionIndex = 0;
                // #237: normal completion re-arms the combo from the top
                // and releases any yield latches. A While Held or Always
                // macro that is still held starts again by itself, with the
                // same part.
                macro.ComboResumeIndex = macro.WasTriggerActive
                    && mode is MacroTriggerMode.WhileHeld or MacroTriggerMode.Always ? first : 0;
                if (macro.RunReleasedFireToCompletion) ClearLatchesOfReleasedFire(macro);
                macro.RunReleasedFireToCompletion = false;
                ClearAxisYields(macro);
            }
        }

        /// <summary>Executes a single continuous action for Extended raw state.</summary>
        private void ExecuteSingleActionRaw(ref RawHidState raw, MacroItem macro, MacroAction action)
        {
            bool useDevice = action.AxisSource == MacroAxisSource.InputDevice;
            var runCause = _currentMacroCause;
            if (useDevice || action.PressureScaledRate) _currentMacroCause = runCause.And(DeviceAxisCause(action));
            try
            {
                ExecuteSingleActionRawWithCause(ref raw, macro, action, useDevice);
            }
            finally
            {
                _currentMacroCause = runCause;
            }
        }

        private void ExecuteSingleActionRawWithCause(ref RawHidState raw, MacroItem macro, MacroAction action, bool useDevice)
        {
            switch (action.Type)
            {
                case MacroActionType.SystemVolume:
                {
                    float vol = useDevice ? ReadAxisFromDevice(action)
                        : ReadAxisForVolumeStepRaw(in raw, action.AxisTarget);
                    if (action.InvertAxis) vol = 1f - vol;
                    PostSystemVolume(vol * (action.VolumeLimit / 100f), action.ShowVolumeOsd);
                    break;
                }
                case MacroActionType.AppVolume:
                    if (!string.IsNullOrEmpty(action.ProcessName))
                    {
                        float vol = useDevice ? ReadAxisFromDevice(action)
                            : ReadAxisForVolumeStepRaw(in raw, action.AxisTarget);
                        if (action.InvertAxis) vol = 1f - vol;
                        PostAppVolume(vol * (action.VolumeLimit / 100f), action.ProcessName);
                    }
                    break;
                case MacroActionType.MouseMove:
                {
                    float deflection = useDevice ? ReadAxisFromDeviceAsMouse(action)
                        : ReadAxisAsMouseRaw(in raw, action.AxisTarget);
                    if (action.InvertAxis) deflection = -deflection;
                    action.MouseAccumulator += deflection * action.MouseSensitivity * ReferencePasses(macro);
                    int delta = (int)action.MouseAccumulator;
                    action.MouseAccumulator -= delta;
                    bool isY = useDevice
                        ? false
                        : action.AxisTarget is MacroAxisTarget.LeftStickY or MacroAxisTarget.RightStickY;
                    SendMouseMoveInput(isY ? 0 : delta, isY ? -delta : 0);
                    break;
                }
                case MacroActionType.MouseScroll:
                {
                    float deflection = useDevice ? ReadAxisFromDeviceAsMouse(action)
                        : ReadAxisAsMouseRaw(in raw, action.AxisTarget);
                    if (action.InvertAxis) deflection = -deflection;
                    action.MouseAccumulator += deflection * action.MouseSensitivity * ReferencePasses(macro);
                    int delta = (int)action.MouseAccumulator;
                    action.MouseAccumulator -= delta;
                    if (delta != 0)
                        SendMouseScrollInput(delta * 120);
                    break;
                }
                case MacroActionType.RepeatKeyWhileHeld:
                    ExecuteRepeatKeyWhileHeld(macro, action);
                    break;
                case MacroActionType.VoiceListenWhileHeld:
                    // Push-to-talk (issue #315), the twin of the slot-macro
                    // dispatch above: same heartbeat, same decay contract.
                    PadForge.Services.VoiceMacroService.NoteListenHeld();
                    break;
                case MacroActionType.MagnifierWhileHeld:
                    // The twin of the slot-macro dispatch above (#585).
                    NoteMagnifierHeld();
                    break;
                case MacroActionType.TouchControllerWhileHeld:
                    // The twin of the slot-macro dispatch above (#599).
                    NoteTouchControllerHeld();
                    break;
                case MacroActionType.RepeatVcButtonWhileHeld:
                    // Extended twin of the Gamepad-path turbo (issue #9 wave
                    // 1b): the ON half ORs the action's wide button words in,
                    // mirroring the Extended ButtonPress case.
                    if (TickRepeatVcButtonPhase(action, ReadTurboPressure(macro, action)) && raw.Buttons != null)
                    {
                        var cw = action.CustomButtonWords;
                        for (int w = 0; w < raw.Buttons.Length && w < cw.Length; w++)
                        {
                            raw.Buttons[w] |= cw[w];
                            if (w < _macroPassOutputWords.Length)
                                _macroPassOutputWords[w] |= cw[w]; // R1 overlay
                        }
                    }
                    break;
                case MacroActionType.RepeatVcAxisWhileHeld:
                    // Extended twin of the axis turbo (v18). #237 yield
                    // gate applies like the plain hold.
                    if (TickRepeatVcButtonPhase(action, ReadTurboPressure(macro, action)) && raw.Axes != null)
                    {
                        if (!AxisWriteYieldsRawValueAt(
                                MacroAxisTargetToRawIndex(action.AxisTarget), action))
                            ApplyAxisActionRaw(ref raw, action);
                    }
                    break;
            }
        }

        /// <summary>Executes a sequential action for Extended raw state.</summary>
        private void ExecuteSequentialActionRaw(ref RawHidState raw, MacroItem macro, MacroAction action)
        {
            double actionElapsed = (DateTime.UtcNow - macro.ActionStartTime).TotalMilliseconds;

            switch (action.Type)
            {
                case MacroActionType.ButtonPress:
                    if (raw.Buttons != null)
                    {
                        var cw = action.CustomButtonWords;
                        for (int w = 0; w < raw.Buttons.Length && w < cw.Length; w++)
                        {
                            raw.Buttons[w] |= cw[w];
                            if (w < _macroPassOutputWords.Length)
                                _macroPassOutputWords[w] |= cw[w]; // R1 overlay
                        }
                    }
                    if (actionElapsed >= action.DurationMs)
                        AdvanceAction(macro);
                    break;

                case MacroActionType.ButtonRelease:
                    if (raw.Buttons != null)
                    {
                        var cw = action.CustomButtonWords;
                        for (int w = 0; w < raw.Buttons.Length && w < cw.Length; w++)
                        {
                            raw.Buttons[w] &= ~cw[w];
                            // A same-pass release must not be re-asserted.
                            if (w < _macroPassOutputWords.Length)
                                _macroPassOutputWords[w] &= ~cw[w];
                        }
                    }
                    AdvanceAction(macro);
                    break;

                case MacroActionType.KeyPress:
                {
                    var keyCodes = action.ParsedKeyCodes;
                    if (keyCodes.Length == 0) { AdvanceAction(macro); break; }
                    // One-shot latch (M5), the Gamepad-path executor's twin.
                    if (_pressDownSent.Add(action))
                    {
                        action.PressedKeys = _currentMacroSlotRestricted ? null : keyCodes;
                        action.PressedButton = null;
                        for (int k = 0; k < keyCodes.Length; k++)
                            SendKeyInput((ushort)keyCodes[k], keyUp: false);
                    }
                    if (actionElapsed >= action.DurationMs)
                    {
                        ReleasePendingPress(action); // re-arms it for the next pass
                        AdvanceAction(macro);
                    }
                    break;
                }

                case MacroActionType.KeyRelease:
                {
                    var keyCodes = action.ParsedKeyCodes;
                    for (int k = keyCodes.Length - 1; k >= 0; k--)
                        SendKeyInput((ushort)keyCodes[k], keyUp: true);
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.TextBlock:
                    if (ExecuteTextBlockAction(action, actionElapsed))
                        AdvanceAction(macro);
                    break;

                case MacroActionType.Delay:
                    if (actionElapsed >= action.DurationMs)
                        AdvanceAction(macro);
                    break;

                case MacroActionType.AxisSet:
                    if (raw.Axes != null)
                        ApplyAxisActionRaw(ref raw, action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.AxisHold:
                    // Extended twin of the Gamepad-path timed assert (v15):
                    // the ApplyAxisActionRaw write each frame, which puts a
                    // trigger on the pull scale above its short.MinValue
                    // rest. Same #237 yield gate as the Gamepad path, on
                    // the raw word frame.
                    if (raw.Axes != null)
                    {
                        if (!AxisWriteYieldsRawValueAt(
                                MacroAxisTargetToRawIndex(action.AxisTarget), action))
                            ApplyAxisActionRaw(ref raw, action);
                    }
                    if (actionElapsed >= action.DurationMs)
                        AdvanceAction(macro);
                    break;

                case MacroActionType.AxisAdd:
                    // Extended twin (#237): signed add in the word frame,
                    // the AxisHold duration shape.
                    if (raw.Axes != null)
                        ApplyAxisAddActionRaw(ref raw, action);
                    if (actionElapsed >= action.DurationMs)
                        AdvanceAction(macro);
                    break;

                case MacroActionType.SetChromaColor:
                    // Extended twin (#468): the Chroma color does not touch
                    // the slot's surface, so it is the gamepad arm verbatim.
                    NoteChromaColor(macro.PadIndex, action.LightbarR, action.LightbarG, action.LightbarB);
                    if (actionElapsed >= action.DurationMs)
                        AdvanceAction(macro);
                    break;

                case MacroActionType.ShowDreamcastScreen:
                    // Extended twin (#469): the pictures do not touch the
                    // slot's surface either, so it is the gamepad arm verbatim.
                    MacroDreamcastSink(macro.PadIndex, action.DreamcastFrames,
                        action.DreamcastFrameMs, action.DreamcastRepeat);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ShowKeyboardScreen:
                    // Keyboard screens (#519): single-frame fires, the
                    // Dreamcast screen's shape. The screen service plays,
                    // switches, times and pans on its own tick, on the
                    // screens whose rows feed this slot.
                    MacroKeyboardScreenShowSink(macro.PadIndex, action.ScreenKind, action.ScreenOverlayNumber, action.ScreenFrames,
                        action.ScreenFrameMs, action.ScreenRepeat);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.KeyboardScreenMode:
                    MacroKeyboardScreenModeSink(macro.PadIndex, action.ScreenKind, action.ScreenOverlayNumber, action.ScreenMode);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.Stopwatch:
                    MacroStopwatchSink(action.StopwatchAction);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.PanKeyboardScreen:
                    MacroKeyboardScreenPanSink(macro.PadIndex, action.ScreenOverlayNumber, action.PanDirection, action.PanStep);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.AxisScale:
                    // Proportional deflection (#251), the raw twin. The
                    // null guard matches the Set/Hold/Add siblings (audit
                    // 2026-07-25, C16): an Extended slot whose raw surface
                    // has not materialized threw here every tick, and the
                    // outer catch silently aborted the whole slot's macro
                    // pass.
                    if (raw.Axes != null)
                        ApplyAxisScaleActionRaw(ref raw, action);
                    if (actionElapsed >= action.DurationMs)
                        AdvanceAction(macro);
                    break;

                case MacroActionType.ComboBreak:
                    // Extended twin (#237): park + await re-press, exactly
                    // the Gamepad-path semantics.
                    macro.ComboResumeIndex = macro.CurrentActionIndex + 1;
                    macro.AwaitReleaseAfterBreak = macro.WasTriggerActive;
                    macro.IsExecuting = false;
                    macro.CurrentActionIndex = 0;
                    ClearAxisYields(macro);
                    break;

                case MacroActionType.MouseWheelTap:
                    ExecuteMouseWheelTap(action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.MouseNudge:
                    // Extended twin (v16): the nudge is pure injection, so
                    // the Gamepad-path executor applies unchanged.
                    ExecuteMouseNudge(action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.CycleTapList:
                {
                    // Extended twin (v16): injection parts fire the same.
                    // The VC-button ('B', an Xbox bitmask) and VC-axis
                    // ('A', the Xbox axis frame) parts address the Xbox
                    // output shape and have no meaning on an Extended
                    // slot's word array, so they no-op here via the
                    // scratch pad the executor writes into.
                    var scratch = new Gamepad();
                    if (ExecuteCycleTapList(ref scratch, action, actionElapsed, recordOverlay: false))
                        AdvanceAction(macro);
                    break;
                }

                case MacroActionType.MouseButtonPress:
                    // One-shot latch (M5), the Gamepad-path executor's twin.
                    if (_pressDownSent.Add(action))
                    {
                        var button = action.MouseButton;
                        action.PressedKeys = null;
                        action.PressedButton = _currentMacroSlotRestricted ? null : button;
                        SendMouseButtonInput(button, down: true);
                    }
                    if (actionElapsed >= action.DurationMs)
                    {
                        ReleasePendingPress(action); // re-arms it for the next pass
                        AdvanceAction(macro);
                    }
                    break;

                case MacroActionType.MouseButtonRelease:
                    SendMouseButtonInput(action.MouseButton, down: false);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.LightbarColor:
                    ApplyLightbarColorAction(macro, action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.LightbarColorClear:
                {
                    int slotIndex = macro.PadIndex;
                    if (slotIndex >= 0 && slotIndex < MaxPads)
                    {
                        // Slot-level fan-out: clear override on every device.
                        foreach (var devCfg in EnumerateSlotDeviceConfigs(slotIndex))
                            devCfg.ClearMacroOverride();
                    }
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.Rumble:
                    ApplyRumbleAction(macro, action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.RumbleStop:
                {
                    int slotIndex = macro.PadIndex;
                    if (slotIndex >= 0 && slotIndex < MaxPads)
                        MacroRumbleOverrides[slotIndex].Clear();
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.RumbleTrigger:
                    ApplyTriggerRumbleAction(macro, action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.RumbleTriggerStop:
                {
                    int slotIndex = macro.PadIndex;
                    if (slotIndex >= 0 && slotIndex < MaxPads)
                        MacroTriggerRumbleOverrides[slotIndex].Clear();
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.TriggerEffect:
                {
                    // Single-frame fire like Rumble (#531): hold the
                    // program in the slot's store and advance. The
                    // dispatcher writes it, and its time, the macro's
                    // release or a Stop ends it.
                    ApplyTriggerEffectAction(macro, action);
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.TriggerEffectStop:
                {
                    int slotIndex = macro.PadIndex;
                    if (slotIndex >= 0 && slotIndex < MaxPads)
                        MacroTriggerEffects[slotIndex].Stop(action.TriggerEffectSide);
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.SetKeyColors:
                    // Single-frame fire like Adaptive Trigger Effect (#557):
                    // hold the colors in the slot's store and advance. The
                    // dispatcher paints them, and their time, the macro's
                    // release or a Clear Key Colors ends them.
                    ApplyKeyColorsAction(macro, action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ClearKeyColors:
                    ApplyClearKeyColorsAction(macro, action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.MouseRecenter:
                {
                    var m = action.CursorRecenterMode;
                    if (!_currentMacroSlotRestricted)
                        CursorControlService.Active?.RecenterCursor(
                        m != CursorRecenterMode.YOnly, m != CursorRecenterMode.XOnly, _currentMacroCause);
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.MouseFixPosition:
                {
                    if (!_currentMacroSlotRestricted)
                        CursorControlService.Active?.TogglePin(
                        action.CursorPinMode, action.CursorPinX, action.CursorPinY, _currentMacroCause, macro);
                    else
                        LetPointerGo(macro, action);
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.MouseLimitRegion:
                {
                    if (!_currentMacroSlotRestricted)
                    {
                        // On and Off name the state outright, which is what an
                        // engage and release pair needs: two flips invert
                        // whenever a leg is delayed, dropped or canceled. Toggle
                        // stays the default, so a hand-authored one-button clamp
                        // is unchanged.
                        var cursor = CursorControlService.Active;
                        if (action.LatchDirection == ViewModels.MacroLatchDirection.Toggle)
                            cursor?.ToggleClamp(action.CursorClampMode,
                                action.CursorClampInsetX, action.CursorClampInsetY,
                                action.CursorClampOffsetX, action.CursorClampOffsetY, _currentMacroCause, macro);
                        else
                            cursor?.SetClamp(action.LatchDirection == ViewModels.MacroLatchDirection.On,
                                action.CursorClampMode,
                                action.CursorClampInsetX, action.CursorClampInsetY,
                                action.CursorClampOffsetX, action.CursorClampOffsetY, _currentMacroCause, macro);
                    }
                    else
                        LetPointerGo(macro, action);
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.MoveMouseToScreenPosition:
                    // System-wide cursor warp (#9), identical to the Gamepad path.
                    if (!_currentMacroSlotRestricted)
                        CursorControlService.Active?.MoveCursorTo(action.MouseX, action.MouseY, _currentMacroCause);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.DisconnectController:
                    ExecuteDisconnectControllerAction(macro, action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.RunProgram:
                    ExecuteRunProgramAction(action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.PlaySound:
                {
                    // Single-frame fire like Rumble: hand the file to the
                    // sound service (non-blocking; uncached files decode on
                    // the thread pool) and advance. The macro object is the
                    // loop key so trigger release / SoundStop can stop what
                    // this macro started; looping starts are idempotent per
                    // (macro, file) so an Until-Release list restart can't
                    // stack instances.
                    SoundMacroService.Play(macro.PadIndex, macro,
                        action.SoundFilePath, action.SoundVolume, action.SoundLoop);
                    if (action.SoundLoop) NoteSoundLoop(macro, action.SoundFilePath);
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.SoundStop:
                {
                    SoundMacroService.StopSlot(macro.PadIndex);
                    for (int l = _soundLoops.Count - 1; l >= 0; l--)
                        if (_soundLoops[l].Slot == macro.PadIndex) _soundLoops.RemoveAt(l);
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.LightbarModeSet:
                {
                    int slotIndex = macro.PadIndex;
                    if (slotIndex >= 0 && slotIndex < MaxPads)
                    {
                        // Slot-level fan-out: switch every device's mode.
                        // Each device renders the new mode using its OWN
                        // per-device colors / palette.
                        foreach (var devCfg in EnumerateSlotDeviceConfigs(slotIndex))
                            ApplyLightbarModeSetMigrated(devCfg, action.LightbarTargetMode);
                    }
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.HeadphoneVolumeUp:
                case MacroActionType.HeadphoneVolumeDown:
                {
                    int slotIndex = macro.PadIndex;
                    if (slotIndex >= 0 && slotIndex < MaxPads)
                    {
                        // Slot-level fan-out, the LightbarModeSet pattern:
                        // step every device's configured jack volume. The
                        // dispatcher's change gating turns the edit into a
                        // one-shot AllowHeadphoneVolume write.
                        int delta = action.Type == MacroActionType.HeadphoneVolumeUp
                            ? HeadphoneVolumeMacroStep : -HeadphoneVolumeMacroStep;
                        foreach (var devCfg in EnumerateSlotDeviceConfigs(slotIndex))
                            devCfg.HeadphoneVolume = Math.Clamp(devCfg.HeadphoneVolume + delta, 0, 100);
                    }
                    AdvanceAction(macro);
                    break;
                }


                case MacroActionType.LightbarModeCycle:
                    ApplyLightbarModeCycleAction(macro, action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.PointerModeCycle:
                    ApplyPointerModeCycleAction(macro, action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.PointerModeSet:
                    ApplyPointerModeSetAction(macro, action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.GuideLedBrightness:
                    ApplyGuideLedBrightnessAction(macro, action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ToggleVcButton:
                    // Extended twin of the Gamepad-path latch write (issue #9
                    // wave 1b, direction #561). Application happens per frame
                    // in EvaluateSlotMacrosExtended via the wide button words.
                    ApplyVcButtonLatchWrite(macro, action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ToggleKey:
                    // Direction-aware latch write (audit #2 M4), the same
                    // helper the Gamepad path uses.
                    ApplyKeyLatchWrite(macro, action);
                    AdvanceAction(macro);
                    break;

                // v18 latch family, Extended twins.
                case MacroActionType.ToggleMouseButton:
                    ApplyMouseLatchWrite(macro, action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ToggleVcAxis:
                    action.VcAxisToggleLatched = !action.VcAxisToggleLatched;
                    action.LatchCause = _currentMacroCause;
                    if (action.VcAxisToggleLatched) ResetLatchPulsePhase(action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.AxisSetLatched:
                    // #251 ladder step: SET semantics, not a flip. Clear the
                    // sibling steps on the same axis first so a ladder
                    // REPLACES the value press by press, then latch self.
                    // The latch pass applies the value each frame, parked or
                    // not, which is what makes a combo-break ladder hold.
                    ExecuteAxisSetLatched(macro, action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.AxisLatchRelease:
                    // #251 nullify key: clear axis latches (ladder steps and
                    // axis toggles) for the target, or ALL axes on None,
                    // across every macro the evaluator is walking.
                    ExecuteAxisLatchRelease(action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ToggleWheel:
                    action.WheelToggleLatched = !action.WheelToggleLatched;
                    action.LatchCause = _currentMacroCause;
                    if (action.WheelToggleLatched)
                    {
                        action.RepeatKeyLastFireUtc = DateTime.MinValue;
                        ResetPressureTurboPhase(action);
                    }
                    AdvanceAction(macro);
                    break;

                case MacroActionType.GyroRecenter:
                    ApplyGyroRecenterAction(macro);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.CenterMouseSteering:
                    ApplyCenterMouseSteeringAction(macro);
                    AdvanceAction(macro);
                    break;

                // Slot-level actions, mirrored from the Gamepad loop. All
                // three effects are output-type-independent (a global
                // overlay request, a slot-keyed gyro latch, and a shift-
                // runtime write, none touching the Gamepad state), but slot
                // routing is exclusive: a raw-HID surface runs THIS loop
                // and never the Gamepad one. Without these cases the macro
                // editor still offered the actions on an Extended slot and
                // they silently did nothing. SwitchLayer was worse than
                // inert: with no case the default branch never advanced
                // the action, so the run re-dispatched the same no-op
                // every tick with CurrentActionIndex frozen.
                case MacroActionType.ToggleTouchpadOverlay:
                    ToggleTouchpadOverlayRequested = true;
                    PadForge.Services.UiWake.Request();
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ToggleScreenOverlay:
                    RequestScreenOverlayToggle(action.ScreenOverlayNumber);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ToggleCrosshair:
                    RequestCrosshairToggle(action.CrosshairNumber);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ToggleMagnifier:
                    RequestMagnifierToggle();
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ToggleTouchController:
                    RequestTouchControllerToggle();
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ShowTouchControllerPad:
                    RequestTouchControllerPad(action.TouchControllerPadStep, action.TouchControllerPadName);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ProfileShortcut:
                    RunProfileShortcutAction(action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.ProblemRecording:
                    RunProblemRecordingAction(action);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.SetGyroEngaged:
                    SetGyroEngagedFromMacro(macro, action.SetGyroEngagedMode);
                    AdvanceAction(macro);
                    break;

                case MacroActionType.SwitchLayer:
                {
                    // One-shot layer switch (#377) on the macro's own slot,
                    // the Gamepad twin's exact case: the helper validates
                    // the mask and writes the shift runtime with the Latch
                    // discipline.
                    int slotIndex = macro.PadIndex;
                    if (slotIndex >= 0 && slotIndex < MaxPads)
                        ApplyMacroLayerSwitch(slotIndex, action.SwitchLayerMask);
                    AdvanceAction(macro);
                    break;
                }

                case MacroActionType.OpenMenu:
                    // The twin of the slot-macro dispatch above (#630).
                    OpenMenuFromMacro(macro.PadIndex, action.OpenMenuId);
                    AdvanceAction(macro);
                    break;
            }
        }

        /// <summary>Apply a macro LightbarModeSet target to one device's
        /// config, translating the legacy InputReactive* values into
        /// the v3.2+ overlay model: LightbarMode parked at the
        /// PlayerNumber default, InputReactiveMode = corresponding
        /// overlay variant. The parking mirrors the loader's LightingRev
        /// migration in SettingsService.ApplyDeviceSlotConfigData: the
        /// v4 idle base is the player floor, and a macro that wants the
        /// old black base can target the now-deliberate Off instead.
        /// Non-reactive base modes (including Off = hard black and
        /// PlayerNumber = the floor) set LightbarMode directly and
        /// leave the overlay alone, so users can layer macros. A macro
        /// can switch the base to Rainbow while the user's overlay
        /// continues to flash on each press.</summary>
        private static void ApplyLightbarModeSetMigrated(DeviceSlotConfig devCfg, LightbarMode target)
        {
            switch (target)
            {
                case LightbarMode.InputReactive:
                    devCfg.InputReactiveMode = InputReactiveMode.Random;
                    devCfg.LightbarMode = LightbarMode.PlayerNumber;
                    break;
                case LightbarMode.InputReactiveCycle:
                    devCfg.InputReactiveMode = InputReactiveMode.Cycle;
                    devCfg.LightbarMode = LightbarMode.PlayerNumber;
                    break;
                case LightbarMode.InputReactiveFixed:
                    devCfg.InputReactiveMode = InputReactiveMode.Fixed;
                    devCfg.LightbarMode = LightbarMode.PlayerNumber;
                    break;
                default:
                    devCfg.LightbarMode = target;
                    break;
            }
        }

        /// <summary>The one canonical MacroAxisTarget → Extended word-array
        /// index map. Every raw-path axis write and the #237 yield gates
        /// resolve through this so the map can never drift between
        /// siblings. -1 = unmapped. With no layout in scope this is the
        /// default 2-stick/2-trigger packing (LX0 LY1 LT2 RX3 RY4 RT5);
        /// with the slot's layout it follows ComputeAxisLayout's interleave
        /// formula (audit 2026-07-25, C34), so a Nintendo 2/0 layout
        /// resolves RightStickX to 2 and drops the trigger targets instead
        /// of corrupting a stick channel.</summary>
        internal static int MacroAxisTargetToRawIndex(MacroAxisTarget target)
            => MacroAxisTargetToRawIndex(target, _currentRawLayout);

        /// <summary>Layout-explicit overload. The ambient
        /// <see cref="_currentRawLayout"/> is only correct for callers running
        /// INSIDE EvaluateSlotMacrosExtended for that same slot: it is a static
        /// stamped from the first non-null macro's PadIndex and it still holds
        /// that value after the call returns. The macro RECORDER reads these
        /// axes from the UI thread for an unrelated pad, so it must pass its
        /// own slot's layout or it resolves the previous Extended slot's
        /// interleave and records the wrong channel.</summary>
        internal static int MacroAxisTargetToRawIndex(MacroAxisTarget target,
            PadForge.Engine.CustomControllerLayout? layout)
        {
            var layOpt = layout;
            if (layOpt == null)
            {
                return target switch
                {
                    MacroAxisTarget.LeftStickX => 0,
                    MacroAxisTarget.LeftStickY => 1,
                    MacroAxisTarget.RightStickX => 3,
                    MacroAxisTarget.RightStickY => 4,
                    MacroAxisTarget.LeftTrigger => 2,
                    MacroAxisTarget.RightTrigger => 5,
                    _ => -1
                };
            }
            var lay = layOpt.Value;
            int sticks = lay.Sticks, trigs = lay.Triggers;
            int interleave = System.Math.Min(sticks, trigs);
            // Mirrors ExtendedSlotConfig.ComputeAxisLayout /
            // CustomControllerLayout.IsTriggerSlot: interleaved
            // (X, Y, trigger) groups, then trailing stick pairs, then
            // trailing triggers one at a time.
            int StickX(int n) => n < interleave ? n * 3 : interleave * 3 + (n - interleave) * 2;
            int Trig(int n) => n < interleave
                ? n * 3 + 2
                : interleave * 3 + System.Math.Max(0, sticks - interleave) * 2 + (n - interleave);
            return target switch
            {
                MacroAxisTarget.LeftStickX => sticks >= 1 ? StickX(0) : -1,
                MacroAxisTarget.LeftStickY => sticks >= 1 ? StickX(0) + 1 : -1,
                MacroAxisTarget.RightStickX => sticks >= 2 ? StickX(1) : -1,
                MacroAxisTarget.RightStickY => sticks >= 2 ? StickX(1) + 1 : -1,
                MacroAxisTarget.LeftTrigger => trigs >= 1 ? Trig(0) : -1,
                MacroAxisTarget.RightTrigger => trigs >= 2 ? Trig(1) : -1,
                _ => -1
            };
        }

        private static void ApplyAxisActionRaw(ref RawHidState raw, MacroAction action)
        {
            int axisIndex = MacroAxisTargetToRawIndex(action.AxisTarget);
            if (axisIndex < 0 || raw.Axes == null || axisIndex >= raw.Axes.Length) return;
            // Trigger channels rest at short.MinValue and span the full
            // signed word (audit 2026-07-25, C36): the editor's AxisValue
            // is the 0..32767 pull scale, so writing it raw parked 0% at
            // the channel MIDPOINT (half-pulled). Same doubling the Add
            // twin ships; the Set/Hold/latch family routed through here
            // was the only writer without it.
            bool isTrigger = action.AxisTarget == MacroAxisTarget.LeftTrigger
                || action.AxisTarget == MacroAxisTarget.RightTrigger;
            raw.Axes[axisIndex] = isTrigger
                // Doubling is the FAMILY convention: the Add twins at
                // ~3513 / ~3516 / ~4827 all use it, so a 100% editor value
                // lands at 32766, one LSB short of full scale, everywhere
                // alike. Round 34 tried exact 65535/32767 scaling here and
                // reverted it: making one member exact while its siblings
                // double is a real inconsistency, and the shortfall is
                // 0.0015% with no consumer that tests for exact maximum.
                ? (short)Math.Clamp(short.MinValue + (int)action.AxisValue * 2, short.MinValue, short.MaxValue)
                : RawStickValue(action);
        }

        /// <summary>A step's value as a raw stick axis takes it. A positive
        /// one pushes a stick up on every controller, and a raw stick counts
        /// its Y down, so its Y takes the value with its sign turned. A step
        /// saved through 7.0.0 keeps the way it pushes by its value
        /// (SettingsService.LoadMacroFromData).</summary>
        private static short RawStickValue(MacroAction action)
            => action.AxisTarget is MacroAxisTarget.LeftStickY or MacroAxisTarget.RightStickY
                ? NegateAxis(action.AxisValue) : action.AxisValue;

        /// <summary>Extended twin of <see cref="ApplyAxisAddAction"/>
        /// (#237): signed addition in the word-array frame, clamped.
        /// Trigger channels rest at short.MinValue and span the full
        /// signed word, so the add doubles onto that span exactly like
        /// the Gamepad path's pull scale (audit 2026-07-25, C36: the
        /// old text here claimed no rescale applies, and the Set/Hold
        /// writer inherited that wrong frame).</summary>
        private static void ApplyAxisAddActionRaw(ref RawHidState raw, MacroAction action)
        {
            int axisIndex = MacroAxisTargetToRawIndex(action.AxisTarget);
            if (axisIndex < 0 || axisIndex >= raw.Axes.Length) return;
            // Trigger channels span the full signed word from a MinValue
            // rest, so the add doubles onto that span exactly like the
            // Gamepad path's pull scale. Without it "+100%" only reached
            // the midpoint from rest and the UI's percent lied per slot
            // shape. Sticks add in the signed frame, Y with its sign turned
            // (RawStickValue).
            bool isTrigger = action.AxisTarget == MacroAxisTarget.LeftTrigger
                || action.AxisTarget == MacroAxisTarget.RightTrigger;
            int add = isTrigger ? action.AxisValue * 2 : RawStickValue(action);
            raw.Axes[axisIndex] = (short)Math.Clamp(
                raw.Axes[axisIndex] + add, short.MinValue, short.MaxValue);
        }

        /// <summary>Proportional deflection (#251), the raw twin. The raw
        /// trigger channels span the full signed word from a MinValue
        /// rest, so the scale runs on the PULL (distance from MinValue),
        /// not the raw signed value: scaling the signed frame directly
        /// would move a resting trigger, and -100% must land at rest, not
        /// at the span's midpoint.</summary>
        private static void ApplyAxisScaleActionRaw(ref RawHidState raw, MacroAction action)
        {
            int axisIndex = MacroAxisTargetToRawIndex(action.AxisTarget);
            if (axisIndex < 0 || axisIndex >= raw.Axes.Length) return;
            double factor = 1.0 + action.AxisValue / 32767.0;
            if (factor < 0) factor = 0;
            bool isTrigger = action.AxisTarget == MacroAxisTarget.LeftTrigger
                || action.AxisTarget == MacroAxisTarget.RightTrigger;
            if (isTrigger)
            {
                double pull = raw.Axes[axisIndex] - (double)short.MinValue;
                raw.Axes[axisIndex] = (short)Math.Clamp(
                    short.MinValue + pull * factor, short.MinValue, short.MaxValue);
            }
            else
            {
                raw.Axes[axisIndex] = (short)Math.Clamp(
                    raw.Axes[axisIndex] * factor, short.MinValue, short.MaxValue);
            }
        }

        // ─────────────────────────────────────────────
        //  Volume macro lane
        // ─────────────────────────────────────────────

        // The System Volume and App Volume actions run every frame while their
        // macro is active, and applying them on the poll thread put the audio
        // service's calls there: an endpoint write per change, four volume
        // keys and a second write for the OSD, and for App Volume a pass over
        // every audio session that named each session's process. The poll
        // thread now posts the newest target, and a worker applies the posted
        // targets every VolumeWorkerPeriodMs through the same SetSystemVolume
        // and SetAppVolume, whose change detection, OSD correction window and
        // retry cooldowns are all measured in time and hold as they were.
        private readonly object _volumeLock = new();
        private bool _systemVolumePosted;
        private float _systemVolumeTarget;
        private bool _systemVolumeOsd;
        private readonly Dictionary<string, float> _appVolumePosted = new(StringComparer.OrdinalIgnoreCase);
        private long _volumePostedMs;
        private bool _volumeWorkerRunning;

        /// <summary>How often the volume worker applies the posted targets.
        /// Tests shorten it.</summary>
        internal int VolumeWorkerPeriodMs = 5;

        /// <summary>How long the volume worker runs on with nothing posted
        /// before it ends. Tests shorten it.</summary>
        internal int VolumeWorkerIdleMs = 2_000;

        /// <summary>What the worker runs for a posted target, SetSystemVolume
        /// and SetAppVolume when null. Tests replace them.</summary>
        internal Action<float, bool> SystemVolumeApply;
        internal Action<float, string> AppVolumeApply;

        // The cause of the macro that posted the System Volume target, which
        // the worker's volume keys send with (#600), and whether its slot was
        // restricted, which sends none of them (#138).
        private OutputCause _systemVolumeCause;
        private bool _systemVolumeRestricted;

        /// <summary>Posts the System Volume target for the worker. Never
        /// waits on the audio service. Poll thread.</summary>
        internal void PostSystemVolume(float volume, bool showOsd)
        {
            lock (_volumeLock)
            {
                _systemVolumeTarget = volume;
                _systemVolumeOsd = showOsd;
                _systemVolumeCause = _currentMacroCause;
                _systemVolumeRestricted = _currentMacroSlotRestricted;
                _systemVolumePosted = true;
                NoteVolumePostLocked();
            }
        }

        /// <summary>Posts the App Volume target for one process. Never waits
        /// on the audio service. Poll thread.</summary>
        internal void PostAppVolume(float volume, string processName)
        {
            lock (_volumeLock)
            {
                _appVolumePosted[processName] = volume;
                NoteVolumePostLocked();
            }
        }

        private void NoteVolumePostLocked()
        {
            _volumePostedMs = Environment.TickCount64;
            if (_volumeWorkerRunning) return;
            _volumeWorkerRunning = true;
            new Thread(VolumeWorker) { IsBackground = true, Name = "PadForge Volume" }.Start();
        }

        /// <summary>Applies the targets posted since its last pass, one pass
        /// every VolumeWorkerPeriodMs, and ends once nothing has been posted
        /// for VolumeWorkerIdleMs. The only caller of SetSystemVolume and
        /// SetAppVolume, so their state has one thread.</summary>
        private void VolumeWorker()
        {
            var apps = new List<KeyValuePair<string, float>>();
            while (true)
            {
                bool system;
                float systemTarget;
                bool osd;
                apps.Clear();
                lock (_volumeLock)
                {
                    if (!_systemVolumePosted && _appVolumePosted.Count == 0
                        && Environment.TickCount64 - _volumePostedMs >= VolumeWorkerIdleMs)
                    {
                        _volumeWorkerRunning = false;
                        return;
                    }
                    system = _systemVolumePosted;
                    systemTarget = _systemVolumeTarget;
                    osd = _systemVolumeOsd;
                    _systemVolumePosted = false;
                    apps.AddRange(_appVolumePosted);
                    _appVolumePosted.Clear();
                }
                if (system)
                {
                    try
                    {
                        var apply = SystemVolumeApply;
                        if (apply != null) apply(systemTarget, osd);
                        else SetSystemVolume(systemTarget, osd);
                    }
                    catch { }
                }
                foreach (var app in apps)
                {
                    try
                    {
                        var apply = AppVolumeApply;
                        if (apply != null) apply(app.Value, app.Key);
                        else SetAppVolume(app.Value, app.Key);
                    }
                    catch { }
                }
                Thread.Sleep(VolumeWorkerPeriodMs);
            }
        }

        // ─────────────────────────────────────────────
        //  System volume control for SystemVolume macro action
        // ─────────────────────────────────────────────

        /// <summary>Back-off between COM retries after an audio failure.
        /// Long enough that a persistently broken audio stack is not
        /// hammered every polling tick, short enough that plugging a
        /// headset back in restores volume macros on its own.</summary>
        private const long AudioComRetryCooldownMs = 2000;

        private IAudioEndpointVolume _audioEndpointVolume;
        // Retry deadline, not a permanent latch. A COM failure here is
        // usually TRANSIENT (audio service restart, default-device switch,
        // a device unplugged mid-call), and latching a bool killed every
        // volume macro for the rest of the session with no way back short of
        // restarting PadForge. On failure the cached interface is dropped so
        // the retry re-resolves the CURRENT default endpoint, which also
        // fixes volume macros silently driving the OLD device after the user
        // switched outputs (round 34).
        private long _audioEndpointRetryAtMs;
        private float _lastSetVolume = -1f;
        private DateTime _lastOsdTriggerTime;

        private const ushort VK_VOLUME_UP = 0xAF;
        private const ushort VK_VOLUME_DOWN = 0xAE;

        /// <summary>The net-zero volume key pair that brings up the volume
        /// flyout, sent with the cause of the macro that posted the target,
        /// and not sent for a restricted slot's. Volume worker.</summary>
        internal void SendVolumeOsdKeys()
        {
            OutputCause cause;
            bool restricted;
            lock (_volumeLock)
            {
                cause = _systemVolumeCause;
                restricted = _systemVolumeRestricted;
            }
            // A slot fed by a gamepad-only peer sends no keystroke (#138).
            // The restriction is the posting slot's, never the slot the poll
            // thread is on now, so these four go out through the queue and
            // not through SendKeyInput, which reads the poll thread's flag.
            if (restricted) return;
            QueueVolumeKey(VK_VOLUME_UP, keyUp: false, cause);
            QueueVolumeKey(VK_VOLUME_UP, keyUp: true, cause);
            QueueVolumeKey(VK_VOLUME_DOWN, keyUp: false, cause);
            QueueVolumeKey(VK_VOLUME_DOWN, keyUp: true, cause);
        }

        private static void QueueVolumeKey(ushort vk, bool keyUp, OutputCause cause)
        {
            var (key, scan, flags) = MacroKeyEvent(vk, keyUp);
            QueueKeyboardOutput(key, scan, flags, cause);
        }

        /// <summary>
        /// Sets the Windows system master volume. Uses change detection to avoid
        /// redundant COM calls every polling cycle. Triggers the modern volume
        /// flyout OSD via a net-zero volume key pair, rate-limited to ~5 Hz.
        /// </summary>
        private void SetSystemVolume(float volume, bool showOsd = true)
        {
            if (AudioEndpointAccess.Refuses) return;
            volume = Math.Clamp(volume, 0f, 1f);

            // Skip if the volume hasn't changed (within ~0.4% tolerance = 1/256).
            // After an OSD trigger, keep correcting for 150ms to counteract
            // the async VK_VOLUME key events that land after the COM correction.
            bool inCorrectionWindow = (DateTime.UtcNow - _lastOsdTriggerTime).TotalMilliseconds < 150;
            if (!inCorrectionWindow && Math.Abs(volume - _lastSetVolume) < 0.004f)
                return;

            if (Environment.TickCount64 < _audioEndpointRetryAtMs) return;

            try
            {
                if (_audioEndpointVolume == null)
                {
                    var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorClass();
                    enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out var device);
                    var iid = typeof(IAudioEndpointVolume).GUID;
                    device.Activate(ref iid, 1 /* CLSCTX_INPROC_SERVER */, IntPtr.Zero, out var iface);
                    _audioEndpointVolume = (IAudioEndpointVolume)iface;
                }

                var emptyGuid = Guid.Empty;
                _audioEndpointVolume.SetMasterVolumeLevelScalar(volume, ref emptyGuid);
                // Record only once the write has LANDED. Stamping it above the
                // retry gate and the COM call meant a skipped or throwing write
                // still registered the target as applied, and the dedup at the
                // top then swallowed every retry at that same volume. The
                // requested level was silently never reached until the user
                // picked a different one.
                _lastSetVolume = volume;

                // Trigger the modern Windows volume flyout OSD by sending a
                // net-zero VK_VOLUME_UP + VK_VOLUME_DOWN pair, then immediately
                // re-setting the exact target volume to correct any rounding.
                // Rate-limited to every 200ms (~5 Hz) to avoid input queue spam.
                if (showOsd)
                {
                    var now = DateTime.UtcNow;
                    if ((now - _lastOsdTriggerTime).TotalMilliseconds >= 200)
                    {
                        SendVolumeOsdKeys();
                        // Re-set exact volume to undo the ±2% from the key events.
                        _audioEndpointVolume.SetMasterVolumeLevelScalar(volume, ref emptyGuid);
                        _lastOsdTriggerTime = now;
                    }
                }
            }
            catch
            {
                // Drop the (possibly stale or dead) endpoint and back off
                // briefly instead of disabling the feature forever.
                _audioEndpointVolume = null;
                _audioEndpointRetryAtMs = Environment.TickCount64 + AudioComRetryCooldownMs;
            }
        }

        // ─────────────────────────────────────────────
        //  Per-app volume control for AppVolume macro action
        // ─────────────────────────────────────────────

        private IAudioSessionManager2 _audioSessionManager;
        private long _audioSessionRetryAtMs;

        /// <summary>
        /// Per-process change-detection: tracks the last volume set for each process name
        /// to avoid redundant COM enumeration every polling cycle.
        /// </summary>
        private readonly Dictionary<string, float> _lastAppVolumes = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Sets the volume for all audio sessions belonging to the specified process name
        /// in the Windows audio mixer. Enumerates sessions via IAudioSessionManager2.
        /// </summary>
        private void SetAppVolume(float volume, string processName)
        {
            volume = Math.Clamp(volume, 0f, 1f);

            // Change detection per process name.
            if (_lastAppVolumes.TryGetValue(processName, out float last) && Math.Abs(volume - last) < 0.004f)
                return;

            if (Environment.TickCount64 < _audioSessionRetryAtMs) return;

            bool wrote = false;
            try
            {
                if (_audioSessionManager == null)
                {
                    var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorClass();
                    enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out var device);
                    var iid = typeof(IAudioSessionManager2).GUID;
                    device.Activate(ref iid, 1 /* CLSCTX_INPROC_SERVER */, IntPtr.Zero, out var iface);
                    _audioSessionManager = (IAudioSessionManager2)iface;
                }

                _audioSessionManager.GetSessionEnumerator(out var sessionEnum);
                sessionEnum.GetCount(out int count);

                for (int i = 0; i < count; i++)
                {
                    IntPtr pSession = IntPtr.Zero;
                    try
                    {
                        sessionEnum.GetSession(i, out pSession);
                        if (pSession == IntPtr.Zero) continue;

                        // Direct vtable call — QI for IAudioSessionControl2 fails from elevated processes.
                        if (!AudioSessionHelper.TryGetSessionProcessId(pSession, out uint pid) || pid == 0)
                            continue;

                        // One limited query of this process. ProcessName on a
                        // process it cannot open walks every process, 245 to
                        // 639 ms on a PC with about 480 processes.
                        string exeName = ProcessImage.NameOf(pid);
                        if (exeName == null) continue;

                        if (!exeName.Equals(processName, StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (AudioSessionHelper.TrySetSessionVolume(pSession, volume)) wrote = true;
                    }
                    catch { }
                    finally
                    {
                        if (pSession != IntPtr.Zero)
                            Marshal.Release(pSession);
                    }
                }

                // Recorded only when a session was actually WRITTEN, not
                // merely when the enumeration finished without throwing. The
                // comment already named this failure and the code did not
                // check for it: a pass that matched no session, or whose
                // write was refused, stamped the level as applied anyway, and
                // the change detection above then swallowed every retry at
                // that level. A macro armed before its target process starts
                // therefore never reached it, because an axis sitting steady
                // inside the detection band never asks again.
                //
                // A pass that wrote nothing leaves the entry absent so the
                // next one retries, and takes the same cooldown the COM
                // failures take so an absent process cannot re-enumerate
                // every session at poll rate.
                if (wrote) _lastAppVolumes[processName] = volume;
                else _audioSessionRetryAtMs = Environment.TickCount64 + AudioComRetryCooldownMs;
            }
            catch
            {
                // Same retry-not-latch policy as the master endpoint above.
                _audioSessionManager = null;
                _audioSessionRetryAtMs = Environment.TickCount64 + AudioComRetryCooldownMs;
            }
        }

        /// <summary>
        /// Whether a slot-axis macro trigger passes, on the 0..1 read both
        /// evaluators take. A stick rests at the middle of that read, so its
        /// direction is measured from there, and Any passes a push past the
        /// threshold either way. A trigger rests at 0 and moves one way, so a
        /// direction has no meaning on it and the threshold is the pull: the
        /// #443 rule for shift activators. A recorded trigger is stamped
        /// Positive, and measuring it from the middle made a 50% threshold
        /// engage at 75% pull and a Negative one read true at rest.
        /// </summary>
        internal static bool AxisTriggerPasses(MacroAxisTarget target, MacroAxisDirection dir, float val, float threshold)
        {
            if (target is MacroAxisTarget.LeftTrigger or MacroAxisTarget.RightTrigger)
                return val >= threshold;
            return dir switch
            {
                MacroAxisDirection.Positive => val >= 0.5f + threshold * 0.5f,
                MacroAxisDirection.Negative => val <= 0.5f - threshold * 0.5f,
                _ => Math.Abs(val - 0.5f) * 2f >= threshold,
            };
        }

        /// <summary>
        /// Reads the current value of a source axis from the Gamepad state
        /// and returns it as a 0.0–1.0 float suitable for volume.
        /// </summary>
        internal static float ReadAxisAsVolume(in Gamepad gp, MacroAxisTarget target)
        {
            return target switch
            {
                // Sticks: -32768..32767 → 0..1
                MacroAxisTarget.LeftStickX => (gp.ThumbLX + 32768f) / 65535f,
                MacroAxisTarget.LeftStickY => (gp.ThumbLY + 32768f) / 65535f,
                MacroAxisTarget.RightStickX => (gp.ThumbRX + 32768f) / 65535f,
                MacroAxisTarget.RightStickY => (gp.ThumbRY + 32768f) / 65535f,
                // Triggers: 0..65535 → 0..1
                MacroAxisTarget.LeftTrigger => gp.LeftTrigger / 65535f,
                MacroAxisTarget.RightTrigger => gp.RightTrigger / 65535f,
                _ => 0f
            };
        }

        /// <summary>
        /// Reads the current value of a source axis from a RawHidState
        /// and returns it as a 0.0–1.0 float suitable for volume.
        /// </summary>
        internal static float ReadAxisAsVolumeRaw(in RawHidState raw, MacroAxisTarget target)
            => ReadAxisAsVolumeRaw(in raw, target, _currentRawLayout);

        /// <summary>Layout-explicit overload, for callers that are NOT running
        /// inside EvaluateSlotMacrosExtended for the slot being read. See
        /// MacroAxisTargetToRawIndex's overload for why the ambient static is
        /// wrong off the poll thread.</summary>
        internal static float ReadAxisAsVolumeRaw(in RawHidState raw, MacroAxisTarget target,
            PadForge.Engine.CustomControllerLayout? layout)
        {
            // Layout-aware, exactly like every macro axis WRITE. The hardcoded
            // LX0/LY1/LT2/RX3/RY4/RT5 map this used is only correct for a
            // 2-stick/2-trigger shape, so on any other Extended layout the read
            // landed on a different channel than the write. MacroAxisTargetToRawIndex
            // falls back to that same table when no layout is set, so nothing
            // changes for the common case.
            int axisIndex = MacroAxisTargetToRawIndex(target, layout);
            if (axisIndex < 0 || raw.Axes == null || axisIndex >= raw.Axes.Length)
                return 0f;
            // Raw axes are short (-32768..32767) → 0..1
            return (raw.Axes[axisIndex] + 32768f) / 65535f;
        }

        /// <summary>
        /// Reads an axis value from a physical input device's raw InputState.
        /// Returns 0.0-1.0.
        ///
        /// <para>CustomInputState.Axis is UNSIGNED 0..65535 with 32768 at
        /// rest: every writer stores it that way (SdlDeviceWrapper's
        /// "(ushort)(v - short.MinValue)" and trigger "v * 65535 / 32767",
        /// SdlMouseWrapper's AxisCenter clamp). The old body added another
        /// 32768 as if the value were a signed short, which mapped the real
        /// range onto 0.5..1.5: rest read 1.0, full negative read 0.5, and
        /// full positive saturated past 1. Volume macros sat pinned near
        /// maximum and the mouse twin below could never produce a negative
        /// deflection (round 34).</para>
        /// </summary>
        private float ReadAxisFromDevice(MacroAction action)
            => ReadAxisFromDevice(action, out _);

        /// <summary>The same read, giving the device that answered, or null
        /// when none did. Absence and a real zero are the same number on this
        /// scale, so a caller that maps the value onto a signed range has to
        /// know which it got.</summary>
        private float ReadAxisFromDevice(MacroAction action, out UserDevice source)
        {
            source = null;
            if (action.SourceDeviceGuid == Guid.Empty || action.SourceDeviceAxisIndex < 0)
                return 0f;
            var device = FindFirstDeviceByInstanceGuid(action.SourceDeviceGuid);
            if (!TryReadAxis(device, action.SourceDeviceAxisIndex, out int value)) return 0f;
            source = device;
            return value / 65535f;
        }

        /// <summary>The value of a device's axis by the index a step or a
        /// trigger's entry stores: the axes first, then the sliders from
        /// ProgramAxis.FirstSlider on.
        /// False when the device is away or has no such axis.</summary>
        private static bool TryReadAxis(UserDevice device, int index, out int value)
        {
            value = 0;
            var state = device?.InputState;
            if (state == null || index < 0) return false;
            bool slider = index >= ProgramAxis.FirstSlider;
            var values = slider ? state.Sliders : state.Axis;
            if (slider) index -= ProgramAxis.FirstSlider;
            if (values == null || index >= values.Length) return false;
            value = values[index];
            return true;
        }

        // "Axis 0", "Axis 1"... and behind them "Slider 0", "Slider 1"...: the
        // names the rest rule takes, by the index a step stores, made once.
        private static readonly string[] s_axisNames = MakeAxisNames();

        private static string[] MakeAxisNames()
        {
            var names = new string[ProgramAxis.End];
            for (int i = 0; i < names.Length; i++)
                names[i] = i < ProgramAxis.FirstSlider ? "Axis " + i : "Slider " + (i - ProgramAxis.FirstSlider);
            return names;
        }

        /// <summary>The name of an axis or slider by the index a step stores,
        /// or null when the index names none.</summary>
        internal static string AxisNameOf(int index)
            => index >= 0 && index < s_axisNames.Length ? s_axisNames[index] : null;

        /// <summary>
        /// Reads an axis value from a physical input device as a -1..+1 deflection for mouse movement.
        /// An axis that rests at one end, a trigger's or a pedal's, pushes one way: 0 at rest, +1 pulled
        /// all the way. A corner of a Balance Board pushes with the weight on it.
        /// </summary>
        private float ReadAxisFromDeviceAsMouse(MacroAction action)
        {
            float vol = ReadAxisFromDevice(action, out var device);
            // An unavailable source rests, it does not deflect. The volume
            // scale puts rest at 0.5 and absence at 0, and mapping that to
            // the symmetric range turned "the device is gone" into full
            // negative. Mouse move and scroll are continuous, so an offline
            // or unbound source pushed the cursor at full rate every frame.
            if (device == null) return 0f;
            // The corners of a Balance Board, its axes 0, 1, 3 and 4, count up
            // from the middle, each from a zero of its own. Until the board has
            // told its calibration, nothing says where that is.
            int axis = action.SourceDeviceAxisIndex;
            if (device.IsBalanceBoard && axis is 0 or 1 or 3 or 4)
            {
                var cal = PadForge.Engine.Common.Mapping.SourceCoercion.BalanceCalibrationProvider?.Invoke(device.InstanceGuidString);
                if (cal == null || cal.Length < 12 || !TryReadAxis(device, axis, out int count)) return 0f;
                return Math.Max(0f, (count - 32768 - cal[(axis > 2 ? axis - 1 : axis) * 3]) / 32767f);
            }
            // The end the axis lay at when it was picked, a pedal's.
            if (action.SourceDeviceAxisRest != 0) return action.SourceDeviceAxisRest > 0 ? 1f - vol : vol;
            // A trigger's middle is not its rest: read as one, a trigger
            // nobody touches pushed the cursor the other way at full rate.
            if (AxisRestsAtZero(s_axisNames[axis], device)) return vol;
            // Convert 0..1 to -1..+1 for symmetric deflection
            return (vol - 0.5f) * 2f;
        }

        // ─────────────────────────────────────────────
        //  Mouse output for MouseMove / MouseButton / MouseScroll
        // ─────────────────────────────────────────────

        private const uint INPUT_MOUSE = 0;
        private const uint MOUSEEVENTF_MOVE = 0x0001;
        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;
        private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
        private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
        private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
        private const uint MOUSEEVENTF_XDOWN = 0x0080;
        private const uint MOUSEEVENTF_XUP = 0x0100;
        private const uint MOUSEEVENTF_WHEEL = 0x0800;
        private const uint MOUSEEVENTF_HWHEEL = 0x1000;
        private const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
        private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;

        // Accumulated mouse-move delta (macro actions, the KBM virtual
        // controller's continuous lanes and the devices that watch this PC).
        // Written by the poll thread every pass and by the threads those
        // devices are heard on, drained by the dedicated mouse-injector
        // thread (FlushPendingInput). Keeping SendInput OFF the poll thread is
        // what stops a mouse-move macro from collapsing the input loop:
        // injected mouse movement is processed synchronously (it traverses every
        // process's low-level mouse hook chain plus the cursor/DWM update), so a
        // per-poll SendInput can cost milliseconds and drag the loop to ~200 Hz.
        // Two MouseMove actions (X + Y) used to fire two SendInputs per poll; now
        // they just add into these fields and one flush injects the batched delta.
        private static int _pendingMouseDx;
        private static int _pendingMouseDy;
        private static int _pendingScroll;
        private static int _pendingScrollH;
        private static readonly INPUT[] _mouseInjectBuf = new INPUT[1];

        // The same four lanes for movement a program fed or nothing proved
        // the person's own (OutputCause), kept apart so ProgramInputGate
        // can hold them while the person's own movement goes out. The cause
        // is the last such producer's, read with the deltas.
        private static int _markedMouseDx;
        private static int _markedMouseDy;
        private static int _markedScroll;
        private static int _markedScrollH;
        private static int _markedCause;

        // The ordered output queue. Every key and button event PadForge
        // injects (the macros, the Keyboard + Mouse virtual controller, the
        // On-Screen Keyboard, the devices that watch this PC) goes in here,
        // never to SendInput on the thread that made it. SendInput waits on
        // every program's low-level hook for each event it injects, measured
        // at 31 ms a key against a 30 ms hook, so a key sent on the poll
        // thread held the poll loop for as long as the slowest hook ran. The
        // injector thread sends the queue in order (FlushPendingInput). A
        // ring of INPUTs, grown only when a burst outgrows it, so the steady
        // state allocates nothing. Producers hold _injectQueueLock only to
        // copy events in, and the drainer only to copy them out, never across
        // a SendInput.
        private static readonly object _injectQueueLock = new();
        private static INPUT[] _injectQueue = new INPUT[1024];
        private static int _injectQueueHead;
        private static int _injectQueueCount;

        // The queue's entries: how many events each producer's batch holds,
        // in order beside the event ring. The drain sends each entry as its
        // own SendInput call, as each key event went out before the queue.
        // One call for a tap's down and up queued while the injector sat in
        // a slow hook would give both one timestamp, a press of no length
        // (Individual calls, docs virtual-controllers.md).
        private static int[] _injectEntries = new int[256];
        // Each entry's cause (OutputCause.Raw), beside its length.
        private static int[] _injectEntryCauses = new int[256];
        private static int _injectEntryHead;
        private static int _injectEntryCount;

        // The most events one entry holds, the Text Block's old chunk size
        // and the size of the drain's send buffer.
        private const int MaxEventsPerEntry = 4096;

        // One drainer at a time, so two threads draining (the injector, one
        // a stop left waiting for its poll thread, Stop's own last send)
        // never send the queue's entries out of order. The send buffer
        // belongs to the holder and fits the largest entry. 4096 events per
        // SendInput is the Text Block's old chunk size: AutoHotkey caps its
        // SendInput arrays because giant batches drop tail keystrokes.
        private static readonly object _injectDrainLock = new();
        private static readonly INPUT[] _injectSendBuf = new INPUT[MaxEventsPerEntry];

        // What Windows refused, under _injectDrainLock. While a prompt for
        // rights or the lock screen has the display, it takes no input of a
        // program. A key whose up got lost there would stay down until somebody
        // presses it again, so that up waits here, in its order, until Windows
        // takes it. The down of a mouse button that was refused is noted beside
        // them and never sent, so that a click that was refused whole leaves no
        // up: alone it would open a context menu or go a page back.
        private static readonly List<((uint Flags, uint What) Which, bool Up, INPUT Event)> _refused = new();
        private static volatile bool _upsWait;

        // A batch's events (a Text Block's slice, an On-Screen Keyboard tap, a
        // character of a device that watches), built here under its lock
        // before they are queued as one entry.
        private static readonly List<INPUT> _batchInputScratch = new();

        /// <summary>Poll thread: accumulate the desired mouse delta. Lock-free and
        /// syscall-free, so a mouse-move macro adds no per-poll SendInput cost. The
        /// injector thread flushes the accumulated delta with one SendInput.</summary>
        private static void SendMouseMoveInput(int dx, int dy)
        {
            if (_currentMacroSlotRestricted) return; // gamepad-only peer: no mouse
            AccumulateMouseMoveInput(dx, dy, _currentMacroCause);
        }

        /// <summary>Restriction-agnostic accumulate for the mouse-move lane.
        /// The KBM virtual controller feeds its continuous stick-to-mouse
        /// delta through here. Step 5 already zeroes a restricted slot's
        /// whole KbmRawState, so the macro-context flag above must not
        /// apply here (it holds whatever the LAST macro slot set).</summary>
        internal static void AccumulateMouseMoveInput(int dx, int dy, OutputCause cause)
        {
            if (dx == 0 && dy == 0) return;
            if (cause.IsOwn)
            {
                Interlocked.Add(ref _pendingMouseDx, dx);
                Interlocked.Add(ref _pendingMouseDy, dy);
            }
            else
            {
                Volatile.Write(ref _markedCause, cause.Raw);
                Interlocked.Add(ref _markedMouseDx, dx);
                Interlocked.Add(ref _markedMouseDy, dy);
            }
            SignalMouseWork();
        }

        /// <summary>Wakes the parked injector on the FIRST delta after an
        /// idle period. The armed flag keeps the steady per-pass accumulate
        /// path syscall-free: while the injector is actively batching, the
        /// flag stays 1 and no kernel Set fires.</summary>
        internal static int MouseWorkArmed;
        internal static readonly System.Threading.AutoResetEvent MouseWorkSignal = new(false);

        private static void SignalMouseWork()
        {
            if (Interlocked.CompareExchange(ref MouseWorkArmed, 1, 0) == 0)
                MouseWorkSignal.Set();
        }

        /// <summary>True while anything waits for the injector: a queued
        /// event or an unsent move or wheel delta.</summary>
        internal static bool HasPendingInput()
            => System.Threading.Volatile.Read(ref _injectQueueCount) != 0
            || System.Threading.Volatile.Read(ref _pendingMouseDx) != 0
            || System.Threading.Volatile.Read(ref _pendingMouseDy) != 0
            || System.Threading.Volatile.Read(ref _pendingScroll) != 0
            || System.Threading.Volatile.Read(ref _pendingScrollH) != 0
            || System.Threading.Volatile.Read(ref _markedMouseDx) != 0
            || System.Threading.Volatile.Read(ref _markedMouseDy) != 0
            || System.Threading.Volatile.Read(ref _markedScroll) != 0
            || System.Threading.Volatile.Read(ref _markedScrollH) != 0;

        private static INPUT MouseOutput(int dx, int dy, uint mouseData, uint flags) => new()
        {
            type = INPUT_MOUSE,
            u = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = mouseData, dwFlags = flags, dwExtraInfo = PadForge.Engine.Common.InputHookManager.OutputTag } }
        };

        private static INPUT KeyOutput(ushort vk, ushort scan, uint flags) => new()
        {
            type = INPUT_KEYBOARD,
            u = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = scan,
                    dwFlags = flags,
                    // PadForge's own output: the hooks and the Raw Input
                    // reader pass it by (OutputTag).
                    dwExtraInfo = PadForge.Engine.Common.InputHookManager.OutputTag
                }
            }
        };

        /// <summary>Queues events for the injector in order, with no system
        /// call but the injector's wake on the first event after an empty
        /// queue. The move and wheel deltas accumulated so far are sealed in
        /// ahead of them, each lane its own entry, so a move made before a
        /// click lands before it and one made after lands after. Deltas
        /// accumulated after the last seal stay in the accumulators and batch
        /// as before. The events are one entry, one SendInput call, split
        /// only past <see cref="MaxEventsPerEntry"/>.</summary>
        private static void QueueInputs(ReadOnlySpan<INPUT> events, OutputCause cause)
        {
            if (events.Length == 0) return;
            bool wake;
            lock (_injectQueueLock)
            {
                wake = _injectQueueCount == 0;
                SealAllMotion(cause);
                for (int off = 0; off < events.Length; off += MaxEventsPerEntry)
                {
                    int n = Math.Min(MaxEventsPerEntry, events.Length - off);
                    for (int i = 0; i < n; i++) AppendQueued(events[off + i]);
                    AppendEntry(n, cause);
                }
            }
            if (wake) MouseWorkSignal.Set();
        }

        /// <summary>Windows has 65,536 steps across the desktop, however wide it
        /// is. The one in a pixel's middle never lands on its
        /// neighbor.</summary>
        internal static int StepOf(int pixel, int length) => (int)((2L * pixel + 1) * 65536 / (2L * length));

        /// <summary>Puts the pointer on a pixel of the desktop, in order with
        /// the keys and the clicks: after the motion made before, ahead of what
        /// follows. A place that still waits when the next one comes is left
        /// out.</summary>
        /// <param name="desktop">The rectangle around all displays.</param>
        internal static void QueueMouseMoveTo(int x, int y, System.Windows.Int32Rect desktop, OutputCause cause)
        {
            const uint flags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK;
            var e = MouseOutput(StepOf(x - desktop.X, desktop.Width), StepOf(y - desktop.Y, desktop.Height), 0, flags);
            bool wake;
            lock (_injectQueueLock)
            {
                wake = _injectQueueCount == 0;
                SealAllMotion(cause);
                ref var last = ref _injectQueue[(_injectQueueHead + _injectQueueCount - 1) & (_injectQueue.Length - 1)];
                if (!wake && last.type == INPUT_MOUSE && last.u.mi.dwFlags == flags
                    && _injectEntryCauses[(_injectEntryHead + _injectEntryCount - 1) & (_injectEntryCauses.Length - 1)] == cause.Raw)
                    last = e;
                else
                {
                    AppendQueued(e);
                    AppendEntry(1, cause);
                }
            }
            if (wake) MouseWorkSignal.Set();
        }

        /// <summary>Drops what still waits of <paramref name="cause"/>, for a
        /// device that was stopped in the middle of a long text or of more
        /// clicks than Windows takes. What went up meanwhile still goes up, once
        /// for each key and button, since its down may be out already.</summary>
        internal static void TakeBack(OutputCause cause)
        {
            lock (_injectQueueLock)
            {
                var ups = new HashSet<(uint Flags, uint What)>();
                // Each entry leaves at the front, and those that stay join again at the end.
                for (int entries = _injectEntryCount; entries > 0; entries--)
                {
                    int n = TakeEntry(out var whose);
                    bool stays = whose.Raw != cause.Raw || n == 1 && IsPress(_injectQueue[_injectQueueHead], out var which, out bool up) && up && ups.Add(which);
                    for (int i = 0; i < n; i++)
                    {
                        var e = TakeQueued();
                        if (stays) AppendQueued(e);
                    }
                    if (stays) AppendEntry(n, whose);
                }
            }
        }

        /// <summary>Whether an event presses a key or a button or lets it go, and
        /// which one that is. A character that is typed is no key.</summary>
        private static bool IsPress(in INPUT e, out (uint Flags, uint What) which, out bool up)
        {
            if (e.type == INPUT_KEYBOARD)
            {
                up = (e.u.ki.dwFlags & KEYEVENTF_KEYUP) != 0;
                which = (e.u.ki.dwFlags & ~KEYEVENTF_KEYUP, (uint)e.u.ki.wVk << 16 | e.u.ki.wScan);
                return (which.Flags & KEYEVENTF_UNICODE) == 0;
            }
            // A button's up is the flag next to its down.
            up = (e.u.mi.dwFlags & MouseDowns << 1) != 0;
            which = (up ? e.u.mi.dwFlags : e.u.mi.dwFlags << 1, e.u.mi.mouseData);
            return (which.Flags & MouseDowns << 1) != 0;
        }

        /// <summary>How many events wait for the injector.</summary>
        internal static int QueuedEvents => Volatile.Read(ref _injectQueueCount);

        /// <summary>Under <see cref="_injectQueueLock"/>: every accumulated
        /// delta goes in ahead of an event of <paramref name="cause"/>. The mouse
        /// of a watching device adds to the person's own lanes, so those get the
        /// device's cause when an event of its own seals them. What the mouse
        /// moved between two clicks is then taken back with the clicks.</summary>
        private static void SealAllMotion(OutputCause cause)
        {
            SealMotion(ref _pendingMouseDx, ref _pendingMouseDy, ref _pendingScroll, ref _pendingScrollH, cause.IsOwn ? cause : OutputCause.Own);
            SealMotion(ref _markedMouseDx, ref _markedMouseDy, ref _markedScroll, ref _markedScrollH,
                OutputCause.FromRaw(Volatile.Read(ref _markedCause)));
        }

        /// <summary>Under <see cref="_injectQueueLock"/>: one lane set's
        /// accumulated move and wheel deltas, each lane as its own entry
        /// with <paramref name="cause"/>.</summary>
        private static void SealMotion(ref int dxLane, ref int dyLane, ref int scrollLane, ref int scrollHLane, OutputCause cause)
        {
            int dx = Interlocked.Exchange(ref dxLane, 0);
            int dy = Interlocked.Exchange(ref dyLane, 0);
            int scroll = Interlocked.Exchange(ref scrollLane, 0);
            int scrollH = Interlocked.Exchange(ref scrollHLane, 0);
            if (dx != 0 || dy != 0) { AppendQueued(MouseOutput(dx, dy, 0, MOUSEEVENTF_MOVE)); AppendEntry(1, cause); }
            if (scroll != 0) { AppendQueued(MouseOutput(0, 0, (uint)scroll, MOUSEEVENTF_WHEEL)); AppendEntry(1, cause); }
            if (scrollH != 0) { AppendQueued(MouseOutput(0, 0, (uint)scrollH, MOUSEEVENTF_HWHEEL)); AppendEntry(1, cause); }
        }

        /// <summary>Under <see cref="_injectQueueLock"/>: closes an entry of
        /// <paramref name="length"/> events just appended, doubling the entry
        /// ring when it is full.</summary>
        private static void AppendEntry(int length, OutputCause cause)
        {
            var ring = _injectEntries;
            var causes = _injectEntryCauses;
            if (_injectEntryCount == ring.Length)
            {
                var grown = new int[ring.Length * 2];
                var grownCauses = new int[ring.Length * 2];
                for (int i = 0; i < _injectEntryCount; i++)
                {
                    grown[i] = ring[(_injectEntryHead + i) & (ring.Length - 1)];
                    grownCauses[i] = causes[(_injectEntryHead + i) & (ring.Length - 1)];
                }
                _injectEntries = ring = grown;
                _injectEntryCauses = causes = grownCauses;
                _injectEntryHead = 0;
            }
            ring[(_injectEntryHead + _injectEntryCount) & (ring.Length - 1)] = length;
            causes[(_injectEntryHead + _injectEntryCount) & (ring.Length - 1)] = cause.Raw;
            _injectEntryCount++;
        }

        /// <summary>Under <see cref="_injectQueueLock"/>: one event at the
        /// tail, doubling the ring when it is full.</summary>
        private static void AppendQueued(in INPUT e)
        {
            var ring = _injectQueue;
            if (_injectQueueCount == ring.Length)
            {
                var grown = new INPUT[ring.Length * 2];
                for (int i = 0; i < _injectQueueCount; i++)
                    grown[i] = ring[(_injectQueueHead + i) & (ring.Length - 1)];
                _injectQueue = ring = grown;
                _injectQueueHead = 0;
            }
            ring[(_injectQueueHead + _injectQueueCount) & (ring.Length - 1)] = e;
            _injectQueueCount++;
        }

        /// <summary>Under <see cref="_injectQueueLock"/>: takes the entry in
        /// front out of its ring, and gives how many events it has. They are
        /// taken with <see cref="TakeQueued"/>.</summary>
        private static int TakeEntry(out OutputCause cause)
        {
            int at = _injectEntryHead;
            cause = OutputCause.FromRaw(_injectEntryCauses[at]);
            _injectEntryHead = (at + 1) & (_injectEntries.Length - 1);
            _injectEntryCount--;
            return _injectEntries[at];
        }

        /// <summary>Under <see cref="_injectQueueLock"/>: takes the event in
        /// front.</summary>
        private static INPUT TakeQueued()
        {
            var e = _injectQueue[_injectQueueHead];
            _injectQueueHead = (_injectQueueHead + 1) & (_injectQueue.Length - 1);
            _injectQueueCount--;
            return e;
        }

        /// <summary>A key event for the output queue, tagged as PadForge's
        /// own output. The Keyboard + Mouse virtual controller, the On-Screen
        /// Keyboard and the devices that watch this PC queue their keys here,
        /// after their own checks.</summary>
        internal static void QueueKeyboardOutput(ushort vk, ushort scan, uint flags, OutputCause cause)
        {
            var e = KeyOutput(vk, scan, flags);
            QueueInputs(new ReadOnlySpan<INPUT>(in e), cause);
        }

        /// <summary>Several key events queued as one batch, so the injector
        /// sends them in one SendInput: a tap with its modifiers, a typed
        /// string.</summary>
        internal static void QueueKeyboardOutputs(ReadOnlySpan<(ushort Vk, ushort Scan, uint Flags)> keys, OutputCause cause)
        {
            lock (_batchInputScratch)
            {
                _batchInputScratch.Clear();
                foreach (var (vk, scan, flags) in keys) _batchInputScratch.Add(KeyOutput(vk, scan, flags));
                QueueInputs(CollectionsMarshal.AsSpan(_batchInputScratch), cause);
            }
        }

        /// <summary>A mouse button event for the output queue, tagged as
        /// PadForge's own output: MOUSEEVENTF flags, and the X button in
        /// <paramref name="mouseData"/>. The Raw Input listener is told the
        /// button's new state (<see cref="RawInputListener.NoteOwnButton"/>),
        /// so the buttons it reads held when it listens to the mice again
        /// leave this one out.</summary>
        internal static void QueueMouseButtonOutput(uint flags, uint mouseData, OutputCause cause)
        {
            if ((flags & (MOUSEEVENTF_LEFTDOWN | MOUSEEVENTF_LEFTUP)) != 0)
                RawInputListener.NoteOwnButton(0, (flags & MOUSEEVENTF_LEFTDOWN) != 0);
            if ((flags & (MOUSEEVENTF_MIDDLEDOWN | MOUSEEVENTF_MIDDLEUP)) != 0)
                RawInputListener.NoteOwnButton(1, (flags & MOUSEEVENTF_MIDDLEDOWN) != 0);
            if ((flags & (MOUSEEVENTF_RIGHTDOWN | MOUSEEVENTF_RIGHTUP)) != 0)
                RawInputListener.NoteOwnButton(2, (flags & MOUSEEVENTF_RIGHTDOWN) != 0);
            if ((flags & (MOUSEEVENTF_XDOWN | MOUSEEVENTF_XUP)) != 0 && (mouseData == 1 || mouseData == 2))
                RawInputListener.NoteOwnButton((int)mouseData + 2, (flags & MOUSEEVENTF_XDOWN) != 0);
            var e = MouseOutput(0, 0, mouseData, flags);
            QueueInputs(new ReadOnlySpan<INPUT>(in e), cause);
        }

        /// <summary>The injector thread's send, and Stop's last one: sends
        /// everything queued, in order, one SendInput call per entry, then
        /// the move and wheel deltas accumulated since the last seal, each
        /// lane as one event. Moves and wheels batch at the injector's
        /// cadence, so the expensive SendInput runs here instead of N times
        /// per poll on the rate-holding thread. The unsealed deltas are taken
        /// only once the queue reads empty under its lock, so they are always
        /// younger than every queued event. Reuses its buffers (no per-flush
        /// alloc). True when anything was sent.
        ///
        /// <para>It returns only from a check, under the queue's lock, that
        /// found the queue empty, with no send after it, so an event queued
        /// while a drainer holds the drain lock goes out with that drain.
        /// That is what lets <paramref name="lockWaitMs"/> bound the wait: a
        /// caller that cannot take the drain lock in time leaves its events
        /// to the drain that holds it.</para>
        ///
        /// <para>A key or a button that Windows did not let go is tried again
        /// before each entry. That does not count as sent, so the injector
        /// parks meanwhile (<see cref="InjectorParkMs"/>).</para></summary>
        internal static bool FlushPendingInput(int lockWaitMs = Timeout.Infinite)
        {
            if (!Monitor.TryEnter(_injectDrainLock, lockWaitMs)) return false;
            try
            {
                bool injectedAny = false;
                bool motionSent = false;
                while (true)
                {
                    if (_upsWait) GiveUpsAgain();
                    int n = 0, dx = 0, dy = 0, scroll = 0, scrollH = 0;
                    int mdx = 0, mdy = 0, mscroll = 0, mscrollH = 0;
                    var cause = OutputCause.Own;
                    lock (_injectQueueLock)
                    {
                        if (_injectQueueCount > 0)
                        {
                            // One entry, one producer's batch, one call.
                            n = TakeEntry(out cause);
                            for (int i = 0; i < n; i++) _injectSendBuf[i] = TakeQueued();
                        }
                        else if (motionSent)
                        {
                            return injectedAny;
                        }
                        else
                        {
                            dx = Interlocked.Exchange(ref _pendingMouseDx, 0);
                            dy = Interlocked.Exchange(ref _pendingMouseDy, 0);
                            scroll = Interlocked.Exchange(ref _pendingScroll, 0);
                            scrollH = Interlocked.Exchange(ref _pendingScrollH, 0);
                            mdx = Interlocked.Exchange(ref _markedMouseDx, 0);
                            mdy = Interlocked.Exchange(ref _markedMouseDy, 0);
                            mscroll = Interlocked.Exchange(ref _markedScroll, 0);
                            mscrollH = Interlocked.Exchange(ref _markedScrollH, 0);
                            cause = OutputCause.FromRaw(Volatile.Read(ref _markedCause));
                            if (dx == 0 && dy == 0 && scroll == 0 && scrollH == 0
                                && mdx == 0 && mdy == 0 && mscroll == 0 && mscrollH == 0)
                                return injectedAny;
                        }
                    }
                    if (n > 0)
                    {
                        SendQueued(_injectSendBuf, n, cause);
                        injectedAny = true;
                        continue;
                    }

                    // The unsealed deltas go once a call, so the moves keep
                    // the injector's batch cadence. The loop then checks the
                    // queue once more before it returns.
                    motionSent = true;
                    injectedAny = true;
                    SendMotion(dx, dy, scroll, scrollH, OutputCause.Own);
                    SendMotion(mdx, mdy, mscroll, mscrollH, cause);
                }
            }
            finally
            {
                Monitor.Exit(_injectDrainLock);
            }
        }

        /// <summary>The drain's send of one lane set's unsealed deltas, each
        /// lane as one event.</summary>
        private static void SendMotion(int dx, int dy, int scroll, int scrollH, OutputCause cause)
        {
            if (dx != 0 || dy != 0)
            {
                _mouseInjectBuf[0] = MouseOutput(dx, dy, 0, MOUSEEVENTF_MOVE);
                SendQueued(_mouseInjectBuf, 1, cause);
            }
            if (scroll != 0)
            {
                _mouseInjectBuf[0] = MouseOutput(0, 0, (uint)scroll, MOUSEEVENTF_WHEEL);
                SendQueued(_mouseInjectBuf, 1, cause);
            }
            if (scrollH != 0)
            {
                _mouseInjectBuf[0] = MouseOutput(0, 0, (uint)scrollH, MOUSEEVENTF_HWHEEL);
                SendQueued(_mouseInjectBuf, 1, cause);
            }
        }

        private static void SendMouseButtonInput(MacroMouseButton button, bool down)
        {
            if (_currentMacroSlotRestricted) return; // gamepad-only peer: no mouse buttons
            uint flags;
            uint mouseData = 0;
            switch (button)
            {
                case MacroMouseButton.Left:   flags = down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP; break;
                case MacroMouseButton.Right:  flags = down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP; break;
                case MacroMouseButton.Middle: flags = down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP; break;
                case MacroMouseButton.X1:     flags = down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP; mouseData = 1; break;
                case MacroMouseButton.X2:     flags = down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP; mouseData = 2; break;
                default: return;
            }
            QueueMouseButtonOutput(flags, mouseData, _currentMacroCause);
        }

        /// <summary>Poll thread: accumulate the desired scroll amount. Like
        /// SendMouseMoveInput, this stays syscall-free on the poll thread; the
        /// injector thread flushes it with one SendInput so a MouseScroll macro
        /// (a continuous per-poll action) can't drop the poll rate while scrolling.</summary>
        private static void SendMouseScrollInput(int amount)
        {
            if (_currentMacroSlotRestricted) return; // gamepad-only peer: no scroll
            AccumulateMouseScrollInput(amount, _currentMacroCause);
        }

        /// <summary>Restriction-agnostic accumulate for the vertical scroll
        /// lane, in WHEEL_DELTA units. Same contract as
        /// <see cref="AccumulateMouseMoveInput"/>: the KBM virtual
        /// controller's continuous scroll rides this, restriction handled
        /// upstream at the Step 5 submit.</summary>
        internal static void AccumulateMouseScrollInput(int amount, OutputCause cause)
        {
            if (amount == 0) return;
            if (cause.IsOwn) Interlocked.Add(ref _pendingScroll, amount);
            else
            {
                Volatile.Write(ref _markedCause, cause.Raw);
                Interlocked.Add(ref _markedScroll, amount);
            }
            SignalMouseWork();
        }

        /// <summary>Horizontal-scroll twin of
        /// <see cref="AccumulateMouseScrollInput"/> (issue #154 tilt wheel).
        /// Flushed as MOUSEEVENTF_HWHEEL, positive = scroll right.</summary>
        internal static void AccumulateMouseScrollHInput(int amount, OutputCause cause)
        {
            if (amount == 0) return;
            if (cause.IsOwn) Interlocked.Add(ref _pendingScrollH, amount);
            else
            {
                Volatile.Write(ref _markedCause, cause.Raw);
                Interlocked.Add(ref _markedScrollH, amount);
            }
            SignalMouseWork();
        }

        /// <summary>Test pin (v15 MouseWheelTap): drains both pending
        /// scroll lanes without SendInput, returning (vertical,
        /// horizontal) in WHEEL_DELTA units. The injector thread normally
        /// flushes these; the tests observe them here instead.</summary>
        internal static (int Vertical, int Horizontal) DrainPendingScrollForTests()
            => (Interlocked.Exchange(ref _pendingScroll, 0) + Interlocked.Exchange(ref _markedScroll, 0),
                Interlocked.Exchange(ref _pendingScrollH, 0) + Interlocked.Exchange(ref _markedScrollH, 0));

        /// <summary>Test pin (v16 MouseNudge): drains the pending
        /// mouse-move lane without SendInput, returning the batched
        /// (dx, dy) in pixels. Same contract as
        /// <see cref="DrainPendingScrollForTests"/>.</summary>
        internal static (int Dx, int Dy) DrainPendingMouseMoveForTests()
            => (Interlocked.Exchange(ref _pendingMouseDx, 0) + Interlocked.Exchange(ref _markedMouseDx, 0),
                Interlocked.Exchange(ref _pendingMouseDy, 0) + Interlocked.Exchange(ref _markedMouseDy, 0));

        /// <summary>
        /// Reads a source axis as a signed float (-1.0..+1.0) for mouse delta calculation.
        /// Sticks: -32768..32767 → -1..+1. Triggers: 0..65535 → 0..+1 (unidirectional).
        /// </summary>
        private static float ReadAxisAsMouse(in Gamepad gp, MacroAxisTarget target) => target switch
        {
            MacroAxisTarget.LeftStickX   => gp.ThumbLX / 32767f,
            MacroAxisTarget.LeftStickY   => gp.ThumbLY / 32767f,
            MacroAxisTarget.RightStickX  => gp.ThumbRX / 32767f,
            MacroAxisTarget.RightStickY  => gp.ThumbRY / 32767f,
            MacroAxisTarget.LeftTrigger  => gp.LeftTrigger / 65535f,
            MacroAxisTarget.RightTrigger => gp.RightTrigger / 65535f,
            _ => 0f
        };

        private static float ReadAxisAsMouseRaw(in RawHidState raw, MacroAxisTarget target)
        {
            // Same layout-aware resolution as its volume twin above.
            int axisIndex = MacroAxisTargetToRawIndex(target);
            if (axisIndex < 0 || raw.Axes == null || axisIndex >= raw.Axes.Length) return 0f;
            // A trigger channel rests at short.MinValue and spans the whole
            // signed word (audit 2026-07-25, C36), so it reads as a 0..1 pull
            // exactly like the Gamepad twin. Dividing it as a centered stick
            // made an UNTOUCHED trigger report full negative deflection, and
            // mouse move and scroll are continuous actions, so a macro bound
            // to a trigger nobody was pulling drove the cursor at full rate
            // for as long as it ran. The volume twin already reads it this
            // way; this was the one raw reader without the case.
            bool isTrigger = target == MacroAxisTarget.LeftTrigger
                || target == MacroAxisTarget.RightTrigger;
            // A raw stick counts its Y down, as HID does, and a gamepad's
            // counts it up. Flipped here, a stick pushed up moves the
            // pointer and the wheel up on every controller. A step saved
            // through 7.0.0 keeps the way it moved by its Invert Axis
            // (SettingsService.LoadMacroFromData).
            int value = raw.Axes[axisIndex];
            if (target is MacroAxisTarget.LeftStickY or MacroAxisTarget.RightStickY) value = -value;
            return isTrigger
                ? Math.Clamp((value - (float)short.MinValue) / 65535f, 0f, 1f)
                : Math.Clamp(value / 32767f, -1f, 1f);
        }

        /// <summary>A raw axis as a volume step reads it, 0 to 1. A stick's Y
        /// is read as the mouse steps read it, so a stick pushed up is louder
        /// on every controller, and a stick that is not there reads as
        /// centered. The formula channels and the axis triggers read the
        /// controller's own Y (ReadAxisAsVolumeRaw).</summary>
        private static float ReadAxisForVolumeStepRaw(in RawHidState raw, MacroAxisTarget target)
            => target is MacroAxisTarget.LeftStickY or MacroAxisTarget.RightStickY
                ? (ReadAxisAsMouseRaw(in raw, target) + 1f) / 2f
                : ReadAxisAsVolumeRaw(in raw, target);

        // ─────────────────────────────────────────────
        //  Win32 SendInput for keyboard macro actions
        // ─────────────────────────────────────────────

        /// <summary>The key, scan code and flags a macro key event goes out
        /// with. The E0 keys need the extended flag or SendInput types their
        /// numpad twin: an authored Insert arrives as Numpad 0, Delete as
        /// Numpad period, and the arrows as the numpad digits. The keyboard
        /// hook carries the table this consults (InputHookManager.OutputKey),
        /// which also sends Numpad Enter's index as VK_RETURN with the flag.
        /// Split from <see cref="SendKeyInput"/> so it runs without
        /// SendInput.</summary>
        internal static (ushort Vk, ushort Scan, uint Flags) MacroKeyEvent(ushort virtualKeyCode, bool keyUp)
        {
            var (vk, extended) = PadForge.Engine.Common.InputHookManager.OutputKey(virtualKeyCode);
            return (vk, (ushort)MapVirtualKey(vk, MAPVK_VK_TO_VSC),
                (keyUp ? KEYEVENTF_KEYUP : 0u) | (extended ? KEYEVENTF_EXTENDEDKEY : 0u));
        }

        /// <summary>Whether a key opens a menu when it goes down and up alone. It
        /// is known by its virtual key, or by its place when it has
        /// none.</summary>
        internal static bool IsAltOrWindows(ushort vk, ushort scan, bool extended)
            => vk is 0x12 or 0xA4 or 0xA5 or 0x5B or 0x5C || vk == 0 && (scan == 0x38 || extended && scan is 0x5B or 0x5C);

        private static void SendKeyInput(ushort virtualKeyCode, bool keyUp)
            => SendKeyInput(virtualKeyCode, keyUp, _currentMacroCause);

        private static void SendKeyInput(ushort virtualKeyCode, bool keyUp, OutputCause cause)
        {
            if (_currentMacroSlotRestricted) return; // gamepad-only peer: no keystrokes
            var (vk, scanCode, flags) = MacroKeyEvent(virtualKeyCode, keyUp);
            QueueKeyboardOutput(vk, scanCode, flags, cause);
        }

        // ─────────────────────────────────────────────
        //  Text Block emission (issue #201)
        // ─────────────────────────────────────────────

        /// <summary>Runs a TextBlock action's frame-paced Unicode typing. Returns
        /// true when the whole text has been emitted and the sequence can advance.
        /// Delay 0 queues the entire string as one batch on the first tick, and
        /// a per-character delay queues at most a few characters per tick. Never
        /// a blocking loop: macro execution runs on the poll thread, and
        /// the injector thread makes the SendInput calls (see the output
        /// queue's block comment in this file).</summary>
        private static bool ExecuteTextBlockAction(MacroAction action, double actionElapsed)
        {
            string text = action.TextContent;
            if (string.IsNullOrEmpty(text)) return true;

            int target = MacroAction.ComputeTextEmitTarget(text, action.TextPerCharDelayMs, actionElapsed);
            if (target > action.TextEmitCursor)
            {
                SendTextInput(text, action.TextEmitCursor, target);
                action.TextEmitCursor = target;
            }
            if (action.TextEmitCursor >= text.Length)
            {
                action.TextEmitCursor = 0; // re-arm for repeats and the next trigger
                return true;
            }
            return false;
        }

        /// <summary>Queues <paramref name="text"/>[from..to) as one batch, which
        /// the injector sends in one SendInput call up to 4096 events.
        /// Characters ride KEYEVENTF_UNICODE (wVk 0, wScan = UTF-16 code unit,
        /// the AutoHotkey SendText mechanism), which is layout-independent and needs
        /// no shift-state juggling. Surrogate halves emit as consecutive down/up
        /// pairs in the same batch and the target app's message loop reassembles
        /// them. Newlines press Enter (CRLF folds to one), tabs press Tab, so
        /// multiline blocks and forms work.</summary>
        private static void SendTextInput(string text, int from, int to)
        {
            if (_currentMacroSlotRestricted) return; // gamepad-only peer: no keystrokes

            lock (_batchInputScratch)
            {
                var inputs = _batchInputScratch;
                inputs.Clear();
                for (int i = from; i < to; i++)
                {
                    char c = text[i];
                    if (c == '\r')
                    {
                        // CRLF folds to one Enter: skip the '\r' and let the '\n'
                        // emit it (the pair can straddle an emission boundary, so
                        // the lookahead checks the full text, not the slice). A
                        // bare '\r' still gets its own Enter.
                        if (i + 1 < text.Length && text[i + 1] == '\n') continue;
                        AppendVkPair(inputs, VK_RETURN);
                    }
                    else if (c == '\n') AppendVkPair(inputs, VK_RETURN);
                    else if (c == '\t') AppendVkPair(inputs, VK_TAB);
                    else AppendUnicodePair(inputs, c);
                }
                QueueInputs(CollectionsMarshal.AsSpan(inputs), _currentMacroCause);
            }
        }

        private static void AppendUnicodePair(List<INPUT> inputs, char codeUnit)
        {
            inputs.Add(KeyOutput(0, codeUnit, KEYEVENTF_UNICODE));
            inputs.Add(KeyOutput(0, codeUnit, KEYEVENTF_UNICODE | KEYEVENTF_KEYUP));
        }

        private static void AppendVkPair(List<INPUT> inputs, ushort vk)
        {
            ushort scan = (ushort)MapVirtualKey(vk, MAPVK_VK_TO_VSC);
            inputs.Add(KeyOutput(vk, scan, 0));
            inputs.Add(KeyOutput(vk, scan, KEYEVENTF_KEYUP));
        }

        // ── P/Invoke declarations ──

        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint KEYEVENTF_UNICODE = 0x0004;
        private const uint MAPVK_VK_TO_VSC = 0;
        private const ushort VK_TAB = 0x09;
        private const ushort VK_RETURN = 0x0D;
        private const ushort VK_CONTROL = 0x11;

        [DllImport("user32.dll", SetLastError = true, EntryPoint = "SendInput")]
        private static extern uint SendInputNative(uint nInputs, INPUT[] pInputs, int cbSize);

        /// <summary>The one way PadForge's output queue and move lanes reach
        /// Windows, which answers how many of the events it took. The test host
        /// injects none (InputHookManager.DesktopInputOffLimits), and there
        /// <see cref="TakenForTest"/> answers.</summary>
        private static uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize)
            => PadForge.Engine.Common.InputHookManager.DesktopInputOffLimits ? TakenForTest?.Invoke(Decode(pInputs, nInputs)) ?? nInputs : SendInputNative(nInputs, pInputs, cbSize);

        /// <summary>The drain's send (<see cref="FlushPendingInput"/>), never
        /// the poll thread's: the first <paramref name="count"/> events of
        /// <paramref name="inputs"/> in one SendInput call.</summary>
        private static void SendQueued(INPUT[] inputs, int count, OutputCause cause)
        {
            // Output not proven the person's own keeps its releases alone
            // for a window that runs with rights (ProgramInputGate).
            if (!cause.IsOwn) count = KeepWhatTheGateAllows(inputs, count, cause);
            if (count == 0) return;
            SentForTest?.Invoke(Decode(inputs, (uint)count));
            int taken = (int)SendInput((uint)count, inputs, Marshal.SizeOf<INPUT>());
            // Nearly every call ends here: Windows took all of it, and nothing waits from before.
            if (taken == count + _refused.Count) return;
            NoteRefused(inputs, count, taken);
        }

        /// <summary>Goes over a call of which Windows took the first
        /// <paramref name="taken"/> events. An up that it refused waits from now
        /// on. One that waits is done with once it is out, or once its key is
        /// pressed again, since that press ends with an up of its own.</summary>
        private static void NoteRefused(INPUT[] inputs, int count, int taken)
        {
            for (int i = 0; i < count; i++)
            {
                var e = inputs[i];
                if (!IsPress(e, out var which, out bool up)) continue;
                int at = _refused.FindIndex(r => r.Which == which);
                if (at < 0)
                {
                    if (i >= taken) _refused.Add((which, up, e));
                }
                else if (i < taken || _refused[at].Up != up) _refused.RemoveAt(at);
            }
            // A key that is held repeats its down, so one that was refused says nothing of an up that comes in a later call.
            _refused.RemoveAll(r => !r.Up && r.Event.type == INPUT_KEYBOARD);
            _upsWait = _refused.Exists(r => r.Up);
        }

        /// <summary>Gives Windows the ups that it refused once more, in their
        /// order. Alt or the Windows key would open a menu if it goes up alone, and
        /// what was pressed with it may be long gone, so a tap of Ctrl comes before
        /// it.</summary>
        private static void GiveUpsAgain()
        {
            var again = new List<INPUT>();
            foreach (var (_, up, e) in _refused)
            {
                if (!up) continue;
                if (e.type == INPUT_KEYBOARD && IsAltOrWindows(e.u.ki.wVk, e.u.ki.wScan, (e.u.ki.dwFlags & KEYEVENTF_EXTENDEDKEY) != 0))
                    AppendVkPair(again, VK_CONTROL);
                again.Add(e);
            }
            SendQueued(again.ToArray(), again.Count, OutputCause.Own);
        }

        private const uint MouseDowns = MOUSEEVENTF_LEFTDOWN | MOUSEEVENTF_RIGHTDOWN | MOUSEEVENTF_MIDDLEDOWN | MOUSEEVENTF_XDOWN;
        private const uint MouseDownsAndWheels = MouseDowns | MOUSEEVENTF_WHEEL | MOUSEEVENTF_HWHEEL;

        /// <summary>
        /// Takes out of the first <paramref name="count"/> events what the
        /// gate holds back, in place, and gives how many are left. What it
        /// takes out is dropped, never sent later. A key that goes down and a
        /// move are dropped while the window in front runs above medium
        /// integrity. A button that goes down and a wheel turn are dropped
        /// while that window or the one under the pointer does. A key or a
        /// button that goes up always goes out, so nothing stays held. A
        /// mouse event that carries both keeps only its releases. The latch
        /// reconciles do not take a press the gate would drop as sent, so
        /// they press it on a later pass.
        /// </summary>
        private static int KeepWhatTheGateAllows(INPUT[] inputs, int count, OutputCause cause)
        {
            if (!AnyPressOrMotion(inputs, count)) return count;
            bool keys = ProgramInputGate.HoldsKeys();
            bool buttons = keys || ProgramInputGate.HoldsButtons();
            if (!keys && !buttons) return count;
            int kept = 0;
            bool held = false;
            for (int i = 0; i < count; i++)
            {
                var e = inputs[i];
                if (e.type == INPUT_KEYBOARD)
                {
                    if (keys && (e.u.ki.dwFlags & KEYEVENTF_KEYUP) == 0) { held = true; continue; }
                }
                else
                {
                    uint flags = e.u.mi.dwFlags;
                    if (keys && (flags & MOUSEEVENTF_MOVE) != 0)
                    {
                        flags &= ~MOUSEEVENTF_MOVE;
                        e.u.mi.dx = 0;
                        e.u.mi.dy = 0;
                        held = true;
                    }
                    if (buttons && (flags & MouseDownsAndWheels) != 0)
                    {
                        // A wheel's turn rides in the data and goes with
                        // it.
                        if ((flags & (MOUSEEVENTF_WHEEL | MOUSEEVENTF_HWHEEL)) != 0) e.u.mi.mouseData = 0;
                        flags &= ~MouseDownsAndWheels;
                        held = true;
                    }
                    if (flags == 0) continue;
                    e.u.mi.dwFlags = flags;
                }
                inputs[kept++] = e;
            }
            if (held) ProgramInputGate.NoteHeld(cause);
            return kept;
        }

        /// <summary>Whether any of the first <paramref name="count"/> events
        /// is a key or button going down, a move or a wheel turn, the only
        /// events the gate holds. A batch of releases alone never asks for
        /// the window.</summary>
        private static bool AnyPressOrMotion(INPUT[] inputs, int count)
        {
            for (int i = 0; i < count; i++)
            {
                var e = inputs[i];
                if (e.type == INPUT_KEYBOARD) { if ((e.u.ki.dwFlags & KEYEVENTF_KEYUP) == 0) return true; }
                else if ((e.u.mi.dwFlags & (MOUSEEVENTF_MOVE | MouseDownsAndWheels)) != 0) return true;
            }
            return false;
        }

        /// <summary>Test seam: the gate's work on a list of events, built
        /// the way the output queue builds them. True in each place for a
        /// key, false for a mouse event.</summary>
        internal static InjectedEvent[] GateForTest(params InjectedEvent[] events)
            => GateForTest(OutputCause.Program(1), events);

        /// <summary>Test seam: as above, for output of
        /// <paramref name="cause"/>, through the send's own test of the
        /// cause.</summary>
        internal static InjectedEvent[] GateForTest(OutputCause cause, params InjectedEvent[] events)
        {
            var inputs = new INPUT[events.Length];
            for (int i = 0; i < events.Length; i++)
            {
                var e = events[i];
                inputs[i] = e.Keyboard ? KeyOutput(e.Vk, e.Scan, e.Flags) : MouseOutput(e.Dx, e.Dy, e.Data, e.Flags);
            }
            int kept = cause.IsOwn ? inputs.Length : KeepWhatTheGateAllows(inputs, inputs.Length, cause);
            return Decode(inputs, (uint)kept);
        }

        /// <summary>One event as <see cref="SendQueued"/> sent it, for the
        /// tests: a key's VK, scan code and flags, or a mouse event's flags,
        /// motion and data.</summary>
        internal readonly record struct InjectedEvent(bool Keyboard, ushort Vk, ushort Scan, uint Flags, int Dx, int Dy, uint Data);

        /// <summary>Test seam: sees each <see cref="SendQueued"/> call's events
        /// in order, on the calling thread. Null in the app.</summary>
        internal static Action<InjectedEvent[]> SentForTest;

        /// <summary>Test seam: stands in for Windows, and answers how many of a
        /// call's events it takes. With none it takes them all.</summary>
        internal static Func<InjectedEvent[], uint> TakenForTest;

        private static InjectedEvent[] Decode(INPUT[] inputs, uint count)
        {
            var events = new InjectedEvent[count];
            for (int i = 0; i < count; i++)
            {
                var e = inputs[i];
                events[i] = e.type == INPUT_KEYBOARD
                    ? new InjectedEvent(true, e.u.ki.wVk, e.u.ki.wScan, e.u.ki.dwFlags, 0, 0, 0)
                    : new InjectedEvent(false, 0, 0, e.u.mi.dwFlags, e.u.mi.dx, e.u.mi.dy, e.u.mi.mouseData);
            }
            return events;
        }

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint uCode, uint uMapType);

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public InputUnion u;
        }

        // The union must include all three input types so its size matches
        // the Win32 INPUT union (the largest member is MOUSEINPUT at 32 bytes
        // on 64-bit). Without this, Marshal.SizeOf<INPUT>() returns too small
        // a value and SendInput silently fails.
        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)]
            public MOUSEINPUT mi;
            [FieldOffset(0)]
            public KEYBDINPUT ki;
            [FieldOffset(0)]
            public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        // ─────────────────────────────────────────────
        //  Global macro evaluation (profile shortcuts)
        // ─────────────────────────────────────────────

        private void EvaluateGlobalMacros()
        {
            if (SuppressGlobalMacros) return;

            var globalMacros = SettingsManager.GlobalMacros;
            if (globalMacros == null || globalMacros.Length == 0)
                return;

            for (int m = 0; m < globalMacros.Length; m++)
            {
                var gm = globalMacros[m];
                if (!gm.HasTrigger) continue;

                bool triggerActive = CheckGlobalMacroTrigger(gm);
                bool wasTriggerActive = gm.WasTriggerActive;
                gm.WasTriggerActive = triggerActive;

                if (triggerActive && !wasTriggerActive)
                    HandleGlobalMacroAction(gm);
            }
        }

        /// <summary>
        /// Checks whether all buttons in the trigger combo are currently pressed.
        /// Supports cross-device combos: each button entry specifies its own device.
        /// With Any Connected Device on the row, another device that has the
        /// same inputs and holds them answers as well.
        /// For "Any Device" entries (DeviceInstanceGuid == Empty), checks all devices
        /// with matching product GUID.
        /// </summary>
        private bool CheckGlobalMacroTrigger(GlobalMacroData gm)
        {
            var entries = gm.TriggerEntries;
            if (entries == null || entries.Length == 0) return false;

            var devices = SettingsManager.UserDevices?.Items;
            if (devices == null) return false;

            bool any = gm.TriggerDeviceGuid == Guid.Empty;
            lock (SettingsManager.UserDevices.SyncRoot)
            {
                for (int i = 0; i < entries.Length; i++)
                {
                    var entry = entries[i];
                    if (!IsEntryActive(entry, devices)
                        && !(any && HeldOnAnotherDevice(entries, entry.DeviceInstanceGuid, devices)))
                        return false;
                }
            }
            return true;
        }

        /// <summary>Whether a connected device that the shortcut does not name
        /// has the inputs of <paramref name="recorded"/> and holds every one
        /// that the shortcut has there. A device that could stand in for two of
        /// the shortcut's devices stands in for none, so a combination across
        /// two controllers still takes two.</summary>
        private static bool HeldOnAnotherDevice(TriggerButtonEntry[] entries, Guid recorded,
            System.Collections.Generic.List<Engine.Data.UserDevice> devices)
        {
            if (recorded == Guid.Empty) return false;
            for (int d = 0; d < devices.Count; d++)
            {
                var ud = devices[d];
                if (!ud.IsOnline || ud.InputState == null) continue;
                bool stands = true;
                for (int i = 0; i < entries.Length && stands; i++)
                    if (entries[i].DeviceInstanceGuid == recorded) stands = IsEntryHeld(ud.InputState, entries[i]);
                if (!stands || ud.InstanceGuid == recorded
                    || ud.DevicePath?.StartsWith("aggregate://", StringComparison.Ordinal) == true)
                    continue;
                for (int i = 0; i < entries.Length && stands; i++)
                    stands = HasTheInputsOf(ud, entries[i], devices) == (entries[i].DeviceInstanceGuid == recorded);
                if (stands) return true;
            }
            return false;
        }

        /// <summary>Whether a shortcut reads one of its inputs on
        /// <paramref name="ud"/>: on the device it names, or on every one it
        /// can stand for.</summary>
        internal static bool ReadsOn(Engine.Data.UserDevice ud, GlobalMacroData shortcut, TriggerButtonEntry entry,
            System.Collections.Generic.List<Engine.Data.UserDevice> devices)
            => entry.DeviceInstanceGuid == Guid.Empty
                ? entry.DeviceProductGuid == Guid.Empty || ud.ProductGuid == entry.DeviceProductGuid
                : ud.InstanceGuid == entry.DeviceInstanceGuid
                    || (shortcut.TriggerDeviceGuid == Guid.Empty && HasTheInputsOf(ud, entry, devices));

        /// <summary>Whether the numbers of a recorded device's inputs mean the
        /// same on <paramref name="ud"/>: on any gamepad for a gamepad, on any
        /// keyboard for a keyboard and on any mouse for a mouse. Any other
        /// device's are its model's own.</summary>
        private static bool HasTheInputsOf(Engine.Data.UserDevice ud, TriggerButtonEntry entry,
            System.Collections.Generic.List<Engine.Data.UserDevice> devices)
        {
            Engine.Data.UserDevice recorded = null;
            for (int d = 0; d < devices.Count && recorded == null; d++)
                if (devices[d].InstanceGuid == entry.DeviceInstanceGuid) recorded = devices[d];
            if (recorded == null) return entry.DeviceProductGuid != Guid.Empty && ud.ProductGuid == entry.DeviceProductGuid;
            if (IsAnyGamepad(recorded)) return IsAnyGamepad(ud);
            if (recorded.IsKeyboard) return ud.IsKeyboard;
            if (recorded.IsMouse) return ud.IsMouse;
            return recorded.ProductGuid != Guid.Empty && ud.ProductGuid == recorded.ProductGuid && !IsAnyGamepad(ud);
        }

        /// <summary>Whether a device's inputs have the places every gamepad's
        /// have: it is read in SDL's gamepad layout.</summary>
        internal static bool IsAnyGamepad(Engine.Data.UserDevice ud)
            => ud != null && SpeaksGamepadLayout(ud) && PlacementOf(ud) == null;

        private static bool IsEntryActive(TriggerButtonEntry entry, System.Collections.Generic.List<Engine.Data.UserDevice> devices)
        {
            if (entry.DeviceInstanceGuid != Guid.Empty)
            {
                // Specific device.
                for (int d = 0; d < devices.Count; d++)
                {
                    var ud = devices[d];
                    if (ud.InstanceGuid != entry.DeviceInstanceGuid) continue;
                    if (!ud.IsOnline || ud.InputState == null) return false;
                    return IsEntryHeld(ud.InputState, entry);
                }
                return false;
            }

            // "Any Device" — check all devices with matching product GUID.
            for (int d = 0; d < devices.Count; d++)
            {
                var ud = devices[d];
                if (!ud.IsOnline || ud.InputState == null) continue;
                if (ud.DevicePath != null && ud.DevicePath.StartsWith("aggregate://")) continue;
                if (entry.DeviceProductGuid != Guid.Empty && ud.ProductGuid != entry.DeviceProductGuid)
                    continue;
                // Direction must be passed here exactly as the
                // single-device arm passes it. Defaulting to Positive made a
                // NEGATIVE-direction binding compare "normalized >=
                // threshold" against a threshold that encodes a LOW value
                // (0.25 for stick-left), so a resting stick at 0.5 satisfied
                // it and the macro fired continuously (round 34).
                if (IsEntryHeld(ud.InputState, entry)) return true;
            }
            return false;
        }

        private static bool IsEntryHeld(Engine.CustomInputState state, TriggerButtonEntry entry)
            => entry.IsAxis ? CheckAxisActive(state, entry.AxisIndex, entry.AxisThreshold, entry.AxisDirection)
                : entry.PovIndex >= 0 ? CheckPovActive(state, entry.PovIndex, entry.PovAngle)
                : CheckButtonActive(state, entry.ButtonIndex);

        /// <summary>A hat held within 22.5 degrees of the recorded direction,
        /// as a macro's trigger reads one.</summary>
        private static bool CheckPovActive(Engine.CustomInputState state, int index, int angle)
        {
            var povs = state.Povs;
            if (index >= povs.Length || povs[index] < 0) return false;
            int apart = Math.Abs(povs[index] - angle) % 36000;
            return Math.Min(apart, 36000 - apart) <= 2250;
        }

        private static bool CheckButtonActive(Engine.CustomInputState state, int index)
        {
            var buttons = state.Buttons;
            return index >= 0 && index < buttons.Length && buttons[index];
        }

        private static bool CheckAxisActive(Engine.CustomInputState state, int index, float threshold,
            AxisTriggerDirection direction = AxisTriggerDirection.Positive)
        {
            var axes = state.Axis;
            if (index < 0 || index >= axes.Length) return false;
            float normalized = axes[index] / 65535f;
            // Threshold is stored as the recorded position with margin.
            // Positive: axis must be above threshold (e.g., > 0.75 for stick right).
            // Negative: axis must be below threshold (e.g., < 0.25 for stick left).
            // The threshold itself already encodes the direction-appropriate value.
            return direction == AxisTriggerDirection.Positive
                ? normalized >= threshold
                : normalized <= threshold;
        }

        /// <summary>A shortcut of the Profiles page. One whose profile has been
        /// deleted does nothing, as the action below: asked for all the same,
        /// it ended a script's hold, kept the games' own switches off and
        /// announced Default.</summary>
        private void HandleGlobalMacroAction(GlobalMacroData gm)
        {
            if (gm.SwitchMode == SwitchProfileMode.Specific && gm.TargetProfileId != null
                && !Array.Exists(ProfilesSnapshot(), p => p.Id == gm.TargetProfileId)) return;
            RunProfileShortcut(gm.SwitchMode, gm.TargetProfileId);
        }

        /// <summary>A Profile Shortcut action (#561), shared by both dispatch
        /// switches. One that names a profile switches only when a profile
        /// has that name: DS4Windows' own switch changes nothing when the
        /// named profile is missing (ScpUtil.LoadTempProfile switches only
        /// when the load succeeds), and passing no id on would switch to the
        /// default profile, which the UI reads a null target as. The other
        /// modes name no profile.</summary>
        private void RunProfileShortcutAction(MacroAction action)
        {
            var mode = action.ProfileShortcutMode;
            if (mode != SwitchProfileMode.Specific)
            {
                RunProfileShortcut(mode, null);
                return;
            }
            string id = ProfileIdNamed(action.ProfileShortcutName);
            if (id != null) RunProfileShortcut(mode, id);
        }

        /// <summary>The profile a Profile Shortcut action names (#561), by
        /// name, since it can name a profile imported after this one, or null
        /// for an empty name and a name no profile has.</summary>
        private static string ProfileIdNamed(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            foreach (var p in ProfilesSnapshot())
                if (p != null && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p.Id;
            return null;
        }

        /// <summary>A copy of the profile list for the poll thread. The UI
        /// thread adds profiles to the list and removes them while the poll
        /// thread looks one up, and List's enumerator throws on a change in
        /// flight while its indexer can read past a shrink. A copy torn by a
        /// change is taken again, and an entry a shrink left empty is
        /// dropped.</summary>
        private static ProfileData[] ProfilesSnapshot()
        {
            var list = SettingsManager.Profiles;
            if (list == null) return Array.Empty<ProfileData>();
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    var copy = list.ToArray();
                    return Array.IndexOf(copy, null) < 0 ? copy : Array.FindAll(copy, p => p != null);
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
            }
            return Array.Empty<ProfileData>();
        }

        private void RunProfileShortcut(SwitchProfileMode mode, string specificId)
        {
            if (mode == SwitchProfileMode.ToggleWindow)
            {
                PendingToggleWindow = true;
                PadForge.Services.UiWake.Request();
                return;
            }

            if (mode == SwitchProfileMode.ToggleVCsDisabled)
            {
                PendingToggleVCsDisabled = true;
                PadForge.Services.UiWake.Request();
                return;
            }

            string targetId;
            switch (mode)
            {
                case SwitchProfileMode.Specific:
                    targetId = specificId;
                    break;
                case SwitchProfileMode.Next:
                    targetId = GetNextProfileId(+1);
                    break;
                case SwitchProfileMode.Previous:
                    targetId = GetNextProfileId(-1);
                    break;
                default:
                    return;
            }

            PendingProfileSwitchId = targetId;
            PendingProfileSwitchIsManual = true;
            PadForge.Services.UiWake.Request();
        }

        private string GetNextProfileId(int direction)
        {
            var profiles = ProfilesSnapshot();
            if (profiles.Length == 0) return null;

            string currentId = SettingsManager.ActiveProfileId;

            // Build ordered list: [null (default), profile0, profile1, ...]
            int currentIndex = 0; // default
            for (int i = 0; i < profiles.Length; i++)
            {
                if (profiles[i]?.Id == currentId)
                { currentIndex = i + 1; break; }
            }

            int totalCount = profiles.Length + 1; // +1 for default
            int nextIndex = (currentIndex + direction + totalCount) % totalCount;

            return nextIndex == 0 ? null : profiles[nextIndex - 1]?.Id;
        }
    }
}
