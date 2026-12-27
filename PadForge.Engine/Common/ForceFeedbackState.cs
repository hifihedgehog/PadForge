using System;
using PadForge.Engine.Data;
using static SDL3.SDL;

namespace PadForge.Engine
{
    /// <summary>
    /// FFB effect type constants matching Extended FFBEType enum values.
    /// Defined here so the Engine can interpret Vibration.EffectType without
    /// referencing the App-layer ExtendedVirtualController.
    /// </summary>
    public static class FfbEffectTypes
    {
        public const uint None    = 0;
        public const uint Const   = 1;
        public const uint Ramp    = 2;
        public const uint Square  = 3;
        public const uint Sine    = 4;
        public const uint Triangle = 5;
        public const uint SawUp   = 6;
        public const uint SawDown = 7;
        public const uint Spring  = 8;
        public const uint Damper  = 9;
        public const uint Inertia = 10;
        public const uint Friction = 11;
    }

    /// <summary>
    /// Manages force feedback (rumble) state for a single device.
    /// Tracks cached settings values for change detection and converts
    /// XInput vibration motor speeds to SDL rumble calls.
    ///
    /// Sends rumble only when a motor value changes, with a uint.MaxValue
    /// duration to mimic XInput's "set and forget" behavior. SDL caps every
    /// duration at 0xFFFF ms, about 65.5 s, the Linux kernel's limit
    /// (SDL_MAX_RUMBLE_DURATION_MS, SDL_sysjoystick.h), and its update loop
    /// stops the motors when that runs out. The SDL wrapper asks again for a
    /// level held that long (SdlDeviceWrapper.RenewHeldRumble, #572).
    ///
    /// <para>A haptic device gets two effects: the main one for game force
    /// and rumble, and one of its own for the auto-center spring, so rumble
    /// plays on top of centering (#572), as FFBTestTool runs its background
    /// spring beside a second effect (FfbDevice.cs, the main and spring
    /// slots). A device that turns out to hold one effect keeps the spring
    /// and rumble waits, as before. A game's spring, damper, inertia or
    /// friction has an effect of its own too, beside the game's force.</para>
    /// </summary>
    public class ForceFeedbackState
    {
        // ─────────────────────────────────────────────
        //  Cached motor speeds for change detection
        // ─────────────────────────────────────────────

        /// <summary>Whether the last rumble emit failed, so the HAPTICDIAG
        /// probe logs a failure run once instead of every poll (the cache
        /// below advances only on success, which re-enters that block
        /// forever while a write keeps failing).</summary>
        private bool _lastEmitFailed;
        /// <summary>Directional/condition twin of <see cref="_lastEmitFailed"/>,
        /// so a persistently failing write logs once per run rather than per
        /// poll.</summary>
        private bool _lastDirFailed;

        private ushort _cachedLeftMotorSpeed;
        private ushort _cachedRightMotorSpeed;
        private ushort _cachedLeftTriggerMotorSpeed;
        private ushort _cachedRightTriggerMotorSpeed;
        private bool _scalarNeedsWrite;
        /// <summary>Direct-writer twin of <see cref="_scalarNeedsWrite"/>. The
        /// impulse and converter paths record the snapshot BEFORE their write,
        /// so a write the device refused left the cache holding a value the
        /// motors never received and every later frame at that same value read
        /// as unchanged and skipped the retry. Set on a refused write, consumed
        /// by the next snapshot.</summary>
        private bool _directWriteNeedsRetry;

        /// <summary>One SDL haptic effect this state owns on the device.</summary>
        private sealed class EffectSlot
        {
            internal int Id = -1;
            internal bool Created;
            /// <summary>SDL's type of the effect that was made.</summary>
            internal ushort Type;
        }

        /// <summary>The main effect: game force, Constant Force and rumble.</summary>
        private readonly EffectSlot _main = new();
        /// <summary>The game's spring, damper, inertia or friction, which
        /// plays beside the force in the main effect.</summary>
        private readonly EffectSlot _condition = new();
        /// <summary>The auto-center spring's own effect (#572).</summary>
        private readonly EffectSlot _spring = new();
        /// <summary>Vehicle mode's centering (#588): its force, and the
        /// spring, the damper and the friction the wheel runs itself.</summary>
        private readonly EffectSlot _centerForce = new(), _centerSpring = new(), _centerDamper = new(),
            _centerFriction = new();

        /// <summary>What a haptic device turned out to hold. One: a second
        /// effect was refused while the first ran, and the refused one then
        /// ran alone. Enough: both ran at once, or a refusal turned out not to
        /// be about room, so a later refusal is retried like any failed
        /// write. Unknown until one of those happens.</summary>
        private enum EffectRoom : byte { Unknown, One, Enough }
        private EffectRoom _room;
        /// <summary>The haptic handle <see cref="_room"/> was learned on. A
        /// reopened device starts over.</summary>
        private IntPtr _roomHandle;

        internal delegate int CreateEffectHandler(IntPtr handle, ref SDL_HapticEffect effect);
        internal delegate bool UpdateEffectHandler(IntPtr handle, int id, ref SDL_HapticEffect effect);
        internal CreateEffectHandler CreateEffect = SDL_CreateHapticEffect;
        internal UpdateEffectHandler UpdateEffect = SDL_UpdateHapticEffect;
        internal Func<IntPtr, int, uint, bool> RunEffect = SDL_RunHapticEffect;
        internal Func<IntPtr, int, bool> StopEffect = SDL_StopHapticEffect;
        internal Action<IntPtr, int> DestroyEffect = SDL_DestroyHapticEffect;
        /// <summary>The clock a refusal's wait and a wave's age are read
        /// on.</summary>
        internal Func<long> Now = static () => EffectClock.NowMs;

        // Copy mutable condition axes before delivery and acknowledge only success.
        private DirectionalSnapshot? _cachedDirectional;
        /// <summary>The force the main effect was last given.</summary>
        private DirectionalSnapshot? _forceSent;
        /// <summary>The condition effect the device was last asked for. Beside
        /// a force it is asked for when it changed, and again a while after the
        /// device refused it (<see cref="_refusedAt"/>).</summary>
        private DirectionalSnapshot? _conditionAsked;
        /// <summary>The device refused the force with no condition effect in
        /// its way, so none is let go for it again.</summary>
        private bool _forceRefused;
        /// <summary>The level of rumble that the main effect holds as a
        /// constant force, or null while it holds anything else.</summary>
        private short? _buzzLevel;
        /// <summary>The device plays a wave or the rumble of the last
        /// <see cref="SetDeviceForces"/> as one constant force after the other,
        /// so it holds one level of it until the next call. Who has a frame of
        /// another PC once calls again with it.</summary>
        public bool PlaysInSteps { get; private set; }
        /// <summary>When the wave in the main effect began, how much of it was
        /// over when the effect was made, in ms, and when the game last started
        /// it (<see cref="WavePlacement.At"/>).</summary>
        private long _waveSince, _waveOver, _waveStarted;
        /// <summary>When the device refused the force or the condition effect
        /// while it plays the other one. Null while it plays both, and for a
        /// device that holds one effect.</summary>
        private long? _refusedAt;
        /// <summary>How long the refused one waits. A device can refuse an
        /// effect for a moment, and one that never takes it costs a call each
        /// time.</summary>
        private const int RefusalRestMs = 1000;
        private bool RefusedOneIsDue => _refusedAt is long at && Now() - at >= RefusalRestMs;

        private readonly record struct ConditionSnapshot(short PositiveCoefficient,
            short NegativeCoefficient, short Offset, uint DeadBand,
            uint PositiveSaturation, uint NegativeSaturation)
        {
            internal static ConditionSnapshot Capture(ConditionAxisData value) => new(
                value.PositiveCoefficient, value.NegativeCoefficient, value.Offset,
                value.DeadBand, value.PositiveSaturation, value.NegativeSaturation);
        }

        private readonly record struct DirectionalSnapshot(bool HasDirectionalData,
            bool HasConditionData, uint EffectType, short SignedMagnitude,
            ushort Direction, uint Period, WavePlacement Placement, byte DeviceGain, int OverallGain,
            ushort LeftMotorSpeed, ushort RightMotorSpeed, int ConditionAxisCount,
            ConditionSnapshot Axis0, ConditionSnapshot Axis1, uint ConditionType, ForceEffect Beside)
        {
            internal static DirectionalSnapshot Capture(Vibration value, int overallGain)
            {
                int count = value.HasConditionData
                    ? Math.Clamp(value.ConditionAxisCount, 0, Math.Min(value.ConditionAxes?.Length ?? 0, 2)) : 0;
                return new(value.HasDirectionalData, value.HasConditionData, value.EffectType,
                    value.SignedMagnitude, value.Direction, value.Period, value.WavePlacement with { At = 0 }, value.DeviceGain,
                    overallGain, value.LeftMotorSpeed, value.RightMotorSpeed, count,
                    count > 0 ? ConditionSnapshot.Capture(value.ConditionAxes[0]) : default,
                    count > 1 ? ConditionSnapshot.Capture(value.ConditionAxes[1]) : default,
                    count > 0 ? value.Beside.ConditionType : 0, count > 0 ? value.Beside.Force : default);
            }

            /// <summary>The force by itself, without the motor levels, which
            /// follow the condition effect too. A frame without the condition
            /// effect's kind is from a PC of an earlier version
            /// (OutputEffectCodec). It has the strongest effect alone, which is
            /// the force unless it is of a condition's kind.</summary>
            internal DirectionalSnapshot Force()
            {
                var force = ConditionType != 0 ? Beside
                    : IsConditionEffect(EffectType) ? default
                    : new ForceEffect(EffectType, SignedMagnitude, Direction, Period, Placement);
                return new(force.SignedMagnitude != 0, false, force.EffectType, force.SignedMagnitude, force.Direction,
                    force.Period, force.WavePlacement with { At = 0 }, DeviceGain, OverallGain, 0, 0, 0, default, default, 0, default);
            }

            /// <summary>The snapshot for a device whose one effect that pushes is
            /// a constant force: a wave that the device does not list is the
            /// force it is at this moment. The next moment's is another snapshot,
            /// so the wave goes out step by step, as a native wheel's
            /// does.</summary>
            internal DirectionalSnapshot Sampled(Vibration value, uint features)
            {
                var now = this;
                if (IsPeriodicEffect(EffectType) && (features & SdlWaveType(EffectType)) == 0)
                    now = now with
                    {
                        EffectType = FfbEffectTypes.Const, SignedMagnitude = LevelNow(EffectType, SignedMagnitude, Period, value.WavePlacement),
                        Period = 0, Placement = default,
                    };
                if (IsPeriodicEffect(Beside.EffectType) && (features & SdlWaveType(Beside.EffectType)) == 0)
                    now = now with
                    {
                        Beside = new ForceEffect(FfbEffectTypes.Const,
                            LevelNow(Beside.EffectType, Beside.SignedMagnitude, Beside.Period, Beside.WavePlacement), Beside.Direction, 0),
                    };
                return now;
            }

            /// <summary>Whether <see cref="Sampled"/> gives another force from
            /// one moment to the next.</summary>
            internal bool Swings(uint features)
                => SwingsAs(EffectType, SignedMagnitude, features) || SwingsAs(Beside.EffectType, Beside.SignedMagnitude, features);

            private static bool SwingsAs(uint effectType, short magnitude, uint features)
                => magnitude != 0 && IsPeriodicEffect(effectType) && (features & SdlWaveType(effectType)) == 0;

            private static short LevelNow(uint effectType, short magnitude, uint period, WavePlacement placement)
                => (short)Math.Clamp(magnitude * PeriodicWaveform(effectType, period, placement, HeldLevelMs) + placement.Offset, -10000, 10000);

            /// <summary>The condition effect by itself, with its own
            /// kind.</summary>
            internal DirectionalSnapshot Condition()
                => new(false, true, ConditionType != 0 ? ConditionType : EffectType, 0, 0, 0, default, DeviceGain, OverallGain,
                    0, 0, ConditionAxisCount, Axis0, Axis1, 0, default);
        }

        // Software auto-center spring (generic SDL wheels) change detection
        private bool _autoCenterActive;
        private short _autoCenterCoeff;

        // Vehicle mode's centering (#588): what each effect last took, the
        // effects the device refused, and the handle both were learned on.
        private bool _centerHeld;
        private short _centerLevel;
        private (int Coefficient, int Saturation) _centerSpringSet, _centerDamperSet, _centerFrictionSet;
        private PadForge.Engine.Steering.CenteringEffects _centerRefused;
        /// <summary>The driver refused centering's constant force, which is
        /// not asked for again until centering lets go.</summary>
        private bool _centerForceRefused;
        private IntPtr _centerHandle;

        // ─────────────────────────────────────────────
        //  Public state
        // ─────────────────────────────────────────────

        /// <summary>
        /// The most recent left (low-frequency) motor speed sent to the device (0–65535).
        /// </summary>
        public ushort LeftMotorSpeed { get; private set; }

        /// <summary>
        /// The most recent right (high-frequency) motor speed sent to the device (0–65535).
        /// </summary>
        public ushort RightMotorSpeed { get; private set; }

        /// <summary>
        /// The most recent left impulse trigger motor speed sent to the device (0–65535).
        /// </summary>
        public ushort LeftTriggerMotorSpeed { get; private set; }

        /// <summary>
        /// The most recent right impulse trigger motor speed sent to the device (0–65535).
        /// </summary>
        public ushort RightTriggerMotorSpeed { get; private set; }

        /// <summary>
        /// Whether force feedback is currently active on the device.
        /// </summary>
        public bool IsActive { get; private set; }

        // ─────────────────────────────────────────────
        //  Xbox One+ skip-SDL path bookkeeping
        // ─────────────────────────────────────────────

        /// <summary>Used by <c>InputManager.Step2.ApplyForceFeedback</c> for
        /// Xbox One+ controllers (Microsoft VID 0x045E + an impulse-trigger
        /// PID — see <see cref="XboxControllerIdentity"/>). PadForge writes
        /// those devices via raw HID through
        /// <c>XboxImpulseHidWriter</c>, bypassing SDL entirely. This method
        /// owns the change-detection bookkeeping that
        /// <see cref="SetDeviceForces"/> normally provides for SDL devices:
        /// returns true when motor values differ from the last write
        /// (caller should issue a fresh HID write), false when they match
        /// (skip the HID write entirely). The public motor-speed and
        /// <see cref="IsActive"/> fields are always updated so the UI
        /// activity meter and Force Feedback group reflect what was dispatched.</summary>
        public bool TryRecordXboxImpulseSnapshot(
            ushort leftMotor, ushort rightMotor,
            ushort leftTrigger, ushort rightTrigger)
        {
            bool changed = _directWriteNeedsRetry
                        || leftMotor != _cachedLeftMotorSpeed
                        || rightMotor != _cachedRightMotorSpeed
                        || leftTrigger != _cachedLeftTriggerMotorSpeed
                        || rightTrigger != _cachedRightTriggerMotorSpeed;
            // One retry per failure. The caller marks the write it is about to
            // make again if that one fails too, and a flag left set would have
            // every later identical frame write again at polling cadence.
            _directWriteNeedsRetry = false;

            _cachedLeftMotorSpeed = leftMotor;
            _cachedRightMotorSpeed = rightMotor;
            _cachedLeftTriggerMotorSpeed = leftTrigger;
            _cachedRightTriggerMotorSpeed = rightTrigger;

            LeftMotorSpeed = leftMotor;
            RightMotorSpeed = rightMotor;
            LeftTriggerMotorSpeed = leftTrigger;
            RightTriggerMotorSpeed = rightTrigger;
            IsActive = leftMotor > 0 || rightMotor > 0 || leftTrigger > 0 || rightTrigger > 0;

            return changed;
        }

        /// <summary>Two-motor form of <see cref="TryRecordXboxImpulseSnapshot"/>
        /// for direct writers without trigger motors (the Padix PSX/USB
        /// converter). Same cache, same IsActive rule, triggers recorded as
        /// zero.</summary>
        public bool TryRecordMotorSnapshot(ushort leftMotor, ushort rightMotor)
            => TryRecordXboxImpulseSnapshot(leftMotor, rightMotor, 0, 0);

        /// <summary>Marks the snapshot just recorded as undelivered, so the next
        /// call returns true at the same values instead of reporting unchanged.
        /// The direct-writer counterpart of the success-gated scalar cache in
        /// <see cref="SetDeviceForces"/>. The device may run at the level it
        /// had, so it counts as active whatever the snapshot says.</summary>
        public void MarkDirectWriteFailed()
        {
            _directWriteNeedsRetry = true;
            IsActive = true;
        }

        // ─────────────────────────────────────────────
        //  Stop
        // ─────────────────────────────────────────────

        /// <summary>Max-folds the trigger-motor channels into their side's
        /// body motor (#271 item 2). Pure; internal for the unit tests.</summary>
        internal static void FoldTriggersIntoMains(Vibration v, ref ushort left, ref ushort right)
        {
            if (v == null) return;
            if (v.LeftTriggerMotorSpeed > left) left = v.LeftTriggerMotorSpeed;
            if (v.RightTriggerMotorSpeed > right) right = v.RightTriggerMotorSpeed;
        }

        /// <summary>The same fold for a direct writer without trigger motors
        /// (the Padix converter, a Bliss-Box port), when the device's setting
        /// asks for it, as <see cref="SetDeviceForces"/> applies it on SDL's
        /// path. Those writers take only the two body levels, so without it
        /// the setting did nothing there.</summary>
        public static void FoldTriggersForDirectWriter(PadSetting ps, ushort leftTrigger, ushort rightTrigger,
            ref ushort left, ref ushort right)
        {
            if (!TryParseBool(ps?.TriggerRumbleFold)) return;
            if (leftTrigger > left) left = leftTrigger;
            if (rightTrigger > right) right = rightTrigger;
        }

        /// <summary>Sends the levels last asked of this device through SDL's
        /// joystick rumble again and records them as delivered, for a
        /// Bliss-Box port the switch hands back to SDL, which SDL never opens
        /// as a haptic device (the fork maps all four port IDs as a gamepad,
        /// SDL_gamepad_db_community.h:305-308, and SDL_IsJoystickHaptic
        /// refuses a gamepad, SDL_haptic.c:347-348). A Remote Link peer sends
        /// a steady level once, so waiting for the next change would leave the
        /// motors stopped. A level goes out after a stop: SDL skips a write
        /// that repeats the levels it last took (SDL_joystick.c:3226-3229),
        /// and a GPA's final stop from the retired port can end a level SDL
        /// took while the port was retiring. A device with no SDL motors takes
        /// no level, so the recorded ones are dropped: kept, they would go
        /// back to the port at the next switch-on however long ago a game or a
        /// peer ended them. False when SDL refused the stop or the level: a
        /// refused stop leaves SDL's record at a level the port's final stop
        /// may have ended, which the level's write then skips as
        /// unchanged.</summary>
        public bool ResendScalar(ISdlInputDevice device)
        {
            if (device == null) return true;
            if (!device.HasRumble)
            {
                ForgetForces();
                return true;
            }
            ushort left = LeftMotorSpeed, right = RightMotorSpeed;
            bool delivered = device.StopRumble();
            if (delivered && (left != 0 || right != 0)) delivered = device.SetRumble(left, right, uint.MaxValue);
            if (delivered)
            {
                _cachedLeftMotorSpeed = left;
                _cachedRightMotorSpeed = right;
                _scalarNeedsWrite = false;
            }
            else _scalarNeedsWrite = true;
            return delivered;
        }

        /// <summary>
        /// Stops all rumble on the device and resets cached state. Returns false
        /// when the device refused to stop its motors. They run on then, so it
        /// stays active and the next level is written, whichever it is.
        /// </summary>
        /// <param name="device">The SDL device wrapper to stop.</param>
        public bool StopDeviceForces(ISdlInputDevice device)
        {
            if (device == null)
                return true;

            bool stopped = true, triggersStopped = true;
            if (device.HasHaptic)
            {
                StopAndDestroySpring(device);
                StopAndDestroyGameEffects(device);
                ReleaseCentering(device);
            }
            else if (device.HasRumble)
            {
                stopped = device.StopRumble();
            }
            else
            {
                return true;
            }

            // Impulse triggers stop in parallel, through the gamepad handle
            // rather than the joystick's, or through the device itself when
            // it relays its feedback (#600).
            if (device.HasRumbleTriggers
                && (device.GamepadHandle != IntPtr.Zero || device is IRelayedFeedbackDevice))
            {
                triggersStopped = device.SetTriggerRumble(0, 0, 0);
            }

            ushort leftTrigger = _cachedLeftTriggerMotorSpeed, rightTrigger = _cachedRightTriggerMotorSpeed;
            ForgetForces();
            if (stopped && triggersStopped) return true;
            IsActive = true;
            _scalarNeedsWrite = !stopped;
            if (!triggersStopped) (_cachedLeftTriggerMotorSpeed, _cachedRightTriggerMotorSpeed) = (leftTrigger, rightTrigger);
            return false;
        }

        /// <summary>Every recorded level and cache back to rest, with no
        /// write to the device.</summary>
        private void ForgetForces()
        {
            _cachedLeftMotorSpeed = 0;
            _cachedRightMotorSpeed = 0;
            _cachedLeftTriggerMotorSpeed = 0;
            _cachedRightTriggerMotorSpeed = 0;
            _scalarNeedsWrite = false;
            _cachedDirectional = null;
            _autoCenterActive = false;
            _autoCenterCoeff = 0;
            LeftMotorSpeed = 0;
            RightMotorSpeed = 0;
            LeftTriggerMotorSpeed = 0;
            RightTriggerMotorSpeed = 0;
            IsActive = false;
        }

        // ─────────────────────────────────────────────
        //  Set
        // ─────────────────────────────────────────────

        /// <summary>
        /// Calculates and applies rumble forces to the device based on PadSetting
        /// configuration and incoming XInput vibration values.
        ///
        /// The method:
        /// 1. Reads gain (overall strength) and per-motor strength from PadSetting.
        /// 2. Applies gain scaling to the raw XInput motor speeds.
        /// 3. Swaps motors if configured.
        /// 4. Only sends to hardware when values change (avoids SDL rumble restart gaps).
        ///
        /// <para>══════════════════════════════════════════════════════════════</para>
        /// <para><b>NOT REACHED FOR SONY DUALSENSE / DUALSHOCK 4.</b></para>
        /// <para>══════════════════════════════════════════════════════════════</para>
        /// <para><c>InputManager.Step2.ApplyForceFeedback</c> returns early
        /// for Sony VID 0x054C with DS5 / DS5 Edge / DS4 PIDs before this
        /// method is called. Sony pads receive their entire effect packet
        /// (rumble + lightbar + AT + mic LED) from
        /// <c>UserEffectsDispatcher</c> via <c>PlayStationEffectWriter</c>. SDL is
        /// the sole writer for Xbox / generic gamepads / FFB joysticks —
        /// never for Sony.</para>
        /// <para>If a future change wants to route Sony pads through this
        /// path again, undo BOTH the Step 2 skip AND the dispatcher's
        /// always-write rumble bytes. Half-and-half produces the
        /// audio-rumble + animated-lightbar race that motivated the
        /// architecture (see memory: sony-rumble-sole-writer-architecture.md).</para>
        /// </summary>
        /// <param name="ud">The user device data model (for device reference).</param>
        /// <param name="device">The SDL device wrapper to rumble.</param>
        /// <param name="ps">PadSetting containing force feedback configuration.</param>
        /// <param name="v">Vibration values from the virtual controller callback (LeftMotorSpeed, RightMotorSpeed).</param>
        /// <returns>False when the device refused a write, so it holds what it
        /// had. The same values written again reach it once it takes
        /// them.</returns>
        public bool SetDeviceForces(UserDevice ud, ISdlInputDevice device, PadSetting ps, Vibration v)
        {
            PlaysInSteps = false;
            if (device == null || (!device.HasRumble && !device.HasHaptic))
                return true;

            if (ps == null || v == null)
                return StopDeviceForces(device);

            // Vehicle mode's centering (#588) has effects of its own, made
            // ahead of the game's and the rumble's. A device with room for
            // fewer effects than both want gives centering what it has, the
            // rule the auto-center spring keeps with rumble.
            if (device.HasHaptic)
                ApplyCentering(device, v.CenteringActive, v.Centering);
            bool taken = SetGameForces(ud, device, ps, v);
            // Held centering counts, so a wheel unassigned from its slot
            // still gets the stop that releases it.
            if (_centerHeld) IsActive = true;
            return taken;
        }

        /// <summary>The game's force, Constant Force, the auto-center spring
        /// and rumble. Returns false when the device refused one.</summary>
        private bool SetGameForces(UserDevice ud, ISdlInputDevice device, PadSetting ps, Vibration v)
        {
            // A device that holds one effect gives it to Vehicle mode's centering
            // while centering holds it, and the game's force and rumble wait, the
            // rule the auto-center spring keeps with rumble (HoldsOnlyTheSpring).
            if (device.HasHaptic && CenteringHoldsAnEffect && RoomOf(device.HapticHandle) == EffectRoom.One)
            {
                if (GameHoldsAnEffect)
                    StopAndDestroyGameEffects(device);
                LeftMotorSpeed = 0;
                RightMotorSpeed = 0;
                IsActive = true;
                return true;
            }

            // Parse gain settings from PadSetting.
            int overallGain = TryParseInt(ps.ForceOverall, 100);
            int leftGain = TryParseInt(ps.LeftMotorStrength, 100);
            int rightGain = TryParseInt(ps.RightMotorStrength, 100);
            bool swapMotors = TryParseBool(ps.ForceSwapMotor);

            // Clamp gains to 0–100.
            overallGain = Math.Clamp(overallGain, 0, 100);
            leftGain = Math.Clamp(leftGain, 0, 100);
            rightGain = Math.Clamp(rightGain, 0, 100);

            // ── Path 1: Directional haptic (FFB joysticks / wheels) ──
            // If the vibration carries directional FFB data and the device has haptic
            // support, route through the directional path for true force direction.
            if (device.HasHaptic && (v.HasDirectionalData || v.HasConditionData))
            {
                // The game's own force, or Constant Force, takes the wheel, so
                // the auto-center spring lets go, as it did when the two shared
                // one effect: Constant Force and centering are alternatives on
                // this path (#282). Released before the game's effect is made,
                // so a device that holds one effect has room for it.
                if (_spring.Created || _autoCenterActive)
                    StopAndDestroySpring(device);

                var snapshot = DirectionalSnapshot.Capture(v, overallGain);
                if (device.HapticStrategy == HapticEffectStrategy.Constant)
                {
                    PlaysInSteps = snapshot.Swings(device.HapticFeatures);
                    snapshot = snapshot.Sampled(v, device.HapticFeatures);
                }
                if (_cachedDirectional == snapshot && !RefusedOneIsDue)
                    return true;

                _waveStarted = (snapshot.ConditionType != 0 ? v.Beside.Force.WavePlacement : v.WavePlacement).At;
                bool success;
                if (snapshot.HasConditionData && snapshot.ConditionAxisCount > 0)
                {
                    success = SetForceAndCondition(device, snapshot, overallGain);
                }
                else if (EndCondition(device) && _forceSent == snapshot.Force())
                {
                    // The condition effect ended, and the force goes on as it is.
                    success = true;
                }
                else if (snapshot.HasDirectionalData)
                {
                    success = SetDirectionalHapticForces(device, snapshot, overallGain);
                    if (success) _forceSent = snapshot.Force();
                }
                else
                {
                    success = false;
                }

                // Same throttle the scalar path uses below. The directional
                // and condition writes had NO failure logging at all, so a
                // wheel whose effect never landed produced complete silence
                // while the cache stayed unadvanced and the write retried every
                // poll. Log once per failure run; a success re-arms it.
                if (!success && CenteringHoldsAnEffect && RoomOf(device.HapticHandle) == EffectRoom.Unknown
                    && GameRefusedBesideCentering(device, snapshot, overallGain))
                {
                    LeftMotorSpeed = 0;
                    RightMotorSpeed = 0;
                    IsActive = true;
                    return true;
                }
                if (success && CenteringHoldsAnEffect)
                    NoteRoom(device, EffectRoom.Enough, "runs the game's effect beside Vehicle mode's centering");

                bool dirLogWorthy = success || !_lastDirFailed;
                _lastDirFailed = !success;
                if (!success && dirLogWorthy)
                    SdlDiagLog.WriteLine(
                        $"HAPTICDIAG directional write FAILED type={v.EffectType}"
                        + $" mag={v.SignedMagnitude} dir={v.Direction}"
                        + $" cond={v.HasConditionData} viaHaptic={device.HasHaptic}");

                if (success)
                {
                    _cachedDirectional = snapshot;
                    // Also update scalar cache to stay in sync.
                    _cachedLeftMotorSpeed = snapshot.LeftMotorSpeed;
                    _cachedRightMotorSpeed = snapshot.RightMotorSpeed;
                    _scalarNeedsWrite = true;
                }

                LeftMotorSpeed = v.LeftMotorSpeed;
                RightMotorSpeed = v.RightMotorSpeed;
                IsActive = v.LeftMotorSpeed > 0 || v.RightMotorSpeed > 0 ||
                           v.HasDirectionalData || v.HasConditionData;
                return success;
            }

            // ── Path 2: Standard scalar rumble ──
            // Leaving a game effect must replace or stop its native effect even
            // when scalar motor values match.
            if (_cachedDirectional.HasValue)
            {
                _cachedDirectional = null;
            }
            EndCondition(device);
            _forceSent = null;

            // ── Path 1b: Software auto-center spring (generic FFB wheels) ──
            // Non-vendor wheels routed through SDL get no firmware centering. When
            // the game isn't sending its own FFB this frame and the Auto Centering
            // Strength slider is set, hold a steering-axis spring centered at 0 so
            // the wheel returns to center. Vendor wheels (Logitech / Fanatec /
            // Thrustmaster) own centering in their native writers and never reach
            // SetDeviceForces. The spring has an effect of its own, so the rumble
            // below plays on top of it (#572), as Fanatec's software spring keeps
            // its own slot beside the force in Step 2's vendor branch. A device
            // that holds one effect keeps the spring, and its rumble waits.
            short springCoeff = AutoCenterCoefficient(device, ps);
            if (HoldsOnlyTheSpring(device, springCoeff))
            {
                LeftMotorSpeed = 0;
                RightMotorSpeed = 0;
                IsActive = true;
                return true;
            }

            // Scalar values are already audio-mixed and gain/swap-scaled:
            // InputManager.ApplyForceFeedback runs ScaleRumbleForDevice for
            // this device once for each slot it is mapped to, with that
            // (device, slot) PadSetting, and passes the max of the results
            // here.
            // Reapplying leftGain/rightGain/overallGain/swap here would
            // double-attenuate. The directional/haptic
            // branches above still consume overallGain via SignedMagnitude
            // scaling — that's intentional and stays.
            ushort finalLeft = v.LeftMotorSpeed;
            ushort finalRight = v.RightMotorSpeed;

            // Trigger fold (#271 item 2, the Trigger Routing inverse): a
            // device without trigger motors drops the game's LT/RT
            // channels entirely. Opt-in per device, each trigger channel
            // max-folds into its side's body motor. The trigger values in
            // v are scaled by the same upstream chain as the mains, and
            // devices WITH trigger motors keep their dedicated write, so
            // the fold never double-renders.
            if (!device.HasRumbleTriggers && TryParseBool(ps.TriggerRumbleFold))
                FoldTriggersIntoMains(v, ref finalLeft, ref finalRight);

            // Main rumble changes include retiring a directional effect. Rumble
            // that a device plays as a constant force changes as it goes on.
            bool taken = true;
            if (_scalarNeedsWrite || finalLeft != _cachedLeftMotorSpeed || finalRight != _cachedRightMotorSpeed
                || _buzzLevel.HasValue && (finalLeft != 0 || finalRight != 0))
            {
                bool scalarSuccess;
                if (device.HasHaptic)
                {
                    scalarSuccess = SetHapticForces(device, finalLeft, finalRight);
                    if (CenteringHoldsAnEffect && RumbleRefusedBesideCentering(device, scalarSuccess, finalLeft, finalRight))
                    {
                        LeftMotorSpeed = 0;
                        RightMotorSpeed = 0;
                        IsActive = true;
                        return true;
                    }
                    if (SpringKeepsTheOnlyEffect(device, scalarSuccess, finalLeft, finalRight, springCoeff))
                    {
                        LeftMotorSpeed = 0;
                        RightMotorSpeed = 0;
                        IsActive = true;
                        return true;
                    }
                }
                else if (finalLeft == 0 && finalRight == 0)
                {
                    scalarSuccess = device.StopRumble();
                }
                else
                {
                    scalarSuccess = device.SetRumble(finalLeft, finalRight, uint.MaxValue);
                }

                // HAPTICDIAG (2026-07-24 rumble regression): the emit's
                // success was invisible, so a failing SDL write and a
                // successful one that the firmware ignores were
                // indistinguishable. Nintendo only. NOT transition-only on
                // its own: the cache below advances only on success, so a
                // persistently failing write re-enters this block every
                // poll. Log the failure once per (device, value) run and
                // let success re-arm it (audit 2026-07-24, lens 1n).
                bool emitLogWorthy = scalarSuccess || !_lastEmitFailed;
                _lastEmitFailed = !scalarSuccess;
                if (ud != null && ud.VendorId == 0x057E && emitLogWorthy)
                    SdlDiagLog.WriteLine(
                        $"HAPTICDIAG emit L={finalLeft} R={finalRight} ok={scalarSuccess}"
                        + $" viaHaptic={device.HasHaptic} gamepadHandle={(device.GamepadHandle != IntPtr.Zero)}");

                if (scalarSuccess)
                {
                    _cachedLeftMotorSpeed = finalLeft;
                    _cachedRightMotorSpeed = finalRight;
                    _scalarNeedsWrite = false;
                }
                taken = scalarSuccess;
            }

            PlaysInSteps = _buzzLevel.HasValue;
            LeftMotorSpeed = finalLeft;
            RightMotorSpeed = finalRight;

            // Impulse triggers, gated on the device's capability. They go
            // through SDL3's gamepad-level trigger rumble (Xbox One+ family),
            // or the device's own pass-on when it relays its feedback (#600).
            // Already scaled and swapped by ApplyForceFeedback /
            // ScaleTriggerRumble before the Vibration lands here.
            ushort finalLT = v.LeftTriggerMotorSpeed;
            ushort finalRT = v.RightTriggerMotorSpeed;
            if (device.HasRumbleTriggers
                && (device.GamepadHandle != IntPtr.Zero || device is IRelayedFeedbackDevice)
                && (finalLT != _cachedLeftTriggerMotorSpeed || finalRT != _cachedRightTriggerMotorSpeed))
            {
                if (device.SetTriggerRumble(finalLT, finalRT, uint.MaxValue))
                {
                    _cachedLeftTriggerMotorSpeed = finalLT;
                    _cachedRightTriggerMotorSpeed = finalRT;
                }
                else taken = false;
            }
            LeftTriggerMotorSpeed = finalLT;
            RightTriggerMotorSpeed = finalRT;

            // A held spring counts, so a wheel unassigned from its slot still
            // gets the stop that releases it. So does a refused stop, which
            // left the level before it on.
            IsActive = finalLeft > 0 || finalRight > 0 || finalLT > 0 || finalRT > 0 || _autoCenterActive || !taken;
            return taken;
        }

        // ─────────────────────────────────────────────
        //  Directional haptic (FFB joysticks / wheels)
        // ─────────────────────────────────────────────

        /// <summary>
        /// Signed 16-bit steering-axis force level for a single-axis FFB wheel,
        /// from a directional <see cref="Vibration"/>: applies device + overall
        /// gain and projects the polar direction onto the X (steering) axis.
        /// Mirrors the single-axis branch of <see cref="SetDirectionalHapticForces"/>
        /// (constant.level) so the native vendor HID writers (Logitech / Fanatec)
        /// produce the same force the SDL haptic path would. Returns 0 when there
        /// is no directional data. Keep in sync with the projection in
        /// SetDirectionalHapticForces.
        /// </summary>
        /// <param name="everyMs">How long a wave keeps a level
        /// (<see cref="WaveLevelMs"/>, <see cref="HeldLevelMs"/>).</param>
        public static short ComputeWheelSteeringLevel(Vibration v, int overallGain, int everyMs = 1)
        {
            // Sampled steering level: the projected peak modulated by the periodic
            // waveform at this instant, so wheels that render periodics in host
            // software (Logitech / Fanatec, which have no firmware periodic generator
            // and software-render via an hrtimer in lg4ff / ftecff) reproduce the
            // effect as an oscillating constant force. Constant / ramp keep the peak.
            short peak = ComputeWheelSteeringPeak(v, overallGain);
            short offset = ComputeWheelSteeringOffset(v, overallGain);
            if (peak == 0 && offset == 0) return 0;
            return new WheelWave(peak, v.EffectType, v.Period, v.WavePlacement with { Offset = offset }).LevelNow(everyMs);
        }

        /// <summary>The wave behind the level that
        /// <see cref="ComputeWheelSteeringLevel"/> gives, or
        /// <see cref="ComputeWheelRumbleLevel"/> where a game plays a rumble and
        /// no force. Its peak is 0 while nothing swings: a steady force, a wave
        /// without a share on the steering axis, no rumble.</summary>
        /// <param name="overallGain">The Overall Gain setting for a force. A
        /// rumble's motor levels in <paramref name="v"/> carry it
        /// already.</param>
        public static WheelWave WheelWaveOf(Vibration v, int overallGain)
        {
            if (v == null) return default;
            if (!v.HasDirectionalData) return RumbleWave(v, 100);
            return v.Period == 0 || !IsPeriodicEffect(v.EffectType) ? default
                : new WheelWave(ComputeWheelSteeringPeak(v, overallGain), v.EffectType, v.Period,
                    v.WavePlacement with { Offset = ComputeWheelSteeringOffset(v, overallGain) });
        }

        /// <summary>How long a wave keeps a level on a wheel that is sent its
        /// levels without a wait (RawHidOutput.Start): the time between two of
        /// new-lg4ff's and hid-fanatecff's (DEFAULT_TIMER_PERIOD).</summary>
        public const int WaveLevelMs = 2;

        /// <summary>The same where each level is a write that the pass waits
        /// for, or a frame to another PC.</summary>
        public const int HeldLevelMs = 16;

        /// <summary>The steering-axis peak of a directional effect — the gain-scaled
        /// magnitude projected onto the wheel axis, WITHOUT periodic-waveform sampling.
        /// Thrustmaster uploads this as the amplitude of a firmware periodic effect (the
        /// T300 runs the waveform onboard, higher fidelity than host sampling), so this
        /// stays the steady peak; <see cref="ComputeWheelSteeringLevel"/> samples the
        /// waveform for wheels that have no firmware periodic generator.</summary>
        public static short ComputeWheelSteeringPeak(Vibration v, int overallGain)
            => SteeringShare(v, v?.SignedMagnitude ?? 0, overallGain);

        /// <summary>The steady force a wave swings around, on the wheel axis
        /// as <see cref="ComputeWheelSteeringPeak"/> has the peak. 0 for every
        /// other effect.</summary>
        public static short ComputeWheelSteeringOffset(Vibration v, int overallGain)
            => SteeringShare(v, v?.WavePlacement.Offset ?? 0, overallGain);

        private static short SteeringShare(Vibration v, short magnitude, int overallGain)
        {
            if (v == null || !v.HasDirectionalData) return 0;
            double gainScale = (v.DeviceGain / 255.0) * (Math.Clamp(overallGain, 0, 100) / 100.0);
            double scaledMag = Math.Clamp(magnitude * gainScale, -10000, 10000);
            double angleRad = (v.Direction / 32767.0) * 2.0 * Math.PI;
            double projected = Math.Clamp(scaledMag * Math.Sin(angleRad), -10000, 10000);
            return (short)(projected * 32767 / 10000);
        }

        /// <summary>True for the periodic effect types (square/sine/triangle/sawtooth)
        /// that a firmware periodic generator can run, vs constant/ramp/condition.</summary>
        public static bool IsPeriodicEffect(uint effectType) =>
            effectType >= FfbEffectTypes.Square && effectType <= FfbEffectTypes.SawDown;

        /// <summary>True for the condition effect types
        /// (spring/damper/inertia/friction), which answer the wheel's
        /// position or speed and push nothing of their own.</summary>
        public static bool IsConditionEffect(uint effectType) =>
            effectType >= FfbEffectTypes.Spring && effectType <= FfbEffectTypes.Friction;

        /// <summary>Instantaneous -1..+1 multiplier for a periodic effect type at the
        /// current time, so a native wheel reproduces the waveform by sampling it each
        /// frame. Returns 1.0 for constant/ramp or a missing period (steady magnitude).
        /// The wave runs from its own start and begins at its phase
        /// (hid-lg4ff.c lg4ff_update_state).</summary>
        /// <param name="everyMs">How long the wave keeps a value.</param>
        internal static double PeriodicWaveform(uint effectType, uint periodMs, WavePlacement placement, int everyMs)
        {
            if (periodMs == 0 || effectType < FfbEffectTypes.Square || effectType > FfbEffectTypes.SawDown)
                return 1.0;
            // Never below 0: C# takes the sign of the dividend through %, and
            // every waveform below assumes a phase in [0, 1). Under it,
            // triangle and both sawtooths return up to 3.0 instead of 1.0,
            // which triples the force until the caller's clamp saturates it,
            // and square stops alternating and holds +1. A 32-bit tick count
            // did that after 24.9 days of uptime. Here the time that a value
            // is kept can begin before the wave does.
            long age = Math.Max(0, EffectClock.NowMs / everyMs * everyMs - placement.At);
            double phase = age % (long)periodMs / (double)periodMs; // 0..1
            if (placement.Phase != 0) phase = (phase + placement.Phase / 36000.0) % 1.0;
            return PeriodicWaveformAtPhase(effectType, phase);
        }

        /// <summary>The waveform's shape alone, as an instantaneous -1..+1
        /// multiplier for a normalized phase in [0, 1). Split out from the
        /// clock so the shape is verifiable without one.</summary>
        internal static double PeriodicWaveformAtPhase(uint effectType, double phase)
            => effectType switch
            {
                FfbEffectTypes.Square   => phase < 0.5 ? 1.0 : -1.0,
                FfbEffectTypes.Sine     => Math.Sin(phase * 2.0 * Math.PI),
                FfbEffectTypes.Triangle => 4.0 * Math.Abs(phase - 0.5) - 1.0,  // +1 at 0, -1 at 0.5
                FfbEffectTypes.SawUp    => 2.0 * phase - 1.0,                  // -1 -> +1
                FfbEffectTypes.SawDown  => 1.0 - 2.0 * phase,                  // +1 -> -1
                _ => 1.0,
            };

        /// <summary>A wave from the other side of a device's one axis, as a
        /// wave from this side: the same shape upside down. A square, a sine and
        /// a triangle are that half a turn later. A saw is the other saw at the
        /// same point of its cycle.</summary>
        public static (uint EffectType, int Phase) TurnedRound(uint effectType, int phase) => effectType switch
        {
            FfbEffectTypes.SawUp => (FfbEffectTypes.SawDown, phase),
            FfbEffectTypes.SawDown => (FfbEffectTypes.SawUp, phase),
            _ => (effectType, (phase + 18000) % 36000),
        };

        /// <summary>Translates rumble (the main and impulse-trigger motors, from any
        /// virtual controller, Xbox or Sony) into a steering-axis vibration for
        /// native-FFB wheels, which have no rumble motor. Mirrors the Sine haptic strategy joysticks get in
        /// <see cref="SetHapticForces"/>: magnitude from the dominant motor, a low
        /// frequency for the heavy motor and a higher one for the light motor. The
        /// returned constant-force level oscillates over time so the wheel buzzes
        /// instead of pulling to one side. Returns 0 when there is no rumble.</summary>
        /// <param name="everyMs">How long the buzz keeps a level
        /// (<see cref="WaveLevelMs"/>, <see cref="HeldLevelMs"/>).</param>
        public static short ComputeWheelRumbleLevel(Vibration v, int overallGain, int everyMs = 1)
            => v == null ? (short)0 : RumbleWave(v, overallGain).LevelNow(everyMs);

        private static WheelWave RumbleWave(Vibration v, int overallGain)
        {
            // Include the impulse-trigger motors: Xbox racing FFB routes engine and
            // road feel through them. Left motor + left trigger are the heavy /
            // low-frequency channels, right motor + right trigger the light / high.
            int heavy = Math.Max(v.LeftMotorSpeed, v.LeftTriggerMotorSpeed);
            int light = Math.Max(v.RightMotorSpeed, v.RightTriggerMotorSpeed);
            return Buzz(heavy, light, (v.DeviceGain / 255.0) * (Math.Clamp(overallGain, 0, 100) / 100.0));
        }

        /// <summary>Rumble as a constant force that swings to both sides. It
        /// has no start of its own and runs by the clock.</summary>
        private static WheelWave Buzz(int heavy, int light, double gainScale)
        {
            int mag = (int)(Math.Min(Math.Max(heavy, light) >> 1, 32767) * gainScale);
            // heavy channel -> low freq, light -> high (matches SetHapticForces)
            return mag <= 0 ? default : new WheelWave((short)mag, FfbEffectTypes.Sine, heavy >= light ? 120u : 40u, default);
        }

        /// <summary>
        /// Sends a directional constant or periodic force to an SDL haptic device.
        /// For joysticks (2+ axes): uses polar direction for true 2D force.
        /// For wheels (1 axis): projects the polar direction onto the steering axis.
        /// Falls back to scalar SetHapticForces if the device lacks the required effect type.
        /// </summary>
        private bool SetDirectionalHapticForces(ISdlInputDevice device, DirectionalSnapshot v, int overallGain)
        {
            short scaledMag = ScaledMagnitude(v, overallGain);

            if (scaledMag == 0 && Scaled(v.Placement.Offset, v, overallGain) == 0)
            {
                StopAndDestroyHapticEffect(device);
                return true;
            }

            // HID output reads raw HID logical units (0–32767). Convert to SDL polar (0–36000 hundredths of degrees).
            int sdlPolar = (int)(v.Direction / 32767.0 * 36000.0);
            uint features = device.HapticFeatures;
            bool isSingleAxis = device.NumHapticAxes <= 1;

            var effect = new SDL_HapticEffect();
            uint effectType = v.EffectType;

            if (effectType == FfbEffectTypes.Const || effectType == FfbEffectTypes.Ramp)
            {
                if ((features & SDL_HAPTIC_CONSTANT) == 0)
                    return SetHapticForces(device, v.LeftMotorSpeed, v.RightMotorSpeed);

                effect.constant.type = (ushort)SDL_HAPTIC_CONSTANT;
                effect.constant.length = SDL_HAPTIC_INFINITY;
                effect.constant.attack_length = 0;
                effect.constant.fade_length = 0;

                if (isSingleAxis)
                {
                    // Wheel: project 2D polar direction onto steering axis (X).
                    // sin(angle) gives X component: 0°=N → sin=0, 90°→sin=1 (CW), 270°→sin=-1 (CCW).
                    double angleRad = (v.Direction / 32767.0) * 2.0 * Math.PI;
                    double xComponent = Math.Sin(angleRad);
                    short projectedMag = (short)Math.Clamp(scaledMag * xComponent, -10000, 10000);
                    // Scale -10000..+10000 → -32767..+32767.
                    effect.constant.level = (short)(projectedMag * 32767 / 10000);
                    effect.constant.direction.type = SDL_HAPTIC_STEERING_AXIS;
                }
                else
                {
                    // Joystick: full 2D polar direction.
                    // Scale -10000..+10000 → -32767..+32767.
                    effect.constant.level = (short)(scaledMag * 32767 / 10000);
                    effect.constant.direction.type = SDL_HAPTIC_POLAR;
                    effect.constant.direction.dir0 = sdlPolar;
                }
            }
            else if (effectType >= FfbEffectTypes.Square && effectType <= FfbEffectTypes.SawDown)
            {
                // Periodic effects: Sine, Square, Triangle, SawtoothUp, SawtoothDown.
                // A wheel gets the part on the steering axis (X), and a wave from
                // the other side of it turned round.
                double xComponent = isSingleAxis ? Math.Sin((v.Direction / 32767.0) * 2.0 * Math.PI) : 1.0;
                int phase = v.Placement.Phase;
                if (xComponent < 0) (effectType, phase) = TurnedRound(effectType, phase);
                ushort sdlType = SdlWaveType(effectType);
                if ((features & sdlType) == 0)
                    return SetHapticForces(device, v.LeftMotorSpeed, v.RightMotorSpeed);

                effect.periodic.type = sdlType;
                effect.periodic.length = SDL_HAPTIC_INFINITY;
                int magnitude = Math.Abs((int)scaledMag) * 32767 / 10000;
                int period = (int)Math.Clamp(v.Period, 1, 65535);
                effect.periodic.period = (ushort)period;
                effect.periodic.phase = (ushort)((phase + WaveOver(v.EffectType, sdlType) * 36000 / period) % 36000);
                double offset = Scaled(v.Placement.Offset, v, overallGain);

                if (isSingleAxis)
                {
                    magnitude = (int)Math.Round(magnitude * Math.Abs(xComponent));
                    offset *= xComponent;
                    effect.periodic.direction.type = SDL_HAPTIC_STEERING_AXIS;
                }
                else
                {
                    effect.periodic.direction.type = SDL_HAPTIC_POLAR;
                    effect.periodic.direction.dir0 = sdlPolar;
                }
                effect.periodic.magnitude = (short)Math.Min(magnitude, 32767);
                effect.periodic.offset = (short)((short)offset * 32767 / 10000);
            }
            else
            {
                // Unknown effect type — fall back to scalar rumble.
                return SetHapticForces(device, v.LeftMotorSpeed, v.RightMotorSpeed);
            }

            return ApplyHapticEffect(device, ref effect);
        }

        /// <summary>How much of a wave is over when its effect is made, in ms.
        /// A new wave begins with its effect. A saw that a game turns to the
        /// other side while it plays is the other saw
        /// (<see cref="TurnedRound"/>), and SDL changes no effect's type
        /// (SDL_UpdateHapticEffect), so that saw gets a new effect. It goes on
        /// there from where it is, unless the game started it again.</summary>
        private long WaveOver(uint effectType, ushort sdlType)
        {
            if (!_main.Created || _forceSent?.EffectType != effectType) (_waveSince, _waveOver) = (Now(), 0);
            else if (_main.Type != sdlType) _waveOver = Math.Max(0, Now() - Math.Max(_waveSince, _waveStarted));
            return _waveOver;
        }

        private static ushort SdlWaveType(uint effectType) => effectType switch
        {
            FfbEffectTypes.Square   => (ushort)SDL_HAPTIC_SQUARE,
            FfbEffectTypes.Triangle => (ushort)SDL_HAPTIC_TRIANGLE,
            FfbEffectTypes.SawUp    => (ushort)SDL_HAPTIC_SAWTOOTHUP,
            FfbEffectTypes.SawDown  => (ushort)SDL_HAPTIC_SAWTOOTHDOWN,
            _ => (ushort)SDL_HAPTIC_SINE
        };

        /// <summary>The magnitude with the device-level and overall
        /// gains.</summary>
        private static short ScaledMagnitude(in DirectionalSnapshot v, int overallGain)
            => Scaled(v.SignedMagnitude, v, overallGain);

        private static short Scaled(short magnitude, in DirectionalSnapshot v, int overallGain)
        {
            double gainScale = (v.DeviceGain / 255.0) * (overallGain / 100.0);
            return (short)Math.Clamp(magnitude * gainScale, -10000, 10000);
        }

        /// <summary>
        /// Plays a game's condition effect and, beside it, the game's force. SDL
        /// gives each an id of its own, and the device plays them at once. Each
        /// is updated when it changed. The condition effect used to take the
        /// force's place, so a wheel had no steering force while a game played
        /// a spring or a damper.
        /// <para>A device without room for both refuses the one it is asked
        /// for last and goes on with the other (SDL_dinputhaptic.c
        /// SDL_DINPUT_HapticNewEffect, SDL_syshaptic.c
        /// SDL_SYS_HapticNewEffect). The refused one is tried alone, once per
        /// device, to learn whether it is about room, as centering does it
        /// (<see cref="ApplyCenteringEffect"/>). A device that holds one effect
        /// has the force, and the condition effect while no force
        /// plays. Any other is asked for the refused one again a second
        /// later.</para>
        /// <para>A device that does not list the condition effect plays the
        /// force, or rumbles while there is none. One whose rumble would be a
        /// constant force plays nothing then: a condition effect pushes nothing
        /// that rests.</para>
        /// </summary>
        private bool SetForceAndCondition(ISdlInputDevice device, DirectionalSnapshot v, int overallGain)
        {
            var force = v.Force();
            var condition = v.Condition();
            bool listed = SdlConditionType(device, condition.EffectType) != 0;
            if (!listed)
                ReleaseCondition(device);

            // A wave of next to no strength can still hold a steady force.
            if (ScaledMagnitude(force, overallGain) == 0 && Scaled(force.Placement.Offset, force, overallGain) == 0)
            {
                _refusedAt = null;
                if (!listed)
                {
                    // The rumble takes the main effect from the force.
                    _forceSent = null;
                    return device.HapticStrategy == HapticEffectStrategy.Constant
                        ? SetHapticForces(device, 0, 0)
                        : SetHapticForces(device, v.LeftMotorSpeed, v.RightMotorSpeed);
                }
                if (_main.Created)
                    StopAndDestroyHapticEffect(device);
                return (_condition.Created && _conditionAsked == condition) || AskForCondition(device, condition, overallGain);
            }

            IntPtr haptic = device.HapticHandle;
            // Centering's effect counts as one the device holds.
            bool learns = RoomOf(haptic) == EffectRoom.Unknown && !CenteringHoldsAnEffect;
            if (RoomOf(haptic) == EffectRoom.One)
            {
                ReleaseCondition(device);
                _conditionAsked = condition;
            }

            bool pushes = SetForceBesideCondition(device, force, v, overallGain);
            if (!pushes && _condition.Created && !_forceRefused)
            {
                // The force goes first: the condition effect makes room for it.
                ReleaseCondition(device);
                pushes = SetForceBesideCondition(device, force, v, overallGain);
                if (pushes) _conditionAsked = condition;
                if (learns)
                    NoteRoom(device, pushes ? EffectRoom.One : EffectRoom.Enough, pushes
                        ? "holds one effect: a game's force has it and the condition effect waits"
                        : "refused a game's force even alone");
                if (pushes) NoteRefusal(haptic, refused: true);
            }
            if (pushes) _forceRefused = false;
            else if (!_condition.Created) _forceRefused = true;

            if (!listed || (_conditionAsked == condition && (_condition.Created || !RefusedOneIsDue)))
            {
                if (_condition.Created) NoteRefusal(haptic, refused: !pushes);
                return pushes || _condition.Created;
            }
            bool resists = AskForCondition(device, condition, overallGain);
            if (pushes && resists)
                NoteRoom(device, EffectRoom.Enough, "runs a game's condition effect beside its force");
            else if (pushes && learns)
            {
                StopAndDestroyHapticEffect(device);
                if (AskForCondition(device, condition, overallGain))
                {
                    NoteRoom(device, EffectRoom.One, "holds one effect: a game's force has it and the condition effect waits");
                    ReleaseCondition(device);
                }
                else NoteRoom(device, EffectRoom.Enough, "refused a game's condition effect even alone");
                pushes = SetForceBesideCondition(device, force, v, overallGain);
            }
            // Refused beside a force that plays, it is asked for again when it
            // changed or its rest is over. With neither of the two on the
            // device, both are.
            _conditionAsked = pushes || resists ? condition : null;
            NoteRefusal(haptic, refused: pushes != resists);
            return pushes || resists;
        }

        /// <summary>Notes that the device refused the force or the condition
        /// effect while it plays the other, or that it plays both.</summary>
        private void NoteRefusal(IntPtr haptic, bool refused)
            => _refusedAt = refused && RoomOf(haptic) != EffectRoom.One ? Now() : null;

        private bool SetForceBesideCondition(ISdlInputDevice device, in DirectionalSnapshot force, in DirectionalSnapshot v, int overallGain)
        {
            if (_forceSent == force) return true;
            if (!SetDirectionalHapticForces(device,
                    force with { LeftMotorSpeed = v.LeftMotorSpeed, RightMotorSpeed = v.RightMotorSpeed }, overallGain))
                return false;
            _forceSent = force;
            return true;
        }

        private bool AskForCondition(ISdlInputDevice device, in DirectionalSnapshot condition, int overallGain)
        {
            bool taken = SetConditionHapticForces(device, condition, overallGain);
            _conditionAsked = condition;
            return taken;
        }

        /// <summary>SDL's type of a condition effect, or 0 when the device does
        /// not list it.</summary>
        private static ushort SdlConditionType(ISdlInputDevice device, uint effectType)
        {
            uint type = effectType switch
            {
                FfbEffectTypes.Spring   => SDL_HAPTIC_SPRING,
                FfbEffectTypes.Damper   => SDL_HAPTIC_DAMPER,
                FfbEffectTypes.Inertia  => SDL_HAPTIC_INERTIA,
                FfbEffectTypes.Friction => SDL_HAPTIC_FRICTION,
                _ => 0
            };
            return (ushort)(device.HapticFeatures & type);
        }

        /// <summary>
        /// Sends a condition effect (spring/damper/friction/inertia) to an SDL haptic device
        /// with full per-axis coefficients.
        /// </summary>
        private bool SetConditionHapticForces(ISdlInputDevice device, DirectionalSnapshot v, int overallGain)
        {
            double gainScale = (v.DeviceGain / 255.0) * (overallGain / 100.0);

            var effect = new SDL_HapticEffect();
            effect.condition.type = SdlConditionType(device, v.EffectType);
            effect.condition.direction.type = SDL_HAPTIC_CARTESIAN;
            effect.condition.direction.dir0 = 1;
            effect.condition.length = SDL_HAPTIC_INFINITY;

            // Copy per-axis condition data (axis 0 = X, axis 1 = Y).
            int axisCount = v.ConditionAxisCount;
            for (int i = 0; i < axisCount; i++)
            {
                var ca = i == 0 ? v.Axis0 : v.Axis1;
                // Scale coefficients: HID -10000..+10000 → SDL -32767..+32767 with gain.
                short rCoeff = (short)Math.Clamp(ca.PositiveCoefficient * gainScale * 32767 / 10000, -32767, 32767);
                short lCoeff = (short)Math.Clamp(ca.NegativeCoefficient * gainScale * 32767 / 10000, -32767, 32767);
                // The limit is a force too, so the gain is in it. Rounded up: a
                // limit of 0 is none to some drivers.
                ushort rSat = (ushort)Math.Clamp(Math.Ceiling(ca.PositiveSaturation * 65535 / 10000 * gainScale), 0, 65535);
                ushort lSat = (ushort)Math.Clamp(Math.Ceiling(ca.NegativeSaturation * 65535 / 10000 * gainScale), 0, 65535);
                short center = (short)Math.Clamp(ca.Offset * 32767 / 10000, -32767, 32767);
                ushort dead = (ushort)Math.Clamp(ca.DeadBand * 65535 / 10000, 0, 65535);

                if (i == 0)
                {
                    effect.condition.right_coeff0 = rCoeff;
                    effect.condition.left_coeff0 = lCoeff;
                    effect.condition.right_sat0 = rSat;
                    effect.condition.left_sat0 = lSat;
                    effect.condition.center0 = center;
                    effect.condition.deadband0 = dead;
                }
                else
                {
                    effect.condition.right_coeff1 = rCoeff;
                    effect.condition.left_coeff1 = lCoeff;
                    effect.condition.right_sat1 = rSat;
                    effect.condition.left_sat1 = lSat;
                    effect.condition.center1 = center;
                    effect.condition.deadband1 = dead;
                }
            }

            return ApplyEffect(device, ref effect, _condition);
        }

        /// <summary>The one predicate for "this device may hold the software
        /// auto-center spring", shared verbatim by the Wheel group's
        /// hasGenericWheel gate (PadPage.SyncTabVisibility) so the Wheel group
        /// and the spring can never disagree (#282: the tab appeared or the slider
        /// worked, never reliably both, when the two sites drifted).
        ///
        /// <para>The old clause here was NumHapticAxes &lt;= 1. That hid the
        /// tab for a wheelbase-plus-pedals composite that reports two haptic
        /// axes despite a perfectly good spring (#282, Moza). What actually
        /// keeps gamepads out is the DEVICE TYPE: SDL types wheels
        /// SDL_JOYSTICK_TYPE_WHEEL and SdlDeviceWrapper maps that to
        /// InputDeviceType.Driving, the same source the Wheel group's CapType
        /// check uses. Axis count is a shape detail, not an identity.</para></summary>
        public static bool IsGenericWheelSpringCapable(bool hasHaptic, uint hapticFeatures, int inputDeviceType)
        {
            return hasHaptic
                && (hapticFeatures & SDL_HAPTIC_SPRING) != 0
                && inputDeviceType == InputDeviceType.Driving;
        }

        /// <summary>Overload for a live device.</summary>
        public static bool IsGenericWheelSpringCapable(ISdlInputDevice device)
        {
            return device != null
                && IsGenericWheelSpringCapable(device.HasHaptic, device.HapticFeatures, device.GetInputDeviceType());
        }

        /// <summary>The spring coefficient, 0 to 32767, that the Wheel group's
        /// Auto Centering Strength asks of a generic FFB wheel routed through
        /// SDL, or 0 for a device that takes no software spring. Logitech,
        /// Fanatec and Thrustmaster get theirs from their native writers.</summary>
        private static short AutoCenterCoefficient(ISdlInputDevice device, PadSetting ps)
        {
            if (!IsGenericWheelSpringCapable(device))
                return 0;
            // Vehicle mode centers with effects of its own (#588), so the
            // slider's spring rests while it is on.
            if (ps.CenteringMode == "1" && IsGenericWheelVehicleCapable(device))
                return 0;
            int strength = Math.Clamp(TryParseInt(ps.AutoCenterStrength, 0), 0, 100);
            return (short)(strength * 32767 / 100); // 0..100% -> 0..32767
        }

        /// <summary>
        /// Holds the auto-center spring in its own effect, or lets it go at a
        /// coefficient of 0 so the wheel goes slack instead of staying sprung from
        /// a prior frame's value. True only on a device that holds one effect,
        /// where the spring keeps it and rumble waits, as before #572. A spring
        /// refused beside the main effect is tried alone, once per device, to
        /// learn which kind of device it is.
        /// </summary>
        private bool HoldsOnlyTheSpring(ISdlInputDevice device, short coeff)
        {
            if (coeff <= 0)
            {
                if (_spring.Created || _autoCenterActive)
                    StopAndDestroySpring(device);
                return false;
            }

            IntPtr haptic = device.HapticHandle;
            if (RoomOf(haptic) == EffectRoom.One)
            {
                if (_main.Created)
                    StopAndDestroyHapticEffect(device);
                return ApplyAutoCenterSpring(device, coeff);
            }

            if (ApplyAutoCenterSpring(device, coeff))
            {
                if (_main.Created)
                    NoteRoom(device, EffectRoom.Enough, "runs the centering spring beside its main effect");
                return false;
            }
            if (!_main.Created || RoomOf(haptic) != EffectRoom.Unknown)
                return false;

            // Refused beside the main effect: release that one and try the
            // spring alone. Released rumble is written again below if the
            // spring fails here too, since the release asks for that write.
            StopAndDestroyHapticEffect(device);
            if (ApplyAutoCenterSpring(device, coeff))
            {
                NoteRoom(device, EffectRoom.One, "holds one effect: the centering spring keeps it and rumble waits");
                return true;
            }
            NoteRoom(device, EffectRoom.Enough, "refused the centering spring even alone");
            return false;
        }

        /// <summary>
        /// Learns what a haptic device holds from a rumble write made while the
        /// spring runs. True when the rumble was refused beside the spring and
        /// then ran alone: the device holds one effect, so the spring takes it
        /// back and rumble waits, as before #572.
        /// </summary>
        private bool SpringKeepsTheOnlyEffect(ISdlInputDevice device, bool written,
            ushort left, ushort right, short springCoeff)
        {
            if (!_spring.Created || springCoeff <= 0)
                return false;
            if (written)
            {
                if (_main.Created)
                    NoteRoom(device, EffectRoom.Enough, "runs rumble beside the centering spring");
                return false;
            }
            if (RoomOf(device.HapticHandle) != EffectRoom.Unknown)
                return false;

            // Refused beside the spring: release it and try the rumble alone.
            StopAndDestroySpring(device);
            if (SetHapticForces(device, left, right))
            {
                NoteRoom(device, EffectRoom.One, "holds one effect: the centering spring keeps it and rumble waits");
                StopAndDestroyHapticEffect(device);
                ApplyAutoCenterSpring(device, springCoeff);
                return true;
            }
            NoteRoom(device, EffectRoom.Enough, "refused rumble even alone");
            ApplyAutoCenterSpring(device, springCoeff);
            return false;
        }

        private EffectRoom RoomOf(IntPtr haptic)
            => haptic != IntPtr.Zero && haptic == _roomHandle ? _room : EffectRoom.Unknown;

        private void NoteRoom(ISdlInputDevice device, EffectRoom room, string what)
        {
            IntPtr haptic = device.HapticHandle;
            if (haptic == _roomHandle && room == _room)
                return;
            _roomHandle = haptic;
            _room = room;
            SdlDiagLog.WriteLine($"HAPTICDIAG {device.VendorId:X4}:{device.ProductId:X4} {what}");
        }

        /// <summary>Puts the spring at <paramref name="coeff"/> in its own
        /// effect, or leaves it when it already holds that coefficient.</summary>
        private bool ApplyAutoCenterSpring(ISdlInputDevice device, short coeff)
        {
            if (_autoCenterActive && _spring.Created && coeff == _autoCenterCoeff)
                return true; // unchanged: the spring is already holding, no HID write

            var effect = new SDL_HapticEffect();
            effect.condition.type = (ushort)SDL_HAPTIC_SPRING;
            // CARTESIAN +X, not STEERING_AXIS. SDL encodes STEERING_AXIS as
            // DIEFF_CARTESIAN with a ZERO direction vector
            // (SDL_dinputhaptic.c:591-594), and Moza is the vendor Linux had
            // to special-case for exactly that on CONDITION effects:
            // HID_PIDFF_QUIRK_FIX_CONDITIONAL_DIRECTION (hid-pidff.h:18-19)
            // discards the caller's direction and forces the fixed +X wheel
            // direction 0x4000 (hid-pidff.c:411-413, :152-157). Constant and
            // periodic keep their real direction, which is why the two
            // STEERING_AXIS uses above this method stay as they are. This
            // also ends a disagreement inside this file: the game-driven
            // condition path (SetConditionHapticForces) has always sent
            // CARTESIAN dir0=1, so the auto-center spring was the lone
            // condition effect still sending the zero vector.
            effect.condition.direction.type = SDL_HAPTIC_CARTESIAN;
            effect.condition.direction.dir0 = 1;
            effect.condition.length = SDL_HAPTIC_INFINITY;
            // Symmetric spring centered at 0 on the steering axis: the wheel pulls
            // back toward center with force proportional to displacement.
            effect.condition.right_coeff0 = coeff;
            effect.condition.left_coeff0 = coeff;
            effect.condition.right_sat0 = 0xffff;
            effect.condition.left_sat0 = 0xffff;
            effect.condition.center0 = 0;
            effect.condition.deadband0 = 0;

            if (!ApplyEffect(device, ref effect, _spring))
                return false;
            _autoCenterActive = true;
            _autoCenterCoeff = coeff;
            return true;
        }

        // ─────────────────────────────────────────────
        //  Vehicle mode's centering (#588)
        // ─────────────────────────────────────────────

        /// <summary>The least change in the centering force's level that
        /// is written: a 4000th of the wheel's range. A turning wheel
        /// changes the level every poll, and each write is a call into the
        /// wheel's driver.</summary>
        public const int CenteringLevelStep = 8;

        /// <summary>Whether a wheel routed through SDL can run Vehicle
        /// mode: a wheel by its device type, with a constant force to set
        /// the torque curve by. Logitech, Fanatec and Thrustmaster wheels
        /// take theirs from their native writers.</summary>
        public static bool IsGenericWheelVehicleCapable(bool hasHaptic, uint hapticFeatures, int inputDeviceType)
        {
            return hasHaptic
                && (hapticFeatures & SDL_HAPTIC_CONSTANT) != 0
                && inputDeviceType == InputDeviceType.Driving;
        }

        /// <summary>Overload for a live device.</summary>
        public static bool IsGenericWheelVehicleCapable(ISdlInputDevice device)
        {
            return device != null
                && IsGenericWheelVehicleCapable(device.HasHaptic, device.HapticFeatures, device.GetInputDeviceType());
        }

        /// <summary>The effects a wheel routed through SDL runs itself for
        /// centering: the ones its driver lists, less any it refused when
        /// asked. Friction counts where the driver lists friction or a
        /// damper, since a wheel with no friction effect takes its friction
        /// as a second damper with a full coefficient and a low limit, which
        /// is what the Linux wheel drivers send such a wheel.</summary>
        public PadForge.Engine.Steering.CenteringEffects CenteringEffectsOf(ISdlInputDevice device)
        {
            var effects = PadForge.Engine.Steering.CenteringEffects.None;
            if (device == null || !device.HasHaptic) return effects;
            uint features = device.HapticFeatures;
            if ((features & SDL_HAPTIC_SPRING) != 0) effects |= PadForge.Engine.Steering.CenteringEffects.Spring;
            if ((features & SDL_HAPTIC_DAMPER) != 0) effects |= PadForge.Engine.Steering.CenteringEffects.Damper;
            if ((features & (SDL_HAPTIC_FRICTION | SDL_HAPTIC_DAMPER)) != 0)
                effects |= PadForge.Engine.Steering.CenteringEffects.Friction;
            if (device.HapticHandle == _centerHandle) effects &= ~_centerRefused;
            return effects;
        }

        /// <summary>Holds Vehicle mode's centering on the wheel: a constant
        /// force for the torque curve, and a spring, a damper and a friction
        /// effect the wheel runs itself. Each is written only when it
        /// changes. An effect the driver refuses is not asked for again
        /// until centering is let go, and <see cref="CenteringEffectsOf"/>
        /// then leaves it out, so the next frame is composed without
        /// it.</summary>
        private void ApplyCentering(ISdlInputDevice device, bool active, in PadForge.Engine.Steering.CenteringFrame frame)
        {
            IntPtr haptic = device.HapticHandle;
            if (!active || haptic == IntPtr.Zero)
            {
                if (_centerHeld) ReleaseCentering(device);
                return;
            }
            if (haptic != _centerHandle)
            {
                // A reopened device holds none of the effects made on the old handle.
                ForgetCentering();
                _centerHandle = haptic;
            }
            _centerHeld = true;
            uint features = device.HapticFeatures;

            if ((features & SDL_HAPTIC_CONSTANT) != 0 && !_centerForceRefused)
            {
                short level = frame.Level;
                bool changed = _centerForce.Created
                    ? Math.Abs(level - _centerLevel) >= CenteringLevelStep || (level == 0 && _centerLevel != 0)
                    : level != 0;
                if (changed)
                {
                    var effect = new SDL_HapticEffect();
                    effect.constant.type = (ushort)SDL_HAPTIC_CONSTANT;
                    effect.constant.length = SDL_HAPTIC_INFINITY;
                    effect.constant.level = level;
                    if (device.NumHapticAxes <= 1)
                    {
                        effect.constant.direction.type = SDL_HAPTIC_STEERING_AXIS;
                    }
                    else
                    {
                        // East, the direction whose projection on the steering axis is the level
                        // itself (SetDirectionalHapticForces takes the sine of the angle).
                        effect.constant.direction.type = SDL_HAPTIC_POLAR;
                        effect.constant.direction.dir0 = 9000;
                    }
                    if (ApplyCenteringEffect(device, ref effect, _centerForce)) _centerLevel = level;
                    else if (!_centerForce.Created)
                    {
                        _centerForceRefused = true;
                        SdlDiagLog.WriteLine($"HAPTICDIAG {device.VendorId:X4}:{device.ProductId:X4} refused centering's force");
                    }
                }
            }

            ApplyCenteringCondition(device, _centerSpring, (ushort)SDL_HAPTIC_SPRING,
                (features & SDL_HAPTIC_SPRING) != 0, frame.SpringCoefficient, frame.SpringSaturation,
                ref _centerSpringSet, PadForge.Engine.Steering.CenteringEffects.Spring);
            ApplyCenteringCondition(device, _centerDamper, (ushort)SDL_HAPTIC_DAMPER,
                (features & SDL_HAPTIC_DAMPER) != 0, frame.DamperCoefficient, frame.DamperSaturation,
                ref _centerDamperSet, PadForge.Engine.Steering.CenteringEffects.Damper);
            bool friction = (features & SDL_HAPTIC_FRICTION) != 0;
            ApplyCenteringCondition(device, _centerFriction, (ushort)(friction ? SDL_HAPTIC_FRICTION : SDL_HAPTIC_DAMPER),
                (features & (SDL_HAPTIC_FRICTION | SDL_HAPTIC_DAMPER)) != 0,
                frame.FrictionSaturation > 0 ? 10000 : 0, frame.FrictionSaturation,
                ref _centerFrictionSet, PadForge.Engine.Steering.CenteringEffects.Friction);
        }

        /// <summary>One of centering's condition effects, symmetric about
        /// center on the steering axis. A coefficient or a limit of 0 lets
        /// the effect go.</summary>
        private void ApplyCenteringCondition(ISdlInputDevice device, EffectSlot slot, ushort sdlType, bool listed,
            int coefficient, int saturation, ref (int Coefficient, int Saturation) applied,
            PadForge.Engine.Steering.CenteringEffects flag)
        {
            if (coefficient <= 0 || saturation <= 0)
            {
                if (slot.Created) DestroyEffectIn(device, slot);
                applied = default;
                return;
            }
            if (!listed || (_centerRefused & flag) != 0) return;
            if (slot.Created && applied == (coefficient, saturation)) return;

            var effect = new SDL_HapticEffect();
            effect.condition.type = sdlType;
            // CARTESIAN +X, as the auto-center spring sends it (ApplyAutoCenterSpring).
            effect.condition.direction.type = SDL_HAPTIC_CARTESIAN;
            effect.condition.direction.dir0 = 1;
            effect.condition.length = SDL_HAPTIC_INFINITY;
            short coeff = (short)Math.Clamp(coefficient * 32767L / 10000, 0, 32767);
            ushort sat = (ushort)Math.Clamp(saturation * 65535L / 10000, 0, 65535);
            effect.condition.right_coeff0 = coeff;
            effect.condition.left_coeff0 = coeff;
            effect.condition.right_sat0 = sat;
            effect.condition.left_sat0 = sat;
            effect.condition.center0 = 0;
            effect.condition.deadband0 = 0;

            if (ApplyCenteringEffect(device, ref effect, slot))
            {
                applied = (coefficient, saturation);
                return;
            }
            applied = default;
            _centerRefused |= flag;
            SdlDiagLog.WriteLine($"HAPTICDIAG {device.VendorId:X4}:{device.ProductId:X4} refused centering's {flag} effect");
        }

        /// <summary>Lets go of every centering effect on the wheel.</summary>
        private void ReleaseCentering(ISdlInputDevice device)
        {
            if (device.HapticHandle == _centerHandle)
            {
                DestroyEffectIn(device, _centerForce);
                DestroyEffectIn(device, _centerSpring);
                DestroyEffectIn(device, _centerDamper);
                DestroyEffectIn(device, _centerFriction);
            }
            ForgetCentering();
        }

        /// <summary>Forgets centering's effects without a write: the handle
        /// they were made on is gone, or they were just destroyed.</summary>
        private void ForgetCentering()
        {
            _centerForce.Id = -1; _centerForce.Created = false;
            _centerSpring.Id = -1; _centerSpring.Created = false;
            _centerDamper.Id = -1; _centerDamper.Created = false;
            _centerFriction.Id = -1; _centerFriction.Created = false;
            _centerLevel = 0;
            _centerSpringSet = default;
            _centerDamperSet = default;
            _centerFrictionSet = default;
            _centerRefused = PadForge.Engine.Steering.CenteringEffects.None;
            _centerForceRefused = false;
            _centerHandle = IntPtr.Zero;
            _centerHeld = false;
        }

        /// <summary>Centering holds at least one effect on the wheel.</summary>
        private bool CenteringHoldsAnEffect => _centerHeld
            && (_centerForce.Created || _centerSpring.Created || _centerDamper.Created || _centerFriction.Created);

        /// <summary>Makes or updates one of centering's effects. Refused
        /// beside the game's effect, the game's is let go and centering's is
        /// tried alone, once per device: a device that then runs it holds one
        /// effect, which centering keeps (<see cref="HoldsOnlyTheSpring"/>
        /// learns the same for the auto-center spring).</summary>
        private bool ApplyCenteringEffect(ISdlInputDevice device, ref SDL_HapticEffect effect, EffectSlot slot)
        {
            IntPtr haptic = device.HapticHandle;
            if (RoomOf(haptic) == EffectRoom.One && GameHoldsAnEffect)
                StopAndDestroyGameEffects(device);
            if (ApplyEffect(device, ref effect, slot))
            {
                if (GameHoldsAnEffect)
                    NoteRoom(device, EffectRoom.Enough, "runs Vehicle mode's centering beside the game's effect");
                else if (CenteringEffectsCreated() > 1)
                    NoteRoom(device, EffectRoom.Enough, "runs two of Vehicle mode's centering effects at once");
                return true;
            }
            if (!GameHoldsAnEffect || RoomOf(haptic) != EffectRoom.Unknown)
                return false;
            StopAndDestroyGameEffects(device);
            if (ApplyEffect(device, ref effect, slot))
            {
                NoteRoom(device, EffectRoom.One, "holds one effect: Vehicle mode's centering keeps it and the game waits");
                return true;
            }
            NoteRoom(device, EffectRoom.Enough, "refused Vehicle mode's centering even alone");
            return false;
        }

        private int CenteringEffectsCreated()
            => (_centerForce.Created ? 1 : 0) + (_centerSpring.Created ? 1 : 0)
               + (_centerDamper.Created ? 1 : 0) + (_centerFriction.Created ? 1 : 0);

        /// <summary>The game's force or condition was refused while centering
        /// held the wheel: centering lets go and the game's effect is tried
        /// alone, once per device. True when it then ran: the device holds one
        /// effect, the game's is let go, centering takes the wheel back at the
        /// next poll, and the game waits.</summary>
        private bool GameRefusedBesideCentering(ISdlInputDevice device, DirectionalSnapshot snapshot, int overallGain)
        {
            ReleaseCentering(device);
            bool alone = snapshot.HasConditionData && snapshot.ConditionAxisCount > 0
                ? SetForceAndCondition(device, snapshot, overallGain)
                : SetDirectionalHapticForces(device, snapshot, overallGain);
            if (alone)
            {
                NoteRoom(device, EffectRoom.One, "holds one effect: Vehicle mode's centering keeps it and the game waits");
                StopAndDestroyGameEffects(device);
                return true;
            }
            NoteRoom(device, EffectRoom.Enough, "refused the game's effect even alone");
            return false;
        }

        /// <summary>The rumble twin of <see cref="GameRefusedBesideCentering"/>.
        /// <paramref name="written"/> says the rumble went out beside
        /// centering.</summary>
        private bool RumbleRefusedBesideCentering(ISdlInputDevice device, bool written, ushort left, ushort right)
        {
            if (written)
            {
                if (_main.Created)
                    NoteRoom(device, EffectRoom.Enough, "runs rumble beside Vehicle mode's centering");
                return false;
            }
            if (RoomOf(device.HapticHandle) != EffectRoom.Unknown)
                return false;
            ReleaseCentering(device);
            if (SetHapticForces(device, left, right))
            {
                NoteRoom(device, EffectRoom.One, "holds one effect: Vehicle mode's centering keeps it and rumble waits");
                StopAndDestroyHapticEffect(device);
                return true;
            }
            NoteRoom(device, EffectRoom.Enough, "refused rumble even alone");
            return false;
        }

        // ─────────────────────────────────────────────
        //  Scalar haptic effect routing (fallback)
        // ─────────────────────────────────────────────

        /// <summary>
        /// Translates dual-motor rumble values into an SDL haptic effect based on
        /// the device's <see cref="HapticEffectStrategy"/>. Creates the effect on
        /// first call, updates it on subsequent calls (same change-detection pattern
        /// as the rumble path). A device with nothing but a constant force gets
        /// one that swings to both sides, so a call while the rumble goes on
        /// writes the level of that moment, if it is another one.
        /// </summary>
        private bool SetHapticForces(ISdlInputDevice device, ushort left, ushort right)
        {
            if (left == 0 && right == 0)
            {
                StopAndDestroyHapticEffect(device);
                return true;
            }

            var effect = new SDL_HapticEffect();

            switch (device.HapticStrategy)
            {
                case HapticEffectStrategy.LeftRight:
                    effect.leftright.type = (ushort)SDL_HAPTIC_LEFTRIGHT;
                    effect.leftright.length = SDL_HAPTIC_INFINITY;
                    effect.leftright.large_magnitude = left;
                    effect.leftright.small_magnitude = right;
                    break;

                case HapticEffectStrategy.Sine:
                    effect.periodic.type = (ushort)SDL_HAPTIC_SINE;
                    effect.periodic.direction.type = SDL_HAPTIC_CARTESIAN;
                    effect.periodic.direction.dir0 = 1;
                    effect.periodic.length = SDL_HAPTIC_INFINITY;
                    // Magnitude from dominant motor, period varies by which motor is stronger.
                    short mag = (short)Math.Min(Math.Max(left, right) >> 1, 32767);
                    effect.periodic.magnitude = mag;
                    // Heavy motor → longer period (low freq), light motor → shorter period (high freq).
                    effect.periodic.period = (ushort)(left >= right ? 120 : 40);
                    break;

                case HapticEffectStrategy.Constant:
                    short buzz = Buzz(left, right, 1.0).LevelNow(HeldLevelMs);
                    if (_main.Created && _buzzLevel == buzz) return true;
                    effect.constant.type = (ushort)SDL_HAPTIC_CONSTANT;
                    effect.constant.direction.type = SDL_HAPTIC_CARTESIAN;
                    effect.constant.direction.dir0 = 1;
                    effect.constant.length = SDL_HAPTIC_INFINITY;
                    effect.constant.level = buzz;
                    if (!ApplyHapticEffect(device, ref effect)) return false;
                    _buzzLevel = buzz;
                    return true;

                default:
                    return false;
            }

            return ApplyHapticEffect(device, ref effect);
        }

        /// <summary>
        /// Creates or updates the main haptic effect on the device: game force,
        /// Constant Force and rumble.
        /// </summary>
        private bool ApplyHapticEffect(ISdlInputDevice device, ref SDL_HapticEffect effect)
        {
            _buzzLevel = null;
            return ApplyEffect(device, ref effect, _main);
        }

        /// <summary>
        /// Creates or updates the effect in one slot. On first call, creates the
        /// effect and runs it. On later calls, updates the existing effect in
        /// place, and recreates it when the update is rejected, as a type change
        /// is. Failed starts release the allocation so the next call retries
        /// playback.
        /// </summary>
        private bool ApplyEffect(ISdlInputDevice device, ref SDL_HapticEffect effect, EffectSlot slot)
        {
            IntPtr haptic = device.HapticHandle;
            if (haptic == IntPtr.Zero)
                return false;

            // A problem recording hears each update, effect made or started,
            // and failure, and names the write a force write (#600).
            var trace = Recording.ForceTrace.Sink;
            trace?.Forcing(device);
            if (slot.Created)
            {
                if (UpdateEffect(haptic, slot.Id, ref effect))
                {
                    trace?.Update(device, effect.type, false, false);
                    return true;
                }
                // Recreate after a rejected update, including type changes.
                Release(device, slot);
            }

            slot.Id = CreateEffect(haptic, ref effect);
            if (slot.Id < 0)
            {
                trace?.Failed(device, Recording.ForceTrace.Making, effect.type);
                return false;
            }
            slot.Created = true;
            slot.Type = effect.type;

            if (RunEffect(haptic, slot.Id, SDL_HAPTIC_INFINITY))
            {
                trace?.Update(device, effect.type, true, true);
                return true;
            }
            trace?.Failed(device, Recording.ForceTrace.Starting, effect.type);
            Release(device, slot);
            return false;
        }

        private void Release(ISdlInputDevice device, EffectSlot slot)
        {
            if (slot == _spring) StopAndDestroySpring(device);
            else if (slot == _main) StopAndDestroyHapticEffect(device);
            else if (slot == _condition) ReleaseCondition(device);
            else DestroyEffectIn(device, slot);
        }

        /// <summary>
        /// Stops and destroys the main haptic effect if one is active. The
        /// game's condition effect and the auto-center spring are not touched.
        /// </summary>
        private void StopAndDestroyHapticEffect(ISdlInputDevice device)
        {
            _cachedDirectional = null;
            _forceSent = null;
            _buzzLevel = null;
            _scalarNeedsWrite = true;
            DestroyEffectIn(device, _main);
        }

        /// <summary>The device holds an effect of the game's, or
        /// rumble.</summary>
        private bool GameHoldsAnEffect => _main.Created || _condition.Created;

        private void StopAndDestroyGameEffects(ISdlInputDevice device)
        {
            StopAndDestroyHapticEffect(device);
            EndCondition(device);
        }

        /// <summary>Takes the game's condition effect off the device. The
        /// game can still play it.</summary>
        private void ReleaseCondition(ISdlInputDevice device)
        {
            _cachedDirectional = null;
            _conditionAsked = null;
            _refusedAt = null;
            DestroyEffectIn(device, _condition);
        }

        /// <summary>The game plays no condition effect any more. True when it
        /// did until now.</summary>
        private bool EndCondition(ISdlInputDevice device)
        {
            bool played = _conditionAsked.HasValue;
            ReleaseCondition(device);
            _forceRefused = false;
            return played;
        }

        /// <summary>Stops and destroys the auto-center spring if one is held.</summary>
        private void StopAndDestroySpring(ISdlInputDevice device)
        {
            _autoCenterActive = false;
            _autoCenterCoeff = 0;
            DestroyEffectIn(device, _spring);
        }

        private void DestroyEffectIn(ISdlInputDevice device, EffectSlot slot)
        {
            if (slot.Created && slot.Id >= 0)
            {
                IntPtr haptic = device.HapticHandle;
                if (haptic != IntPtr.Zero)
                {
                    Recording.ForceTrace.Sink?.Forcing(device);
                    StopEffect(haptic, slot.Id);
                    DestroyEffect(haptic, slot.Id);
                    Recording.ForceTrace.Sink?.Stopped(device);
                }
            }

            slot.Id = -1;
            slot.Created = false;
        }

        // ─────────────────────────────────────────────
        //  Change detection
        // ─────────────────────────────────────────────

        // ─────────────────────────────────────────────
        //  Parse helpers
        // ─────────────────────────────────────────────

        private static int TryParseInt(string value, int defaultValue)
        {
            if (string.IsNullOrEmpty(value))
                return defaultValue;
            return int.TryParse(value, out int result) ? result : defaultValue;
        }

        private static bool TryParseBool(string value)
        {
            if (string.IsNullOrEmpty(value))
                return false;
            if (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }
    }

    // ─────────────────────────────────────────────────────────────────
    //  Vibration — force feedback / rumble state for a virtual controller slot
    // ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Represents vibration/force feedback state for a virtual controller slot.
    /// Carries both scalar motor speeds (for rumble devices) and directional FFB
    /// data (for haptic joysticks/wheels). Xbox / PlayStation HIDMaestro
    /// feedback callbacks only set the scalar fields; Extended FFB callback
    /// populates directional fields as well.
    /// </summary>
    public class Vibration
    {
        // ── Scalar (used by Xbox / PlayStation feedback callbacks and rumble path) ──

        /// <summary>Left motor (low-frequency, heavy rumble) speed. Range: 0–65535.</summary>
        public ushort LeftMotorSpeed { get; set; }

        /// <summary>Right motor (high-frequency, light buzz) speed. Range: 0–65535.</summary>
        public ushort RightMotorSpeed { get; set; }

        /// <summary>Left impulse trigger motor speed (Xbox One+ controllers).
        /// Driven by XINPUT_VIBRATION_EX / GameInput's per-trigger vibration API.
        /// 0 on devices without impulse-trigger motors. Range: 0–65535.</summary>
        public ushort LeftTriggerMotorSpeed { get; set; }

        /// <summary>Right impulse trigger motor speed (Xbox One+ controllers).
        /// 0 on devices without impulse-trigger motors. Range: 0–65535.</summary>
        public ushort RightTriggerMotorSpeed { get; set; }

        // ── Directional FFB (populated by Extended FFB callback for haptic devices) ──

        /// <summary>True when directional FFB data is available (Extended path).</summary>
        public bool HasDirectionalData { get; set; }

        /// <summary>Primary effect type for the dominant running effect.</summary>
        public uint EffectType { get; set; }

        /// <summary>Signed magnitude. Range: -10000 to +10000.
        /// Negative = opposite direction for constant force.
        /// For periodic effects: always positive (amplitude).</summary>
        public short SignedMagnitude { get; set; }

        /// <summary>Polar direction in HID logical units (0–32767, maps to 0–360°).
        /// 0 = North/Up, ~8192 = East/Right, ~16384 = South, ~24576 = West/Left.</summary>
        public ushort Direction { get; set; }

        /// <summary>Period in ms for periodic effects (sine, square, triangle, sawtooth).</summary>
        public uint Period { get; set; }

        /// <summary>Where in its cycle a periodic effect begins, and the
        /// steady force it swings around.</summary>
        public WavePlacement WavePlacement { get; set; }

        /// <summary>Device-level gain (0–255). Applied on top of per-effect gain.</summary>
        public byte DeviceGain { get; set; } = 255;

        // ── Condition effect data (for spring/damper/friction/inertia) ──

        /// <summary>True when per-axis condition data is available.</summary>
        public bool HasConditionData { get; set; }

        /// <summary>Per-axis condition coefficients.
        /// Index 0 = X axis, Index 1 = Y axis. Null when no condition data.</summary>
        public ConditionAxisData[] ConditionAxes { get; set; }

        /// <summary>Vehicle mode's centering for a wheel routed through SDL
        /// (#588), composed in the force feedback pass. Not active lets go
        /// of whatever centering the wheel holds.</summary>
        public bool CenteringActive { get; set; }

        /// <summary>The centering frame while <see cref="CenteringActive"/>.</summary>
        public PadForge.Engine.Steering.CenteringFrame Centering;

        /// <summary>Number of valid entries in ConditionAxes (1 for wheels, 2 for joysticks).</summary>
        public int ConditionAxisCount { get; set; }

        /// <summary>The game's effects by kind while a condition effect plays,
        /// for a wheel, which runs them side by side. The members above hold
        /// the strongest effect of all and one condition effect, for a device
        /// that plays one of the two.</summary>
        public WheelEffects Beside { get; set; }

        public Vibration() { }

        public Vibration(ushort leftMotor, ushort rightMotor)
        {
            LeftMotorSpeed = leftMotor;
            RightMotorSpeed = rightMotor;
        }
    }

    /// <summary>What a game plays on a wheel while a condition effect
    /// plays.</summary>
    /// <param name="ConditionType">The kind (FfbEffectTypes) of the effect in
    /// <see cref="Vibration.ConditionAxes"/>, the strongest of those that
    /// play. <see cref="Vibration.EffectType"/>
    /// is the strongest effect's, which can be a force.</param>
    /// <param name="Conditions">The condition effects, one of each
    /// kind.</param>
    /// <param name="Force">The game's constant, ramp and periodic effects as
    /// one force.</param>
    public readonly record struct WheelEffects(uint ConditionType, ConditionSet Conditions, ForceEffect Force);

    /// <summary>A constant, ramp or periodic effect, in the units of
    /// <see cref="Vibration"/>. A magnitude of 0 is no force.</summary>
    public readonly record struct ForceEffect(uint EffectType, short SignedMagnitude, ushort Direction, uint Period,
        WavePlacement WavePlacement = default);

    /// <summary>Where a periodic effect's wave lies: where in its cycle it
    /// begins and when, and the steady force it swings around. A device that
    /// runs the wave itself takes the phase and the offset, and a wave that is
    /// sampled here needs all three.</summary>
    /// <param name="Phase">In hundredths of a degree, 0 to 35999.</param>
    /// <param name="At"><see cref="EffectClock.NowMs"/> at the beginning, or 0
    /// where nothing tells it, as in a linked PC's frame. The wave then runs by
    /// the clock.</param>
    /// <param name="Offset">DIPERIODIC.lOffset, signed and in the units of
    /// <see cref="Vibration.SignedMagnitude"/>.</param>
    public readonly record struct WavePlacement(ushort Phase, long At, short Offset = 0);

    /// <summary>A force on a wheel's steering axis that swings by itself: a
    /// game's wave, or a rumble, which a wheel gets as a sine.</summary>
    /// <param name="Peak">Its strength, of 32767. 0 is no wave.</param>
    /// <param name="EffectType">Its shape (FfbEffectTypes).</param>
    /// <param name="Period">The time of one swing in ms.</param>
    /// <param name="Placement">Where it lies. The offset is the steering
    /// axis's, as the peak is.</param>
    public readonly record struct WheelWave(short Peak, uint EffectType, uint Period, WavePlacement Placement)
    {
        /// <summary>The force it is now.</summary>
        /// <param name="everyMs">How long it keeps a level.</param>
        public short LevelNow(int everyMs)
            => (short)Math.Clamp(Peak * ForceFeedbackState.PeriodicWaveform(EffectType, Period, Placement, everyMs) + Placement.Offset,
                -32767, 32767);
    }

    /// <summary>The condition effects a game plays at once, on the steering
    /// axis, those of one kind as one (<see cref="ConditionAxisData.And"/>).
    /// Inertia resists as a damper does and has the damper's place where no
    /// damper plays: both wheels take it as one (hid-lg4ff.c
    /// lg4ff_calculate_resistance, hid-tmt300rs.c
    /// t300rs_condition_effect_type).</summary>
    public readonly record struct ConditionSet(ConditionAxisData Spring, ConditionAxisData Damper, ConditionAxisData Friction)
    {
        public ConditionSet With(uint kind, ConditionAxisData axis) => kind switch
        {
            FfbEffectTypes.Spring => this with { Spring = axis },
            FfbEffectTypes.Damper => this with { Damper = axis },
            FfbEffectTypes.Inertia when !Damper.Plays => this with { Damper = axis },
            FfbEffectTypes.Friction => this with { Friction = axis },
            _ => this,
        };
    }

    /// <summary>
    /// Per-axis condition effect parameters (spring/damper/friction/inertia).
    /// </summary>
    public record struct ConditionAxisData
    {
        /// <summary>Whether it resists at all: no coefficient is no effect.</summary>
        public readonly bool Plays => PositiveCoefficient != 0 || NegativeCoefficient != 0;
        /// <summary>Positive coefficient (0–10000). Force when displacement > center.</summary>
        public short PositiveCoefficient;
        /// <summary>Negative coefficient (0–10000). Force when displacement &lt; center.</summary>
        public short NegativeCoefficient;
        /// <summary>Center point offset (-10000 to +10000).</summary>
        public short Offset;
        /// <summary>Dead band around center (0–10000).</summary>
        public uint DeadBand;
        /// <summary>Positive saturation (0–10000).</summary>
        public uint PositiveSaturation;
        /// <summary>Negative saturation (0–10000).</summary>
        public uint NegativeSaturation;

        /// <summary>Two effects of one kind as the one that does what they do
        /// together. new-lg4ff and hid-tmff2 play every effect a game starts,
        /// so two springs both pull. A wheel here has one place for each kind.
        /// Each side pushes with both strengths, from the mean of the two
        /// edges at which they begin, each weighted by its strength. That is
        /// exact outside both dead bands. The limits add up too, and there is
        /// none where one of the two has none.</summary>
        public readonly ConditionAxisData And(in ConditionAxisData other)
        {
            if (!Plays) return other;
            if (!other.Plays) return this;
            var (right, rightEdge, rightLimit) = Side(PositiveCoefficient, Offset + (double)DeadBand, PositiveSaturation,
                other.PositiveCoefficient, other.Offset + (double)other.DeadBand, other.PositiveSaturation);
            var (left, leftEdge, leftLimit) = Side(NegativeCoefficient, Offset - (double)DeadBand, NegativeSaturation,
                other.NegativeCoefficient, other.Offset - (double)other.DeadBand, other.NegativeSaturation);
            // A side without a push has no edge of its own.
            if (right == 0) rightEdge = leftEdge;
            if (left == 0) leftEdge = rightEdge;
            return new ConditionAxisData
            {
                PositiveCoefficient = right,
                NegativeCoefficient = left,
                Offset = (short)Math.Round((rightEdge + leftEdge) / 2),
                DeadBand = (uint)Math.Round(Math.Max(0, rightEdge - leftEdge) / 2),
                PositiveSaturation = rightLimit,
                NegativeSaturation = leftLimit,
            };
        }

        private static (short Strength, double Edge, uint Limit) Side(int one, double oneEdge, uint oneLimit,
            int other, double otherEdge, uint otherLimit)
        {
            int both = one + other;
            if (one == 0) return ((short)other, otherEdge, otherLimit);
            if (other == 0) return ((short)one, oneEdge, oneLimit);
            double edge = both == 0 ? 0 : Math.Clamp((one * oneEdge + other * otherEdge) / both, -10000, 10000);
            uint limit = oneLimit == 0 || otherLimit == 0 ? 0 : Math.Min(10000, oneLimit + otherLimit);
            return ((short)Math.Clamp(both, -10000, 10000), edge, limit);
        }
    }
}
