using System;
using System.Collections.Generic;
using System.Linq;
using HIDMaestro;
using PadForge.Engine;
using PadForge.Services;

namespace PadForge.Common.Input
{
    /// <summary>
    /// Unified virtual controller backed by HIDMaestro. Replaces the v2
    /// Xbox360VirtualController, DS4VirtualController, and ExtendedVirtualController
    /// classes — one IVirtualController implementation handles every preset
    /// and custom HID descriptor through a single SDK surface.
    ///
    /// The Type property reports the user-facing category (Xbox / PlayStation /
    /// Extended) so existing per-type counting logic in InputService keeps
    /// working. The actual HIDMaestro profile is supplied at construction.
    /// </summary>
    internal sealed class HMaestroVirtualController : IVirtualController
    {
        private readonly HMContext _ctx;
        private readonly HMProfile _profile;
        // The axes behind the raw rows: the page's, and those of a controller
        // that was saved with HIDMaestro's lists. BuildRawHidState picks one
        // by the controller's counts (HMaestroProfileCatalog.RowsFor).
        private readonly HMaestroProfileCatalog.AxisRows _rows;
        private readonly HMaestroProfileCatalog.AxisRows _savedRows;
        // The axes BuildRawHidState turns back, and the names in the slot's
        // layout they were worked out from (HMaestroProfileCatalog.AxesToTurnBack).
        private HMAxis[] _turnedBack;
        private string _turnedBackFor;
        private readonly VirtualControllerType _type;
        private HMController _controller;
        // Where this controller's frames go, set with _controller: the
        // controller itself, or a submit lane in front of it on a profile
        // whose submit can wait (HMaestroSubmitLane.SubmitCanWait).
        private IHMaestroSubmitTarget _target;
        // The lane _target is, or null.
        private HMaestroSubmitLane _lane;
        // The latch _target is, or null.
        private HMaestroRefusalLatch _latch;
        private HMaestroFfbDecoder _ffbDecoder;
        /// <summary>The motors this controller's game sets, its own from the
        /// registration on. The publication puts them at its pad in
        /// InputManager.VibrationStates and a reorder moves them with the
        /// controller, so a write needs no pad index and cannot land on
        /// another controller's motors. Null before the registration and once
        /// the controller is unregistered.</summary>
        private volatile Vibration _motors;
        internal Vibration Motors => _motors;
        private DualSensePassthroughDispatcher _ds5Dispatcher;
        private UserEffectsDispatcher _userEffectsDispatcher;
        // Guards _userEffectsDispatcher against the attach/teardown race:
        // AttachDeviceConfig runs on the UI thread (InputService's
        // DevicesUpdated handler) while Disconnect runs on the poll thread's
        // destroy pass, and nothing else orders them.
        private readonly object _dispatcherLock = new();
        private bool _disposed;

        // ── Inbound game-feedback pack (issue #236) ──
        // Controller-LOCAL storage for the raw rumble the game sent THIS
        // virtual controller, packed per LfeOutputState. Keyed by the VC
        // instance, never by pad index: the slot-reorder reroute re-points
        // _virtualControllers[] and the pack travels with its VC, so a
        // swap can never land slot A's rumble on slot B the way the
        // captured FeedbackPadIndex could. The poll thread's feedback
        // lane reads it through the CURRENT array position each tick.
        // Provenance-clean by construction: only the game-write callbacks
        // below fill it (never test rumble, macro rumble, or any
        // per-physical-device projection), which is what lets the
        // rumble-to-audio path read it without feedback loops.
        private long _inboundRumblePack;

        /// <summary>The lightbar color a game writes to this Sony virtual,
        /// for the slot's mice and keyboards (#494). Owned here so it moves
        /// with the controller through a reorder, like the rumble pack.</summary>
        private readonly Peripherals.GameLightbar _gameLightbar = new();

        /// <summary>Last logged XUSB SET_STATE shape (length + leading
        /// bytes), so the FFBXIN evidence line fires per dialect change
        /// rather than per packet.</summary>
        private int _lastXusbTraceSig;
        private int _lastFfbAnyTraceSig;

        /// <summary>The packed inbound game-feedback state (see
        /// <see cref="PadForge.Engine.Common.LfeOutputState"/>). Written
        /// by the HM output callbacks, read by the poll thread's feedback
        /// lane. A fresh VC reads 0, so create / recreate starts silent.</summary>
        public long InboundRumblePack => System.Threading.Volatile.Read(ref _inboundRumblePack);

        // DualSense / DualSense Edge VID/PID — used to gate the
        // DS5 effect message pass-through dispatcher.  Both USB and BT
        // variants of each profile share the same VID/PID; the profile
        // ID slug differs but doesn't matter for the gating decision.
        private const ushort SonyVid = 0x054C;
        private const ushort DualSensePid = 0x0CE6;
        private const ushort DualSenseEdgePid = 0x0DF2;
        // Nintendo family: the virtual Switch Pro (HM v1.3.18, HM#33)
        // decodes its rumble outputs onto OutputDecoded like Sony, and
        // so do the Switch 2 Pro composite (HM v1.11.0, HM#66), the
        // Joy-Cons, their charging grip and the N64 pad.
        private const ushort NintendoVid = 0x057E;

        /// <summary>Whether a profile is a DualSense's or a DualSense
        /// Edge's, over USB or Bluetooth.</summary>
        internal static bool IsDualSense(HMProfile profile)
            => profile != null && profile.VendorId == SonyVid
            && (profile.ProductId == DualSensePid || profile.ProductId == DualSenseEdgePid);

        /// <summary>Whether a game can set a light on a virtual controller
        /// with this profile: a DualShock 4 or a DualSense, whose output
        /// carries one.</summary>
        internal static bool HasGameLight(HMProfile profile)
            => profile != null && profile.VendorId == SonyVid
            && profile.ExtendedOutputReport?.Fields.Any(f => f.Semantic == "lightbar") == true;

        private bool IsDualSenseVirtual => IsDualSense(_profile);

        public VirtualControllerType Type => _type;
        public bool IsConnected { get; private set; }
        public int FeedbackPadIndex { get; set; }
        public string ProfileId => _profile.Id;
        public ushort ProfileVendorId => _profile.VendorId;
        /// <summary>The product ID the controller's HID device reports
        /// (HMProfile.HidProductId), which Game Controllers reads an OEM name
        /// under: 0x02FF for the wired Xbox One and Series presets, the USB
        /// product ID for every other preset.</summary>
        public ushort ProfileHidProductId => _profile.HidProductId;

        /// <summary>The composite persona's audio surfaces (HM v1.4.0,
        /// HM#39): game-rendered speaker+haptic PCM out, microphone in,
        /// UAC volume/mute control writes. Null on every UMDF2 profile
        /// and until <see cref="Connect"/> has bound the controller.</summary>
        public HIDMaestro.HMUsbAudio UsbAudio => _controller?.UsbAudio;

        // Cached HMAxis keys for the active profile's first two sticks +
        // first two triggers, resolved once at construction so the per-pass
        // SubmitGamepadState hot path doesn't repeatedly walk
        // _profile.Sticks / _profile.Triggers (each property access
        // allocates a fresh List). HMAxis.None means "this slot doesn't
        // exist on the profile" (e.g. wheels with no second stick); the
        // hot path skips writes to such slots.
        //
        // The standard 6-slot canonical surface maps to whatever HID
        // usages the active profile actually uses — Sony's Z=right-stick
        // and Rx=left-trigger axisMap overrides resolve through
        // _profile.Sticks/_profile.Triggers automatically, so callers
        // pass XInput-convention LX/LY/RX/RY/LT/RT and the profile's
        // simple-view derivation lands them on the right wire axes.
        private HMAxis _axLeftStickX, _axLeftStickY;
        private HMAxis _axRightStickX, _axRightStickY;
        private HMAxis _axLeftTrigger, _axRightTrigger;
        // The trigger rows' wire-field keys when they differ from the
        // canonical positions above (X360: canonical Z/Rz, fields Vx/Vy).
        // HM's lanes disagree across SDK generations about which position
        // they read triggers from — v1.3.9-1.3.16 HID lane: field key;
        // v1.3.17 HID lane: canonical-first with field fallback; v1.3.17
        // GIP/XUSB lane (XInput / WGI consumers): field key only. Mirror
        // every trigger write to both positions so all lanes of whichever
        // SDK is bundled read live values instead of the 0.5 extras seed
        // (which pinned XInput/WGI triggers at 50%, discussion #130).
        private HMAxis _axLeftTriggerField, _axRightTriggerField;

        // Per-call axes scratch dict, allocated once and reused across
        // every SubmitGamepadState / SubmitRawHidState frame to
        // keep the per-pass hot path allocation-free. HMGamepadState.Axes
        // is a Dictionary<HMAxis, float>; the encoder consumes the dict
        // by key lookup and is fine with reused references.
        private readonly Dictionary<HMAxis, float> _axesScratch = new();

        // Idle dedup state for the plain SubmitGamepadState path (in
        // practice Xbox slots: every Extended slot is custom and uses
        // SubmitRawHidState, and Sony rides the extended overload).
        // See the contract note at the skip site.
        //
        // An unchanged frame is sent again every 16 ms. The interval was set
        // in July 2026 against HIDMaestro before v1.3.19, whose XUSB
        // companion zeroed the XInput state after 500 reads of an unchanged
        // SeqNo, and whose driver recycled its handles after every 500 ms
        // without a frame. HIDMaestro dad7b2fc (v1.3.19) ended both, and
        // HIDMaestro keeps that since 2.4.0: the companion remaps after
        // 500 such reads and keeps the last frame's state (companion.c
        // ReadGipDataLocked), and the driver recycles after 8 idle 500 ms
        // waits and keeps the frame it read last (driver.c
        // SharedInputWorkerProc). What the resend still does: each one
        // advances SeqNo, so the companion skips that remap and the driver
        // that recycle, and HID readers of the device get one more report
        // of the unchanged state. XInput readers see no change, since the
        // companion counts a packet only when the decoded state changes
        // (companion.c CompanionReportLocked). PADFORGE_XBOX_KEEPALIVE=0
        // stops the resend, for a bench.
        private Gamepad _lastSubmittedGp;
        private long _lastSubmitTick;
        private bool _hasSubmitted;
        private const int SubmitKeepaliveMs = 16;

        /// <summary>PADFORGE_XBOX_KEEPALIVE=0 at launch: the plain path sends
        /// an unchanged frame once, never again. Unset or any other value, the
        /// 16 ms resend runs.</summary>
        private static readonly bool s_xboxKeepalive =
            KeepaliveFromEnvironment(System.Environment.GetEnvironmentVariable("PADFORGE_XBOX_KEEPALIVE"));

        /// <summary>The bench switch's reading of its value: only "0" turns
        /// the resend off.</summary>
        internal static bool KeepaliveFromEnvironment(string value) => value != "0";

        /// <summary>True when the plain path skips this frame: one has gone
        /// out before, the resend is off or not due
        /// (<paramref name="sinceLastMs"/> under the keepalive), and
        /// <paramref name="gp"/> says what <paramref name="last"/> said. The
        /// frame compare runs last, so a first frame and a resend that is due
        /// skip it.</summary>
        internal static bool SkipsUnchangedFrame(bool hasSubmitted, long sinceLastMs, bool keepalive,
            in Gamepad gp, in Gamepad last)
            => hasSubmitted && (!keepalive || sinceLastMs < SubmitKeepaliveMs) && FrameContent.Same(in gp, in last);

        /// <summary>True for a profile whose inbound feedback is decoded here
        /// rather than read off a PID block in its descriptor. A gate that
        /// only inspects the descriptor cannot see these, and hiding the
        /// feature for them hides something that works.
        ///
        /// <para>Declared beside the decodes it names so they cannot drift
        /// apart: the Deck persona's vendor feature commands, handled in this
        /// file's output path (<see cref="DecodesDeckFeatureFeedback"/>), and
        /// the haptics of the SInput personas and the rumble of the Joy-Cons
        /// and the N64 pad, which arrive as decoded motors
        /// (<see cref="DecodesSInputMotors"/>,
        /// <see cref="DecodesNintendoMotors"/>).</para></summary>
        public static bool DecodesFeedbackWithoutPidBlock(string profileId) =>
            DecodesDeckFeatureFeedback(profileId) || DecodesSInputMotors(profileId) || DecodesNintendoMotors(profileId);

        /// <summary>The Deck persona, whose vendor feature commands (0xEB,
        /// 0xEA and 0x8F) this file's output path decodes. The decode asks
        /// this alone: no other profile's feature writes are Deck commands.</summary>
        internal static bool DecodesDeckFeatureFeedback(string profileId) =>
            string.Equals(profileId, "steam-deck-composite", StringComparison.OrdinalIgnoreCase);

        /// <summary>The two SInput personas (#584), whose haptics HIDMaestro
        /// 2.2.0 decodes into leftMotor and rightMotor (HIDMaestro#75): sinput
        /// from a type 2 write's bytes 3 and 5 and from a type 1 write's
        /// louder amplitude per side, joypad-steam-input from a type 2 write.
        /// Named by profile id, because both are 2E8A:10C6.</summary>
        internal static bool DecodesSInputMotors(string profileId) =>
            SInputReportPacker.IsSInputProfile(profileId)
            || string.Equals(profileId, "joypad-steam-input", StringComparison.OrdinalIgnoreCase);

        /// <summary>The Extended presets of Nintendo pads with a motor, whose
        /// rumble HIDMaestro decodes from reports 0x01 and 0x10: leftMotor
        /// alone for the Joy-Con (L) and the N64 pad, rightMotor alone for the
        /// Joy-Con (R), and both for the charging grip from 2.4.4 on. The SNES
        /// and Sega Genesis pads have no motor. NintendoRumblePresetTests
        /// holds this list to the profiles in HIDMaestro.Core.dll.</summary>
        internal static bool DecodesNintendoMotors(string profileId) =>
            profileId?.ToLowerInvariant() is "joycon-l" or "joycon-l-usb" or "joycon-r" or "joycon-r-usb"
                or "joycon-charging-grip" or "n64-nso" or "n64-nso-usb";

        /// <summary>True for a persona whose device side builds every input
        /// report from a state block, HIDMaestro's own
        /// <see cref="HMProfile.BuildsItsOwnReports"/> (2.0.0): switch-pro,
        /// switch-pro-usb, dualshock-3-full and the Switch 2 Pro composite,
        /// and from 2.3.0 the Joy-Cons, the Nintendo Switch Online pads and
        /// xbox-one-s-full with them, and from 2.4.4 the Joy-Con charging grip
        /// (the whole set is pinned in Switch2ProCompositeTests). It takes
        /// state and no finished frame. A raw submit on it is its
        /// state block, and HMController.SubmitRawReport throws
        /// ArgumentException for any other length. PadForge once kept a test
        /// of its own here, a USB/IP controller on 057E:2069, which named the
        /// Switch 2 Pro composite alone.</summary>
        internal static bool DeviceBuildsReports(HMProfile profile) =>
            profile != null && profile.BuildsItsOwnReports;

        /// <summary>See <see cref="DeviceBuildsReports"/>.</summary>
        internal bool BuildsItsOwnReports { get; }

        /// <summary>True when the controller's report was made from the slot's
        /// counts, as CreateHMaestroController makes it for a customized slot
        /// whose counts or force feedback are not its preset's
        /// (HMaestroProfileCatalog.SendsPlainReport). Any other controller has
        /// its preset's own report, and a frame
        /// <see cref="ExtendedReportPacker"/> lays out by the counts does not
        /// fit it.</summary>
        internal bool ReportFromCounts { get; init; }

        /// <summary>The identity key handed to HIDMaestro for a virtual
        /// controller (HIDMaestro 1.8.0, HM#60). Every device path, the
        /// container id and, for USB/IP personas, the USB serial derive from
        /// it, so the pad comes back at the same paths after a PadForge
        /// restart, a reboot or a driver upgrade, and a program that stored a
        /// binding against the path keeps it (ChasePlane in #395 keys on a
        /// hash of the path).
        ///
        /// <para>The key names the VISUAL POSITION and the controller family,
        /// not the profile and not the pad index. Pad index is data identity
        /// and moves on a reorder, while the visual position is the anchor the
        /// reorder rotates data around (rules b and c at the top of
        /// InputManager.Step5.VirtualDevices.cs). Keyed on the pad index, a
        /// reorder that reused the controller at one position and rebuilt
        /// another left the rebuilt one asking for a key the reused one still
        /// held, and left every pad that moved answering to paths derived from
        /// the index it used to sit at.</para>
        ///
        /// <para>A different profile at the same key keeps the identity and
        /// refreshes the descriptor, which is what switching among Extended
        /// profiles on one slot needs. Two families at one position never
        /// overlap (Pass 2 waits for a retiring pad), and their creation paths
        /// differ, so the family in the key only keeps the derived container
        /// ids apart.</para></summary>
        /// <param name="visualPosition">The controller's position within its
        /// own family's order list, which is the kernel-slot anchor.</param>
        internal static string IdentityKeyFor(int visualPosition, VirtualControllerType type)
            => "padforge:slot"
               + visualPosition.ToString(System.Globalization.CultureInfo.InvariantCulture)
               + ":" + type.ToString();

        /// <summary>The identity key for the pad at <paramref name="padIndex"/>,
        /// resolved through <paramref name="groupOrder"/>, its family's order
        /// list. The pad's index within that list is its visual position.
        ///
        /// <para>A pad the list does not carry has no visual position and so no
        /// anchor. It falls back to a key of its own namespace rather than to
        /// its pad index, because a pad index spent as a position number would
        /// collide with whichever pad actually sits at that position.</para>
        ///
        /// <para>A controller keeps its key while it runs. One that ran when a
        /// slot was moved, deleted or given another type can hold the key of a
        /// position that is another pad's now, and HIDMaestro refuses a key in
        /// use. That pad takes the first position's key that nobody holds. At
        /// the next start of PadForge every pad has its own again.</para>
        /// </summary>
        /// <param name="held">The keys the other pads' controllers have
        /// now.</param>
        internal static string IdentityKeyForPad(int padIndex, VirtualControllerType type,
            IReadOnlyList<int> groupOrder, IReadOnlyCollection<string> held = null)
        {
            string key = "padforge:pad"
                         + padIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)
                         + ":" + type.ToString();
            for (int v = 0; groupOrder != null && v < groupOrder.Count; v++)
                if (groupOrder[v] == padIndex) { key = IdentityKeyFor(v, type); break; }
            for (int v = 0; held != null && held.Contains(key); v++) key = IdentityKeyFor(v, type);
            return key;
        }

        private readonly string _identityKey;

        /// <summary>The key HIDMaestro was given, null for none.</summary>
        internal string IdentityKey => _identityKey;

        /// <summary>The Switch 2 Pro family's row map, null on every other
        /// profile. See <see cref="Switch2ProStateMap"/>.</summary>
        private readonly Switch2ProStateMap _switch2Map;

        public HMaestroVirtualController(HMContext ctx, HMProfile profile, VirtualControllerType type,
            string identityKey = null)
        {
            _ctx = ctx ?? throw new ArgumentNullException(nameof(ctx));
            _profile = profile ?? throw new ArgumentNullException(nameof(profile));
            _type = type;
            _identityKey = string.IsNullOrWhiteSpace(identityKey) ? null : identityKey;
            BuildsItsOwnReports = DeviceBuildsReports(_profile);
            _switch2Map = Switch2ProStateMap.ForProfile(_profile.Id);

            // Resolve the 6-slot canonical axis keys via the profile's
            // AxisMap, which maps wire HMAxis → semantic role string
            // ("leftStickX", "rightStickX", "leftTrigger", etc.). For Sony
            // profiles, AxisMap declares HMAxis.Z → "rightStickX",
            // HMAxis.Rx → "leftTrigger", HMAxis.Ry → "rightTrigger",
            // HMAxis.Rz → "rightStickY" — the inverse of the XInput
            // convention StandardAxes ships (rightStick=Rx/Ry, triggers=
            // Z/Rz). Walking AxisMap directly lands each role on the wire
            // byte the consumer expects.
            //
            // Trusting HMGamepadStateHelpers.StandardAxes for this routing
            // was the bug behind the phantom 50% L2/R2 on every PlayStation
            // virtual output: it routed rightStickX (which idles at center
            // = 0.5) onto HMAxis.Rx — the wire position Sony declares as
            // the L2 trigger — so the OS read byte 4 = 0x80 = 50% trigger
            // pull, which auto-asserts the coupled L2 digital button
            // (DInput button 7), with the same flip on Ry → R2.
            // AxisMap is Dictionary<string, string>: key = hex HID usage
            // code ("0x32" for HMAxis.Z), value = role name ("rightStickX").
            // HMAxis is a ushort enum whose values are full HID usage
            // codes (page << 8 | usage) — HMAxis.Z = 0x0132, HMAxis.Rx =
            // 0x0133, etc. AxisMap stores only the low usage byte, so
            // a 2-digit key must be promoted to page-1 (Generic Desktop)
            // before casting. 4-digit keys carry the page byte already.
            var axisMap = _profile.AxisMap;
            HMAxis ResolveAxisByRole(string role, HMAxis defaultAxis)
            {
                if (axisMap == null) return defaultAxis;
                foreach (var kvp in axisMap)
                {
                    if (!string.Equals(kvp.Value, role, StringComparison.OrdinalIgnoreCase))
                        continue;
                    string keyHex = kvp.Key ?? "";
                    if (keyHex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                        keyHex = keyHex.Substring(2);
                    if (!int.TryParse(keyHex,
                            System.Globalization.NumberStyles.HexNumber,
                            System.Globalization.CultureInfo.InvariantCulture,
                            out int axisCode))
                        continue;
                    if (axisCode <= 0xFF) axisCode |= 0x0100;
                    return (HMAxis)axisCode;
                }
                return defaultAxis;
            }
            // A stick the axis map does not name sits on the profile's own
            // stick axes, as HIDMaestro's HMGamepadStateHelpers.StandardAxes
            // fills them, and only a profile that declares no such stick
            // takes the XInput convention. The plain DualShock 3 (SIXAXIS)
            // declares its right stick on Z and Rz, where the convention put
            // that stick on Rx and Ry. From HIDMaestro 2.4.1 its axis map
            // names Z and Rz for that stick and Rx and Ry for L2 and R2,
            // which its report 0x01 sends at bytes 18 and 19. A stick that is
            // declared with one way, an Xbox 360 wheel's, takes the convention
            // for the other: its report has no such axis, and XInput reads
            // the left stick's Y there.
            var declaredSticks = _profile.Sticks;
            HMAxis StickAxis(int stick, bool y, HMAxis convention)
            {
                if (declaredSticks == null || stick >= declaredSticks.Count) return convention;
                var axis = y ? declaredSticks[stick].YAxis : declaredSticks[stick].XAxis;
                return axis != HMAxis.None ? axis : convention;
            }
            _axLeftStickX  = ResolveAxisByRole("leftStickX",  StickAxis(0, false, HMAxis.X));
            _axLeftStickY  = ResolveAxisByRole("leftStickY",  StickAxis(0, true, HMAxis.Y));
            _axRightStickX = ResolveAxisByRole("rightStickX", StickAxis(1, false, HMAxis.Rx));
            _axRightStickY = ResolveAxisByRole("rightStickY", StickAxis(1, true, HMAxis.Ry));
            _axLeftTrigger  = ResolveAxisByRole("leftTrigger",  HMAxis.Z);
            _axRightTrigger = ResolveAxisByRole("rightTrigger", HMAxis.Rz);
            // A trigger never lands on an axis a stick holds (StandardAxes:
            // "keeps its right stick, and the trigger values go nowhere").
            // A profile whose right stick sits on Z and Rz and whose axis map
            // names no trigger (switch-pro-usb, logitech-f310) would have its
            // triggers write over that stick.
            if (HeldByStick(_axLeftTrigger)) _axLeftTrigger = HMAxis.None;
            if (HeldByStick(_axRightTrigger)) _axRightTrigger = HMAxis.None;

            // Mirror targets: the trigger rows' own wire-field keys, None
            // when they coincide with the canonical position (Sony, where
            // the axisMap already lands the role on the wire field).
            // Ctor-cached layout lists: HMProfile.Sticks/Triggers are
            // computed properties that allocate a fresh List plus record
            // instances per ACCESS (the SDK caches them internally for the
            // same reason, HMController.cs "audit 1n"), and the raw submit
            // path read both per poll tick (~115 KB/s at 1000 Hz in the allocation
            // trace). Layout is immutable per profile.
            // A Sony packer's frame is the 63 data bytes of report 0x01, the
            // form HIDMaestro's SubmitRawReport documents, so it never
            // carries its id. HIDMaestro 2.3.0 made the USB Sony profiles
            // always armed, and its SubmitRawReport heads a frame one byte
            // short of the declared report with the declared id and lays the
            // profile's fixed bytes over it (the DualSense Edge's bytes 49
            // to 52). Sent verbatim instead, the frame went out headed by the
            // left stick's X, and Windows took none of it (PadForge 6.0.0).
            var extSpec = _profile.ExtendedReport;
            _extendedFrameCarriesItsOwnId =
                extSpec != null && extSpec.AlwaysArmed && extSpec.ReportIdByte != 0
                && SonyReportPackers.ForProfile(_profile.Id) == null;

            _rows = HMaestroProfileCatalog.RowsOf(_profile);
            _savedRows = HMaestroProfileCatalog.SavedRowsOf(_profile);

            var profTriggers = _profile.Triggers;
            _axLeftTriggerField  = (profTriggers != null && profTriggers.Count > 0)
                ? profTriggers[0].Axis : HMAxis.None;
            _axRightTriggerField = (profTriggers != null && profTriggers.Count > 1)
                ? profTriggers[1].Axis : HMAxis.None;
            // A mirror lands on no axis that another row moves: a declared
            // stick's, the right stick's at the XInput convention, or either
            // trigger's canonical position. A profile can declare its triggers
            // on Rx and Ry and one stick alone, and Rx and Ry are the right
            // stick to a program that reads XInput. A trigger mirrored there
            // would hold that stick in a corner.
            bool MovedByARow(HMAxis axis)
                => axis == _axLeftTrigger || axis == _axRightTrigger
                   || axis == _axRightStickX || axis == _axRightStickY || HeldByStick(axis);
            if (MovedByARow(_axLeftTriggerField))  _axLeftTriggerField  = HMAxis.None;
            if (MovedByARow(_axRightTriggerField)) _axRightTriggerField = HMAxis.None;

            // Seed the hot-path scratch dict so HM's encoder receives
            // sensible rest values for every declared axis. Sticks center
            // at 0.5, triggers release at 0. Any HMAxis from
            // AvailableAxes that we don't recognize as a stick or trigger
            // defaults to 0.5 (safe stick-like rest) so unhandled extras
            // don't manifest as phantom presses on their wire bytes.
            var availableAxes = _profile.AvailableAxes;
            if (availableAxes != null)
            {
                foreach (var hmAxis in availableAxes)
                {
                    float rest = (hmAxis == _axLeftTrigger || hmAxis == _axRightTrigger
                               || hmAxis == _axLeftTriggerField || hmAxis == _axRightTriggerField) ? 0f : 0.5f;
                    _axesScratch[hmAxis] = rest;
                }
            }
        }

        /// <summary>True for an axis a stick the profile declares holds
        /// (HMProfile.Sticks). A right stick the profile does not declare sits
        /// at the XInput convention's Rx and Ry, which this does not know
        /// of.</summary>
        private bool HeldByStick(HMAxis axis)
        {
            if (axis == HMAxis.None) return false;
            var sticks = _profile.Sticks;
            if (sticks == null) return false;
            for (int i = 0; i < sticks.Count; i++)
                if (sticks[i].XAxis == axis || sticks[i].YAxis == axis) return true;
            return false;
        }

        /// <summary>Set by the test assembly for the life of its process
        /// (PadForge.Tests VirtualControllerOffLimits), never by the app.
        /// HIDMaestro makes device nodes, installs its driver and, for a
        /// composite persona, attaches a USB device through usbip-win2, and
        /// its sweep removes the controllers ended programs left on the PC
        /// (every controller on the PC through 1.x, a running PadForge's
        /// included), and its removal takes it off the PC. A test hands
        /// <see cref="Connect"/> a seam in HIDMaestro's place. While this is
        /// set, a Connect with no seam throws as a create that failed does,
        /// the engine sets up no HIDMaestro context and installs no driver,
        /// and no sweep or removal runs. False in production, where every
        /// path is as it was.</summary>
        internal static bool OffLimitsForTest;

        /// <summary>HIDMaestro's sweep of the virtual controllers that
        /// programs which have ended left on the PC, a crashed PadForge's
        /// among them, its install kept. Since 2.0.0 it leaves every running
        /// program's controllers alone, this one's included
        /// (HMContext.RemoveAllVirtualControllers). The one way the app runs
        /// it. The test host runs none: it made none of them, and the sweep
        /// changes the PC. HMaestroContexts refuses it there too.</summary>
        internal static void SweepVirtualControllers()
        {
            if (OffLimitsForTest) return;
            HMaestroContexts.SweepEndedPrograms();
        }

        /// <summary>HIDMaestro's removal of itself from the PC
        /// (HMUninstall.Run, 2.0.1): every virtual controller, the driver,
        /// its certificate, its registry keys and its files. The one way the
        /// app runs it (Services.HIDMaestroRemoval). The test host runs none
        /// and gets null, here and in HMaestroContexts.</summary>
        internal static HMUninstallReport RemoveHIDMaestro(HMUninstallOptions options)
        {
            if (OffLimitsForTest) return null;
            return HMaestroContexts.Uninstall(options);
        }

        /// <summary>Test seam for the HIDMaestro call that makes the
        /// controller, null in production. The real call creates a device,
        /// and for a composite persona deploys the USB/IP transport and
        /// attaches through it, so a test replaces it to run
        /// <see cref="Connect"/> and <see cref="Disconnect"/> and see what
        /// they record around it.</summary>
        internal Func<HMProfile, string, HMController> CreateControllerSeam;

        /// <summary>Test seam for the force driver keys, null in production,
        /// where they are the user's own (<see cref="ForceDriverKeys.Current"/>).
        /// The test host writes none.</summary>
        internal ForceDriverKeys ForceDriversSeam;

        private ForceDriverKeys ForceDrivers => ForceDriversSeam ?? (OffLimitsForTest ? null : ForceDriverKeys.Current);

        /// <summary>Test seam run once HIDMaestro has made the controller and
        /// before the rest of <see cref="Connect"/>, null in production. A
        /// test throws from it to fail Connect at the point where the device
        /// already exists.</summary>
        internal Action ControllerMadeSeam;

        /// <summary>Test seam for the dispose a failed <see cref="Connect"/>
        /// makes of the controller HIDMaestro handed it, null in production.
        /// A test has no SDK controller to watch
        /// (<see cref="CreateControllerSeam"/> hands back none), so it counts
        /// the disposes here.</summary>
        internal Action<HMController> DisposeControllerSeam;

        /// <summary>Test seam for where the frames go once connected, null in
        /// production, where they go to the SDK controller. A test has no SDK
        /// controller (<see cref="CreateControllerSeam"/> hands back none),
        /// so it records the frames here.</summary>
        internal Func<IHMaestroSubmitTarget> SubmitTargetSeam;

        /// <summary>Test seam for the made controller's
        /// HMController.DeliversEveryReport, null in production. A test has
        /// no SDK controller to ask (<see cref="CreateControllerSeam"/> hands
        /// back none).</summary>
        internal Func<bool> DeliversEveryReportSeam;

        /// <summary>True once HIDMaestro refused a frame of this controller
        /// (<see cref="HMaestroRefusalLatch"/>): nothing more is sent to it
        /// until it is made again.</summary>
        internal bool SubmitsRefused => _latch?.Refused ?? false;

        public void Connect()
        {
            if (IsConnected) return;
            // A composite persona rides the real USB stack under its model's
            // own ids: its USB device's, and the product id its HID device
            // reports where Windows' own driver makes that device under
            // another (HidProductId). Step 1 knows one by HIDMaestro's serial
            // on its USB device, and one with a captured serial from its ids
            // alone, only while this process makes one
            // (InputManager.ChecksUsbipAncestry). Recorded before the device
            // exists, and retired if it never does.
            bool persona = _profile.RequiresUsbipBackend;
            if (persona) InputManager.NotePersonaLive(this, _profile.VendorId, _profile.ProductId, _profile.HidProductId);
            // A maker's force feedback driver goes by the same ids and would
            // take the game's forces from this controller.
            if (DescriptorHasPidFfbBlock(_profile.DescriptorHex))
                ForceDrivers?.Hold(this, _profile.VendorId, _profile.HidProductId);
            // The key makes the pad's paths durable across lives (HM#60);
            // a null key falls back to HIDMaestro's controller index.
            try
            {
                var seam = CreateControllerSeam;
                if (seam == null && OffLimitsForTest)
                    throw new InvalidOperationException("The test host creates no virtual controller device.");
                _controller = seam != null
                    ? seam(_profile, _identityKey)
                    : _ctx.CreateController(_profile, _identityKey);
                _batteryGiven = false;
            }
            catch
            {
                if (persona) InputManager.NotePersonaRetired(this);
                ForceDrivers?.Drop(this);
                throw;
            }

            // HIDMaestro has made the controller, and its device with it. A
            // throw from here on takes both down again on the way out. The
            // caller's Dispose cannot: it calls Disconnect, which returns at
            // once for a controller that never connected, so the SDK
            // controller was never disposed and its device stayed.
            try { FinishConnect(); }
            catch
            {
                ReleaseFailedConnect(persona);
                throw;
            }

            IsConnected = true;
        }

        /// <summary>Takes down what a <see cref="Connect"/> that threw after
        /// HIDMaestro made the controller left behind: the SDK controller,
        /// whose device stays for as long as it lives, the decoder built on
        /// it, and the persona's place in Step 1's scope, retired after the
        /// dispose as <see cref="Disconnect"/> retires it. A failure of the
        /// dispose itself is dropped, so the caller sees the throw that
        /// failed the Connect.</summary>
        private void ReleaseFailedConnect(bool persona)
        {
            var controller = _controller;
            _controller = null;
            _target = null;
            _latch = null;
            _lane?.Dispose();
            _lane = null;
            _ffbDecoder = null;
            try
            {
                var seam = DisposeControllerSeam;
                if (seam != null) seam(controller);
                else controller?.Dispose();
            }
            catch { /* the Connect's own failure is the one to report */ }
            if (persona) InputManager.NotePersonaRetired(this);
            ForceDrivers?.Drop(this);
        }

        /// <summary>The rest of <see cref="Connect"/>, once HIDMaestro has
        /// made the controller.</summary>
        private void FinishConnect()
        {
            ControllerMadeSeam?.Invoke();

            var target = SubmitTargetSeam?.Invoke()
                ?? (_controller != null ? new HMControllerSubmitTarget(_controller) : null);
            // A submit that can wait inside HIDMaestro goes out on a lane of
            // its own, off the poll thread (HMaestroSubmitLane): a profile
            // with a protocol host, and a controller HIDMaestro delivers
            // every report of, which waits for the driver to deliver the
            // frame before (HMController.DeliversEveryReport). That is a
            // keyboard, mouse or digitizer profile, and an "other" one
            // whose descriptor has such a collection, which the Extended
            // pickers offer (ControllerProfile.DeliversEveryReport). HIDMaestro
            // sends that controller every report in order, so its lane keeps
            // every frame in order too, and on a descriptor with relative
            // input, where each report is a movement, it keeps every state as
            // well. The protocol hosts' lanes keep the newest.
            bool delivers = DeliversEveryReportSeam?.Invoke() ?? _controller?.DeliversEveryReport ?? false;
            if (target != null && (HMaestroSubmitLane.SubmitCanWait(_profile) || delivers))
                target = _lane = new HMaestroSubmitLane(target, _profile.Id, ordered: delivers,
                    mergeStates: !HMaestroProfileCatalog.DeclaresRelativeInput(_profile));
            // Outside the lane, so a refusal the lane's thread met and the
            // next hand-over threw stops the submits as one on this thread does.
            if (target != null) target = _latch = new HMaestroRefusalLatch(target, _profile.Id);
            _target = target;

            // Fresh HMController = fresh shared section. Reset the idle-dedup
            // memory so the first frame always submits instead of waiting out
            // a keepalive window against the previous controller's state.
            _hasSubmitted = false;

            // HIDMaestro answers for the pool, the effects' numbers and the
            // state from the moment the controller exists. The decoder reads
            // what the game sends.
            //
            // Gate on the descriptor carrying the PID FFB block, not on VID.
            // The synthetic Custom profile (0xBEEF) ships with FFB built in,
            // but Extended slots that customize a non-Custom catalog profile
            // also rebuild the descriptor with AddPidFfbBlock when the user
            // ticks the FFB checkbox. Those keep the catalog VID/PID (so
            // games still recognize the original device's signature) but
            // need the same decoder. Inspecting the descriptor catches both
            // cases without coupling to VID.
            string descriptorHex = _profile.DescriptorHex;
            if (DescriptorHasPidFfbBlock(descriptorHex))
                _ffbDecoder = new HMaestroFfbDecoder(_controller, descriptorHex);
        }

        /// <summary>Set under <c>_dispatcherLock</c> the moment teardown
        /// begins, so a concurrent attach sees the retirement before this
        /// controller's own dispose has finished. IsConnected cannot carry
        /// that, because Disconnect early-outs on it and Dispose calls
        /// Disconnect again after the destroy pass has.</summary>
        private volatile bool _retiring;

        /// <summary>Stamped by every Deck haptic command, under
        /// <see cref="_deckLock"/>. A queued stop carries the value it was
        /// armed with and gives way to any later command, which a compare on
        /// the motor value alone could not do: two pulses of equal strength
        /// and different lengths are indistinguishable by magnitude.</summary>
        private long _feedbackGeneration;

        /// <summary>Holds a Deck command and the stop of an older one apart:
        /// the stop's check and what it writes are one step.</summary>
        private readonly object _deckLock = new();

        /// <summary>The rumble the game set last (0xEB), under
        /// <see cref="_deckLock"/>. It runs until the next one, so a haptic
        /// plays over it and gives the motors back to it.</summary>
        private ushort _deckRumbleLeft, _deckRumbleRight;

        public void Disconnect()
        {
            if (!IsConnected) return;

            // Tear the DS5 pass-through dispatcher down BEFORE disposing
            // _controller — once _controller.Dispose() runs, OutputReceived
            // fires its final close events; we want the dispatcher's
            // channel writer rejecting further enqueues by then.
            try
            {
                _ds5Dispatcher?.Dispose();
            }
            catch { /* best-effort teardown */ }
            finally
            {
                _ds5Dispatcher = null;
            }

            // User-effects dispatcher unsubscribes its PropertyChanged
            // handler on Dispose; safe to call regardless of whether one
            // was ever attached. Under _dispatcherLock so a concurrent
            // AttachDeviceConfig (UI thread, from the DevicesUpdated
            // handler) cannot slip between this dispose and the null, nor
            // construct a replacement after teardown: this runs on the poll
            // thread's destroy pass, and the two never synchronized.
            lock (_dispatcherLock)
            {
                // Publish the retirement BEFORE releasing the gate. Clearing
                // the field first and flipping the flag afterwards left an
                // attach window as wide as the controller dispose, which is
                // seconds on an xinputhid profile. A caller arriving in it
                // saw connected plus null and constructed a replacement that
                // registers itself in the static instance map and subscribes
                // to the config, outliving this controller as exactly the
                // zombie writer this lock was added to prevent.
                _retiring = true;
                // The slot's controllers keep no light of a game whose
                // controller is gone (#629). The lane has stopped above. A
                // reorder may have given the slot to another controller
                // meanwhile, whose game's lights stay.
                try { _userEffectsDispatcher?.HandBackGameLights(_gameLightbar); }
                catch { /* best-effort teardown */ }
                try
                {
                    _userEffectsDispatcher?.Dispose();
                }
                catch { /* best-effort teardown */ }
                finally
                {
                    _userEffectsDispatcher = null;
                }
            }

            // The slot no longer shows this controller's game color (#494),
            // whichever pad it last fed: a teardown can run after the
            // feedback detach parked the index.
            Peripherals.GameLightbarCapture.WithdrawEverywhere(_gameLightbar);

            // The lane stops before the controller goes. A frame in flight
            // holds the controller's submit lock, which its dispose takes.
            _target = null;
            _latch = null;
            _lane?.Dispose();
            _lane = null;
            _controller?.Dispose();
            _controller = null;
            IsConnected = false;
            // The persona's device leaves the tree from here on.
            if (_profile.RequiresUsbipBackend) InputManager.NotePersonaRetired(this);
            ForceDrivers?.Drop(this);
        }

        /// <summary>Registers a new controller's effects without starting output.</summary>
        internal UserEffectsDispatcher PrepareDeviceEffectsForPublication(PadForge.ViewModels.DeviceSlotConfig config)
        {
            // The slot's game color comes from the controller that won it
            // (#494), never from a spare that loses and is torn down. Only a
            // Sony profile decodes a lightbar.
            if (_profile.VendorId == SonyVid && FeedbackPadIndex >= 0)
                Peripherals.GameLightbarCapture.Publish(FeedbackPadIndex, _gameLightbar);
            if (config == null) return null;
            lock (_dispatcherLock)
            {
                if (!IsConnected) return null;
                // A new controller reaches this only after winning its slot.
                // Timer startup and physical output follow outside the lifecycle lock.
                return _userEffectsDispatcher ??= new UserEffectsDispatcher(FeedbackPadIndex, config, startTimer: false);
            }
        }

        /// <summary>Attaches a per-slot
        /// <see cref="DeviceSlotConfig"/> so user-configured trigger
        /// / lightbar / audio effects synthesize and forward to the
        /// assigned physical DualSense via SDL_SendGamepadEffect.
        /// Initial registration belongs to Step 5's winning publication.
        /// This method rebinds a live slot after device or configuration changes.
        /// The dispatcher resolves no targets when no supported physical pad is mapped. Decoupling the gate
        /// from the virtual's identity lets Feature B work when the
        /// user has a DS4 virtual + physical DS5 assignment, or any
        /// other mismatch where they still want to drive the assigned
        /// physical DS5's lightbar / triggers / audio. Idempotent —
        /// re-attach replaces the existing dispatcher's binding.</summary>
        public void AttachDeviceConfig(PadForge.ViewModels.DeviceSlotConfig config)
        {
            if (config == null) return;

            // Locked, and gated on IsConnected, against Disconnect's teardown
            // on the poll thread. Two failures without it: the null-test and
            // the use below were separate reads of the field, so a teardown
            // between them threw; and an attach arriving after teardown saw
            // null and CONSTRUCTED a fresh dispatcher, which registers itself
            // in the static _instances map and subscribes to the config, so it
            // outlived the disposed VC as a zombie HID writer that no later
            // cleanup pass revisits.
            lock (_dispatcherLock)
            {
                if (!IsConnected || _retiring) return;

                var d = _userEffectsDispatcher;
                if (d == null)
                {
                    d = new UserEffectsDispatcher(FeedbackPadIndex, config);
                    _userEffectsDispatcher = d;
                    d.ApplyOnce();
                }
                else
                {
                    d.Rebind(config);
                }
            }
        }

        /// <summary>Moves this controller alone to another pad
        /// (<see cref="RetargetToPads"/>).</summary>
        internal void RetargetToPad(int newPadIndex, PadForge.ViewModels.DeviceSlotConfig config)
            => RetargetToPads(new[] { (this, newPadIndex, config) });

        /// <summary>Re-points the controllers of a slot reorder at their new
        /// pads, each with the configuration of the pad it goes to.
        ///
        /// <para>A slot reorder REUSES a kernel VC at a new pad index (pad
        /// index is data identity, visual position is the kernel-slot anchor),
        /// and moving the pointer plus <see cref="FeedbackPadIndex"/> is not
        /// enough: both dispatchers capture their pad index in a readonly
        /// field at construction and resolve their physical target devices
        /// from it (<c>us.MapTo != _padIndex</c>). Left alone they keep
        /// writing lightbar / triggers / rumble to the OLD pad's controllers.
        /// Worse, the DevicesUpdated handler re-binds their CONFIG by the new
        /// index, so they end up running the new pad's settings against the
        /// old pad's hardware. The fields are readonly by design (they are
        /// read from a timer thread), so both are rebuilt.</para>
        ///
        /// <para>The controllers go step by step together, because their games
        /// keep writing meanwhile. What each game set and the pad its reports
        /// enter move first, and every old lane stops, before the first new
        /// dispatcher writes. With one controller after the other, a report of
        /// the second one's game would enter the slot that the first has just
        /// taken, and its rumble would stay on that slot's pads with no game
        /// to stop it.</para>
        ///
        /// <para>A new dispatcher takes over its pad's registry entry when it
        /// is made, and a disposing one removes only an entry that is still
        /// its own. So the old ones go after the new ones are there, and no
        /// pad with a controller is without one in between.</para></summary>
        internal static void RetargetToPads(
            IReadOnlyList<(HMaestroVirtualController Controller, int Pad, PadForge.ViewModels.DeviceSlotConfig Config)> moves)
        {
            var games = new UserEffectsDispatcher.GameMove[moves.Count];
            for (int i = 0; i < moves.Count; i++)
            {
                var vc = moves[i].Controller;
                lock (vc._dispatcherLock)
                    games[i] = new(vc._userEffectsDispatcher, vc._profile.VendorId == SonyVid ? vc._gameLightbar : null,
                        vc.FeedbackPadIndex, moves[i].Pad);
            }
            UserEffectsDispatcher.MoveGameRecords(games);
            foreach (var (vc, pad, _) in moves) vc.FeedbackPadIndex = pad;

            // DS5 pass-through: rebuild against the new pads. Recreated here
            // rather than deferred, because RegisterFeedbackCallback (its only
            // other creator) runs solely from VC construction, so a reset alone
            // would leave pass-through dead until the slot was torn down.
            for (int i = 0; i < moves.Count; i++)
                moves[i].Controller.StopLightLane(Array.Exists(games, game => game.To == games[i].From));
            foreach (var (vc, pad, _) in moves)
            {
                if (!vc.IsDualSenseVirtual) continue;
                DualSensePassthroughDispatcher lane = null;
                if (vc._controller != null && vc.IsConnected)
                {
                    // A trigger effect that is still fresh goes along: the
                    // first pass below puts it on the new pads. A game that
                    // never writes again leaves it there, so the lane ends it
                    // although it has forwarded nothing.
                    lane = new DualSensePassthroughDispatcher(pad, UserEffectsDispatcher.MirroredTriggersAt(pad));
                    lane.Start();
                }
                vc._ds5Dispatcher = lane;
            }

            // User effects: every new dispatcher is there before the first of
            // them runs a pass.
            var old = new UserEffectsDispatcher[moves.Count];
            var next = new UserEffectsDispatcher[moves.Count];
            for (int i = 0; i < moves.Count; i++)
            {
                var (vc, pad, config) = moves[i];
                lock (vc._dispatcherLock)
                {
                    old[i] = vc._userEffectsDispatcher;
                    if (config != null && vc.IsConnected && !vc._retiring)
                        next[i] = new UserEffectsDispatcher(pad, config, startTimer: false, ownsRecord: true);
                    vc._userEffectsDispatcher = next[i];
                }
            }
            foreach (var dispatcher in old)
            {
                try { dispatcher?.Dispose(); }
                catch { /* best-effort teardown */ }
            }
            foreach (var dispatcher in next)
            {
                // A pass that fails takes no other controller's with it.
                try { dispatcher?.StartDeferredEffects(); }
                catch { /* the next pass brings the pad's lights */ }
            }
        }

        /// <summary>Stops the pass-through lane for a reorder. The controller
        /// keeps the stopped lane until its next one is there: it drops what
        /// it is given, and the game's reports still enter the record of their
        /// slot, which only a controller with a lane keeps.</summary>
        /// <param name="padTaken">Whether another controller takes the pad the
        /// lane writes to. Its game drives that pad next, so the lane must not
        /// write its shutdown release there (the old slot's identity color,
        /// zeroed triggers). A pad nobody takes gets the release.</param>
        internal void StopLightLane(bool padTaken)
        {
            var lane = _ds5Dispatcher;
            if (lane == null) return;
            if (padTaken) lane.SkipShutdownRelease();
            try { lane.Dispose(); }
            catch { /* best-effort teardown */ }
        }

        /// <summary>Triggers a fresh apply pass on the user-effects
        /// dispatcher. Called by InputService on every
        /// <see cref="InputManager.DevicesUpdated"/> tick so a freshly-
        /// reconnected DualSense gets its configured lightbar / trigger
        /// / audio state re-pushed without waiting for the user to
        /// touch a slider. No-op when no dispatcher is attached.</summary>
        public void ReApplyUserEffects()
        {
            // Under the same gate as the attach. Reading the field bare could
            // not throw, but it could drive physical output through a
            // dispatcher teardown had disposed microseconds earlier.
            lock (_dispatcherLock)
            {
                if (!IsConnected || _retiring) return;
                _userEffectsDispatcher?.ApplyOnce();
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Disconnect();
        }

        /// <summary>Submits a packer-built native input frame: Sony USB
        /// Report 0x01 (touchpad, gyro, accel and battery that
        /// HMGamepadState does not model) or a Valve persona frame. Step 5
        /// skips SubmitGamepadState on those slots, so this is their only
        /// submit. A profile whose frames carry their own report id goes
        /// through SubmitRawExtendedReport, the rest through
        /// HMController.SubmitRawReport. A Sony packer's frame is data
        /// bytes only, so it takes the second.</summary>
        public void SubmitRawReport(ReadOnlySpan<byte> report)
        {
            if (_target == null) return;
            // Every per-tick Submit path ticks FFB (see TickFfb doc). This
            // is the ONLY submit on USB Sony slots now that Step 5 skips
            // the redundant extended leg when a packer exists. A pass
            // RawReportDue holds back ticks it there.
            TickFfb();

            // A profile that declares its own input report id and is always
            // armed is never in legacy mode, so a frame built with that id
            // must go out verbatim. A Sony packer's frame is data only and
            // takes SubmitRawReport, which puts the id back (see where
            // _extendedFrameCarriesItsOwnId is set). HM v1.7.1
            // (HIDMaestro#58) infers the form from LENGTH on
            // SubmitRawReport, a frame the size of the declared report
            // passing through untouched and one byte shorter taking the
            // prepend. Say it outright instead. The inference is
            // correct today and would flip silently the day a packer size or
            // a declared size moved by one, and on the 2026 Steam Controller
            // the prepend branch means the descriptor's FIRST report, which
            // is that pad's lizard-mode mouse: every frame became cursor
            // motion. PackerFramesCarryTheirOwnReportId pins the pairing for
            // the Valve packers, and SonyRawFrameWireTests for the Sony ones.
            if (_extendedFrameCarriesItsOwnId)
                _target.SubmitRawExtendedReport(report);
            else
                _target.SubmitRawReport(report);
        }

        // The gate of the frames this controller sends on every pass, and
        // what the last one it let out said. A controller sends on one
        // lane, so the three lanes share the gate: a packed report, the
        // extended PlayStation state, or a raw frame with motion.
        private readonly EveryPassFrameGate _everyPassGate = new();
        private byte[] _gatedReport = Array.Empty<byte>();
        private int _gatedReportLength = -1;
        private Gamepad _gatedGp;
        private TouchpadState _gatedTouch;
        private MotionSnapshot _gatedMotion;
        private byte _gatedBatteryPercent;
        private bool _gatedBatteryCharging;
        private PadForge.Engine.Common.ButtonPressureState _gatedPressure;

        /// <summary>Whether a packer-built frame goes out on this pass,
        /// asked while <see cref="EveryPassFrameGate.Engaged"/>.
        /// <paramref name="content"/> is the frame packed with its counter
        /// and clocks at zero: what it says. A pass held back still ticks
        /// force feedback, as <see cref="SubmitRawReport"/> does on a pass
        /// that sends.</summary>
        internal bool RawReportDue(ReadOnlySpan<byte> content)
        {
            if (_target == null) return false;
            bool changed = content.Length != _gatedReportLength
                || !content.SequenceEqual(new ReadOnlySpan<byte>(_gatedReport, 0, _gatedReportLength));
            if (!_everyPassGate.Due(changed, System.Diagnostics.Stopwatch.GetTimestamp()))
            {
                TickFfb();
                return false;
            }
            if (changed)
            {
                if (_gatedReport.Length < content.Length) _gatedReport = new byte[content.Length];
                content.CopyTo(_gatedReport);
                _gatedReportLength = content.Length;
            }
            return true;
        }

        /// <summary>True when this profile declares a non-zero input report
        /// id and is always armed, which is HIDMaestro's definition of a
        /// frame that already carries its own id, and no Sony packer builds
        /// its frames: those are data bytes only.</summary>
        private readonly bool _extendedFrameCarriesItsOwnId;

        /// <summary>Whether <see cref="SubmitRawReport"/> takes this profile's
        /// frame with its report ID (<see cref="_extendedFrameCarriesItsOwnId"/>)
        /// or data-only, the ID put back by the driver. A packer that builds its
        /// frame with the ID at byte 0, as the SInput packer does (#584), drops
        /// that byte for the second kind.</summary>
        internal bool RawFramesCarryReportId => _extendedFrameCarriesItsOwnId;

        /// <summary>Re-evaluates PID effect state on the engine clock. The
        /// HM packet callback applies the decoder only when the game sends a
        /// report, but effect durations expire on the DEVICE clock — without
        /// this per-tick pass, the last computed vibration latches on the
        /// physical pad as soon as a game goes quiet. Called from every
        /// per-tick Submit path; no-op for non-PID profiles.</summary>
        public void TickFfb()
        {
            // With no motors Apply does nothing, and the pack write below
            // would publish a stale computed pair again.
            var motors = _motors;
            if (_ffbDecoder == null || motors == null) return;
            _ffbDecoder.ApplyIfDue(motors);

            // Inbound pack (#236, owner directive: EVERY feedback source we
            // support is an LFE source): the PID / vendor FFB lane feeds
            // the bass shakers exactly like the Xbox and Sony motor lanes.
            // The pair comes from the decoder's own game-authored compute
            // (effect set x gains, durations expiring per tick), never
            // from the shared Vibration array, so test rumble and macro
            // rumble stay out by the same provenance rule. A sim-racing
            // wheel slot is the audience that filed #234; constant-force
            // steering load and periodic road texture both land here.
            var (ffbLeft, ffbRight) = _ffbDecoder.LastComputedMotors;
            System.Threading.Volatile.Write(ref _inboundRumblePack,
                Engine.Common.LfeOutputState.Pack(ffbLeft, ffbRight, 0, 0));
        }

        public void SubmitGamepadState(Gamepad gp)
        {
            if (_target == null) return;
            TickFfb();

            // Idle dedup with a 16 ms keepalive. An unchanged state means an
            // identical frame: the driver reads a seqlocked LATCH (shared
            // section, HMController class doc: "no internal pumping thread;
            // the consumer drives the cadence"), so skipping an identical
            // write changes nothing for state-latching consumers. A change
            // submits the same tick it happens, so latency is untouched. An
            // unchanged frame goes out again every 16 ms (the field note says
            // what that resend does at HIDMaestro 2.4.0), so Raw Input
            // readers see idle reports at about 62 Hz.
            long nowTick = Environment.TickCount64;
            if (SkipsUnchangedFrame(_hasSubmitted, nowTick - _lastSubmitTick, s_xboxKeepalive,
                    in gp, in _lastSubmittedGp))
            {
                return;
            }
            _lastSubmittedGp = gp;
            _lastSubmitTick = nowTick;
            _hasSubmitted = true;

            // HM v1.3.9: HMGamepadState.Axes is a Dictionary<HMAxis, float>
            // keyed by HID usage; named LeftStickX / LeftStickY / RightStickX /
            // RightStickY / LeftTrigger / RightTrigger slots are gone. All
            // values normalize to [0, 1] uniformly:
            //   sticks: 0.5 = center, 0.0 = leftmost / topmost, 1.0 = rightmost / bottommost
            //   triggers: 0.0 = released, 1.0 = fully pressed
            //
            // PadForge's source convention here is XInput (signed -32768..+32767
            // for sticks, ushort 0..65535 for triggers, Y+ = stick up).
            //   * Stick X: shift signed range to unsigned [0..1] —
            //       (v + 32768) / 65535
            //   * Stick Y: Y+ = up in XInput, Y+ = down in HID convention
            //     (which is what HM's encoder writes to the wire), so flip:
            //       (32768 - v) / 65535
            //     ThumbLY=+32767 (XInput up)   -> 0.0 (HM up)
            //     ThumbLY=-32768 (XInput down) -> 1.0 (HM down)
            //     ThumbLY=0      (centered)    -> 0.5
            //   * Trigger: already unsigned, just divide.
            //
            // Hot-path: overwrite the 6 standard slots in the pre-seeded
            // _axesScratch (constructor seeded it with the profile's full
            // axis set at rest values). DO NOT Clear() the dict — any
            // extra-axis entries seeded by the constructor must persist
            // or HM's encoder would default those bytes to logical mid.
            if (_axLeftStickX  != HMAxis.None) _axesScratch[_axLeftStickX]  = (gp.ThumbLX  + 32768f) / 65535f;
            if (_axLeftStickY  != HMAxis.None) _axesScratch[_axLeftStickY]  = (32768f - gp.ThumbLY)  / 65535f;
            if (_axRightStickX != HMAxis.None) _axesScratch[_axRightStickX] = (gp.ThumbRX  + 32768f) / 65535f;
            if (_axRightStickY != HMAxis.None) _axesScratch[_axRightStickY] = (32768f - gp.ThumbRY)  / 65535f;
            if (_axLeftTrigger  != HMAxis.None) _axesScratch[_axLeftTrigger]  = gp.LeftTrigger  / 65535f;
            if (_axRightTrigger != HMAxis.None) _axesScratch[_axRightTrigger] = gp.RightTrigger / 65535f;
            if (_axLeftTriggerField  != HMAxis.None) _axesScratch[_axLeftTriggerField]  = gp.LeftTrigger  / 65535f;
            if (_axRightTriggerField != HMAxis.None) _axesScratch[_axRightTriggerField] = gp.RightTrigger / 65535f;

            var state = new HMGamepadState
            {
                Axes = _axesScratch,
                Buttons = MapButtons(gp),
                Hat = MapHat(gp.Buttons),
            };

            _target.SubmitState(state);
        }

        // Sony int16 sensor scaling — must stay identical to
        // SonyReportPackers.ScaleGyro / ScaleAccel: BT virtuals produce
        // the same byte values the USB SubmitRawReport path produces,
        // just at the Report 0x31 vendor-blob positions. The scales are
        // the inverse of SDL3's no-hardware-calibration HIDAPI decode
        // (deg/s = raw * 64 / 1024; g = raw / 8192).
        private const float GyroScale  = 1024f / 64f; // = 16
        private const float AccelScale = 8192f;

        // Counters for the touchpad packet sequence + finger tracking IDs.
        // PadForge's TouchpadState carries down/up bools per finger but no
        // tracking ID; we synthesize one that increments on each new touch
        // so consumers see a stable ID while a finger is held and a fresh
        // one on each new press.
        private byte _touchpadPacketCounter;
        private byte _touchpadFinger0Id;
        private byte _touchpadFinger1Id;
        private bool _touchpadFinger0PrevDown;
        private bool _touchpadFinger1PrevDown;

        // Whether a state has carried the battery since the controller was
        // made (BatteryLevelOf).
        private bool _batteryGiven;

        /// <summary>The battery level of the next state, 0 to 10. HIDMaestro
        /// shows a full battery until a state carries a value, and a level of
        /// 0 with neither flag is none (HMGamepadState.BatteryLevel). A pad
        /// that is almost empty has just that, so the first state says 1 for
        /// it, and every one after it goes out as it is.</summary>
        internal byte BatteryLevelOf(byte percent, bool charging)
        {
            byte level = (byte)Math.Min(percent / 10, 10);
            if (level == 0 && !charging && !_batteryGiven) level = 1;
            _batteryGiven = true;
            return level;
        }

        /// <summary>HM v1.3.5+ overload that submits gamepad state PLUS
        /// touchpad / IMU / battery / mic-mute / headphone data via the
        /// extended <c>HMGamepadState</c> fields. Sony BT virtuals (Report
        /// 0x31 vendor-blob) light up touchpad / gyro / accel / battery on
        /// the consumer side from this path; SubmitRawReport (called
        /// separately for USB profiles) covers the same surface for the
        /// USB Report 0x01 layout. Pass through whatever the assigned
        /// physical pad reported via SDL. For non-Sony or sensor-less
        /// physicals, supply zeros / Has=false and the encoder writes
        /// zeros to those positions. The slot's button pressure (discussion
        /// #476) rides along too, which only the two DualShock 3 presets'
        /// reports carry, and <see cref="PressureOnTheWire"/>
        /// sends each button's pressure only while the frame presses
        /// it.</summary>
        public void SubmitGamepadState(
            Gamepad gp,
            in TouchpadState tp,
            in MotionSnapshot motion,
            byte batteryPercent,
            bool batteryCharging,
            in PadForge.Engine.Common.ButtonPressureState pressure)
        {
            if (_target == null) return;
            TickFfb();

            // The frame carries the sensor's clock, so it goes out on every
            // pass and is spaced above 1000 passes a second
            // (EveryPassFrameGate). A pass held back has the fingers the last
            // frame had, so the tracking IDs below miss no edge.
            if (EveryPassFrameGate.Engaged)
            {
                bool changed = !FrameContent.Same(in gp, in _gatedGp)
                    || !FrameContent.Same(in tp, in _gatedTouch)
                    || !FrameContent.Same(in motion, in _gatedMotion)
                    || batteryPercent != _gatedBatteryPercent
                    || batteryCharging != _gatedBatteryCharging
                    || !FrameContent.Same(in pressure, in _gatedPressure);
                if (!_everyPassGate.Due(changed, System.Diagnostics.Stopwatch.GetTimestamp())) return;
                if (changed)
                {
                    _gatedGp = gp;
                    _gatedTouch = tp;
                    _gatedMotion = motion;
                    _gatedBatteryPercent = batteryPercent;
                    _gatedBatteryCharging = batteryCharging;
                    _gatedPressure = pressure;
                }
            }

            // Tracking-ID synthesis. Bump each finger's ID on rising edge of
            // its down state; keep stable while held; ID stays at last value
            // (with active bit cleared via TouchpadFingerNActive=false) on
            // release so the consumer sees a clean lift then a new press
            // gets a new ID next time.
            if (tp.Down0 && !_touchpadFinger0PrevDown) _touchpadFinger0Id++;
            if (tp.Down1 && !_touchpadFinger1PrevDown) _touchpadFinger1Id++;
            _touchpadFinger0PrevDown = tp.Down0;
            _touchpadFinger1PrevDown = tp.Down1;
            if (tp.PacketCounter != _touchpadPacketCounter) _touchpadPacketCounter = tp.PacketCounter;

            byte battery10 = BatteryLevelOf(batteryPercent, batteryCharging);
            bool batteryFull = batteryPercent >= 100;

            // Same axis-dict population as the basic SubmitGamepadState
            // overload — see the explanatory comment block there for the
            // XInput → HM v1.3.9 [0..1] conversion rules. DO NOT Clear()
            // — _axesScratch was pre-seeded at construction with the
            // profile's full axis set at rest values so extra-axis entries
            // survive frame to frame.
            if (_axLeftStickX  != HMAxis.None) _axesScratch[_axLeftStickX]  = (gp.ThumbLX  + 32768f) / 65535f;
            if (_axLeftStickY  != HMAxis.None) _axesScratch[_axLeftStickY]  = (32768f - gp.ThumbLY)  / 65535f;
            if (_axRightStickX != HMAxis.None) _axesScratch[_axRightStickX] = (gp.ThumbRX  + 32768f) / 65535f;
            if (_axRightStickY != HMAxis.None) _axesScratch[_axRightStickY] = (32768f - gp.ThumbRY)  / 65535f;
            if (_axLeftTrigger  != HMAxis.None) _axesScratch[_axLeftTrigger]  = gp.LeftTrigger  / 65535f;
            if (_axRightTrigger != HMAxis.None) _axesScratch[_axRightTrigger] = gp.RightTrigger / 65535f;
            if (_axLeftTriggerField  != HMAxis.None) _axesScratch[_axLeftTriggerField]  = gp.LeftTrigger  / 65535f;
            if (_axRightTriggerField != HMAxis.None) _axesScratch[_axRightTriggerField] = gp.RightTrigger / 65535f;

            var state = new HMGamepadState
            {
                Axes = _axesScratch,
                Buttons = MapButtons(gp),
                Hat = MapHat(gp.Buttons),

                TouchpadFinger0Active = tp.Down0,
                TouchpadFinger0X = (ushort)Math.Clamp((int)Math.Round(tp.X0 * 1919f), 0, 1919),
                TouchpadFinger0Y = (ushort)Math.Clamp((int)Math.Round(tp.Y0 * 1079f), 0, 1079),
                TouchpadFinger0Id = (byte)(_touchpadFinger0Id & 0x7F),
                TouchpadFinger1Active = tp.Down1,
                TouchpadFinger1X = (ushort)Math.Clamp((int)Math.Round(tp.X1 * 1919f), 0, 1919),
                TouchpadFinger1Y = (ushort)Math.Clamp((int)Math.Round(tp.Y1 * 1079f), 0, 1079),
                TouchpadFinger1Id = (byte)(_touchpadFinger1Id & 0x7F),
                TouchpadPacketCounter = _touchpadPacketCounter,

                GyroPitch = motion.HasMotion ? (short)Math.Clamp((int)Math.Round(motion.GyroPitch * GyroScale), short.MinValue, short.MaxValue) : (short)0,
                GyroYaw   = motion.HasMotion ? (short)Math.Clamp((int)Math.Round(motion.GyroYaw   * GyroScale), short.MinValue, short.MaxValue) : (short)0,
                GyroRoll  = motion.HasMotion ? (short)Math.Clamp((int)Math.Round(motion.GyroRoll  * GyroScale), short.MinValue, short.MaxValue) : (short)0,
                AccelX    = motion.HasMotion ? (short)Math.Clamp((int)Math.Round(motion.AccelX    * AccelScale), short.MinValue, short.MaxValue) : (short)0,
                AccelY    = motion.HasMotion ? (short)Math.Clamp((int)Math.Round(motion.AccelY    * AccelScale), short.MinValue, short.MaxValue) : (short)0,
                AccelZ    = motion.HasMotion ? (short)Math.Clamp((int)Math.Round(motion.AccelZ    * AccelScale), short.MinValue, short.MaxValue) : (short)0,
                // The DualSense 0x31 sensor-timestamp field is in 0.33 µs
                // ticks; convert from microseconds by × 3.
                SensorTimestamp = (uint)((motion.TimestampUs * 3L) & 0xFFFFFFFF),

                BatteryLevel    = battery10,
                BatteryCharging = batteryCharging,
                BatteryFull     = batteryFull,

                // Not currently sourced from PadForge's input pipeline — SDL3
                // doesn't surface DS5's MIC_MUTE state or the headphones-
                // connected bit through the gamepad API. Leave at default
                // (false) until we add a side-channel read; HM's encoder
                // writes zero to the corresponding bits.
                MicMuted = false,
                HeadphonesConnected = false,
            };

            WritePressure(ref state, PressureOnTheWire(pressure, gp));

            _target.SubmitState(state);
        }

        /// <summary>Copies the frame's pressure into HIDMaestro's ten pressure
        /// fields, cross into PressureA (HMButton.A) through the D-pad.</summary>
        internal static void WritePressure(ref HMGamepadState state,
            in PadForge.Engine.Common.ButtonPressureState wire)
        {
            state.PressureA = wire.ButtonA;
            state.PressureB = wire.ButtonB;
            state.PressureX = wire.ButtonX;
            state.PressureY = wire.ButtonY;
            state.PressureLeftBumper = wire.LeftShoulder;
            state.PressureRightBumper = wire.RightShoulder;
            state.PressureDpadUp = wire.DPadUp;
            state.PressureDpadDown = wire.DPadDown;
            state.PressureDpadLeft = wire.DPadLeft;
            state.PressureDpadRight = wire.DPadRight;
        }

        /// <summary>
        /// The pressure the frame sends: each button's pressure while the
        /// frame presses it, 0 while it does not. The D-pad follows the hat
        /// <see cref="MapHat"/> builds, so a direction the hat drops sends
        /// none.
        ///
        /// <para>PCSX2 binds these ten buttons to the pressure axes alone
        /// (SDLInputSource s_sdl_ps3_binding_pressure_mapping) and counts any
        /// value above its button deadzone, 0 by default, as a press
        /// (PadDualshock2::Set). A pressure left up while a turbo, a consumed
        /// macro trigger, SOCD or a shift layer released the button would
        /// hold it down there.</para>
        ///
        /// <para>A pressed button whose pressure reads 0 sends 0, which
        /// HIDMaestro sends as fully pressed (HMGamepadState's pressure
        /// rule), so a press from a macro, a key or a pad without pressure
        /// reads at full strength.</para>
        /// </summary>
        internal static PadForge.Engine.Common.ButtonPressureState PressureOnTheWire(
            in PadForge.Engine.Common.ButtonPressureState pressure, in Gamepad gp)
        {
            var wire = default(PadForge.Engine.Common.ButtonPressureState);
            ushort b = gp.Buttons;
            if ((b & Gamepad.A) != 0) wire.ButtonA = pressure.ButtonA;
            if ((b & Gamepad.B) != 0) wire.ButtonB = pressure.ButtonB;
            if ((b & Gamepad.X) != 0) wire.ButtonX = pressure.ButtonX;
            if ((b & Gamepad.Y) != 0) wire.ButtonY = pressure.ButtonY;
            if ((b & Gamepad.LEFT_SHOULDER) != 0) wire.LeftShoulder = pressure.LeftShoulder;
            if ((b & Gamepad.RIGHT_SHOULDER) != 0) wire.RightShoulder = pressure.RightShoulder;
            var hat = MapHat(b);
            if (hat is HMHat.North or HMHat.NorthEast or HMHat.NorthWest) wire.DPadUp = pressure.DPadUp;
            if (hat is HMHat.South or HMHat.SouthEast or HMHat.SouthWest) wire.DPadDown = pressure.DPadDown;
            if (hat is HMHat.West or HMHat.NorthWest or HMHat.SouthWest) wire.DPadLeft = pressure.DPadLeft;
            if (hat is HMHat.East or HMHat.NorthEast or HMHat.SouthEast) wire.DPadRight = pressure.DPadRight;
            return wire;
        }

        // Last-submitted raw frame for the idle dedup (content compare on
        // the pooled arrays; shapes are stable per layout).
        private short[] _lastRawAxes;
        private uint[] _lastRawButtons;
        private int[] _lastRawPovs;
        private bool _lastRawHadMotion;
        private long _lastRawSubmitTick;
        private bool _hasRawSubmitted;

        // PADFORGE_NO_RAWDEDUP=1 disables the raw idle dedup at launch
        // (regression bisect switch).
        private static readonly bool s_noRawDedup =
            System.Environment.GetEnvironmentVariable("PADFORGE_NO_RAWDEDUP") == "1";

        private bool RawFrameUnchanged(in RawHidState raw)
        {
            static bool EqS(short[] a, short[] b)
            {
                if (a == null || b == null || a.Length != b.Length) return false;
                for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
                return true;
            }
            if (_lastRawButtons == null || raw.Buttons == null
                || _lastRawButtons.Length != raw.Buttons.Length) return false;
            for (int i = 0; i < raw.Buttons.Length; i++)
                if (raw.Buttons[i] != _lastRawButtons[i]) return false;
            if (_lastRawPovs == null || raw.Povs == null
                || _lastRawPovs.Length != raw.Povs.Length) return false;
            for (int i = 0; i < raw.Povs.Length; i++)
                if (raw.Povs[i] != _lastRawPovs[i]) return false;
            return EqS(raw.Axes, _lastRawAxes);
        }

        private void StoreRawFrame(in RawHidState raw, bool hadMotion, long tick)
        {
            static void CopyS(short[] src, ref short[] dst)
            {
                if (src == null) { dst = null; return; }
                if (dst == null || dst.Length != src.Length) dst = new short[src.Length];
                System.Array.Copy(src, dst, src.Length);
            }
            CopyS(raw.Axes, ref _lastRawAxes);
            if (raw.Buttons != null)
            {
                if (_lastRawButtons == null || _lastRawButtons.Length != raw.Buttons.Length)
                    _lastRawButtons = new uint[raw.Buttons.Length];
                System.Array.Copy(raw.Buttons, _lastRawButtons, raw.Buttons.Length);
            }
            else _lastRawButtons = null;
            if (raw.Povs != null)
            {
                if (_lastRawPovs == null || _lastRawPovs.Length != raw.Povs.Length)
                    _lastRawPovs = new int[raw.Povs.Length];
                System.Array.Copy(raw.Povs, _lastRawPovs, raw.Povs.Length);
            }
            else _lastRawPovs = null;
            _lastRawHadMotion = hadMotion;
            _lastRawSubmitTick = tick;
            _hasRawSubmitted = true;
        }

        /// <summary>
        /// Submits a RawHidState, which the Extended mapping path produces,
        /// straight to HIDMaestro: every stick, trigger, button and hat of the
        /// controller's layout. <see cref="SubmitGamepadState"/> would cut it to
        /// the 11 buttons of an XInput gamepad.
        ///
        /// Axis indices are computed via the same interleave logic as
        /// <see cref="PadForge.ViewModels.ExtendedSlotConfig.ComputeAxisLayout"/>
        /// so the right-stick axes land at the correct offsets regardless of
        /// whether the active profile has 0, 1, or 2 triggers. Hardcoding
        /// (3, 4) for right-stick X/Y silently dropped Stick 2 Y for every
        /// 0-trigger or 1-trigger profile.
        ///
        /// RawHidState.Axes is in HID convention per Step 3 (positive is down
        /// and right), as HMGamepadState is, so Y is not negated. Each signed
        /// short becomes HMGamepadState's 0 to 1, where a trigger rests at 0.
        /// </summary>
        public void SubmitRawHidState(RawHidState raw, in CustomControllerLayout layout,
            in PadForge.Services.MotionSnapshot motion)
        {
            if (_target == null) return;
            TickFfb();

            // Idle dedup, the basic path's shape (16 ms keepalive): an
            // identical frame within the window skips the seqlock publish
            // and SetEvent, and one past it goes out again (the field note
            // on SubmitKeepaliveMs says what that resend does at HIDMaestro
            // 2.4.0). Motion frames never dedup: SensorTimestamp must
            // advance for downstream fusion.
            long nowRawTick = Environment.TickCount64;
            if (!s_noRawDedup
                && _hasRawSubmitted
                && !motion.HasMotion && !_lastRawHadMotion
                && nowRawTick - _lastRawSubmitTick < SubmitKeepaliveMs
                && RawFrameUnchanged(in raw))
            {
                return;
            }
            if (motion.HasMotion)
            {
                // A frame with motion carries the sensor's clock, so it goes
                // out on every pass and is spaced above 1000 passes a second
                // (EveryPassFrameGate). The frame is stored only there, where
                // the next pass compares against it.
                if (EveryPassFrameGate.Engaged)
                {
                    bool changed = !_lastRawHadMotion
                        || !FrameContent.Same(in motion, in _gatedMotion)
                        || !RawFrameUnchanged(in raw);
                    if (!_everyPassGate.Due(changed, System.Diagnostics.Stopwatch.GetTimestamp())) return;
                    if (changed)
                    {
                        StoreRawFrame(in raw, hadMotion: true, nowRawTick);
                        _gatedMotion = motion;
                    }
                }
                // While motion streams, the idle dedup above can never fire
                // (the next frame's gate sees _lastRawHadMotion). At 1000
                // passes a second and under, that skips the three array
                // copies, because only the flags matter. The first frame
                // AFTER motion clears re-stores a full frame below.
                _lastRawHadMotion = true;
                _lastRawSubmitTick = nowRawTick;
                _hasRawSubmitted = true;
            }
            else
            {
                StoreRawFrame(in raw, hadMotion: false, nowRawTick);
            }

            _target.SubmitState(BuildRawHidState(raw, in layout, in motion));
        }

        /// <summary>The state one raw-surface frame submits. It needs no
        /// device, so a test can hand it to HIDMaestro's own encoders.</summary>
        internal HMGamepadState BuildRawHidState(RawHidState raw, in CustomControllerLayout layout,
            in PadForge.Services.MotionSnapshot motion)
        {
            int sticks = layout.Sticks, triggers = layout.Triggers;
            short Ax(int i) => (raw.Axes != null && i >= 0 && i < raw.Axes.Length) ? raw.Axes[i] : (short)0;

            // Convert raw signed short (-32768..+32767) to HM v1.3.9's
            // unified [0..1] axis range. Stick rest is at signed 0
            // -> 0.5, fully positive -> 1.0, fully negative -> 0.0;
            // trigger rest is at signed -32768 -> 0.0, fully pressed
            // (signed +32767) -> 1.0. Both shapes use the same shift
            // because raw.Axes is already centered on signed zero for
            // sticks (per ExtendedSlotConfig's signed-short convention)
            // and on short.MinValue for triggers (per
            // MapToRawTriggerAxis's released-rest contract).
            float ToHmRange(short v) => (v + 32768f) / 65535f;

            // Replicate ExtendedSlotConfig.ComputeAxisLayout. Interleaved
            // groups of (stickX, stickY, trigger) while both sticks and
            // triggers are available; trailing sticks (no-trigger case) pack
            // sequentially at (prev, prev+1), trailing triggers pack one
            // index at a time after that. Guard -1 on anything we don't have.
            int interleave = System.Math.Min(sticks, triggers);
            int StickX(int g) =>
                g < interleave ? g * 3
                : g < sticks   ? interleave * 3 + (g - interleave) * 2
                               : -1;
            int StickY(int g) => StickX(g) >= 0 ? StickX(g) + 1 : -1;
            int TriggerIdx(int g) =>
                g < interleave ? g * 3 + 2
                : g < triggers ? interleave * 3 + System.Math.Max(0, sticks - interleave) * 2 + (g - interleave)
                               : -1;

            // HMButton is a [Flags] uint enum with named members for bits 0..12
            // (A..Share). HidReportBuilder iterates bits 0..31 of the mask
            // passed as (uint)state.Buttons, so any bit we set beyond 12
            // still surfaces — it maps to the profile's corresponding
            // descriptor button position (direct index, or via the profile's
            // ButtonMap if one is declared). Profiles with 13+ buttons (Stadia,
            // flight sticks, wheels, etc.) rely on this to receive inputs
            // past the named button range. The raw state's first word is that
            // mask, bit for bit, and its next two are the state's HighButtons,
            // buttons 33 to 96.
            uint Word(int i) => raw.Buttons != null && i < raw.Buttons.Length ? raw.Buttons[i] : 0;
            var buttons = (HMButton)Word(0);

            var hat = HMHat.None;
            if (raw.Povs != null && raw.Povs.Length > 0)
            {
                int pov = raw.Povs[0];
                if (pov >= 0)
                {
                    int octant = ((pov + 2250) / 4500) % 8;
                    hat = octant switch
                    {
                        0 => HMHat.North,
                        1 => HMHat.NorthEast,
                        2 => HMHat.East,
                        3 => HMHat.SouthEast,
                        4 => HMHat.South,
                        5 => HMHat.SouthWest,
                        6 => HMHat.West,
                        7 => HMHat.NorthWest,
                        _ => HMHat.None
                    };
                }
            }

            // A Switch 2 Pro profile reads neither of those. HIDMaestro
            // takes its buttons by name, its D-pad from the hat and ZL /
            // ZR from the trigger axes, so the rows go through the family's
            // map and replace the mask and the hat built above.
            bool zl = false, zr = false;
            if (_switch2Map != null)
            {
                _switch2Map.Read(in raw, out buttons, out ushort dpad, out zl, out zr);
                hat = MapHat(dpad);
            }

            // HM v1.3.9: address every analog axis the profile exposes
            // by HMAxis key. Drive the profile's sticks and triggers
            // directly — those are the SDK's authoritative per-row
            // surface. raw.Axes is HID-convention (Y+ = down), so both
            // stick X and stick Y use the same plain ToHmRange shift,
            // no additional Y inversion vs. the basic SubmitGamepadState
            // path's XInput→HID flip.
            var rows = HMaestroProfileCatalog.RowsFor(_rows, _savedRows, sticks, triggers);
            var profileSticks = rows.Sticks;
            var profileTriggers = rows.Triggers;
            if (_turnedBack == null || !string.Equals(layout.AxesThatCountDown, _turnedBackFor, StringComparison.Ordinal))
            {
                _turnedBackFor = layout.AxesThatCountDown;
                _turnedBack = HMaestroProfileCatalog.AxesToTurnBack(_profile, _turnedBackFor);
            }
            void Write(HMAxis axis, int index)
            {
                if (axis == HMAxis.None || index < 0) return;
                float value = ToHmRange(Ax(index));
                _axesScratch[axis] = System.Array.IndexOf(_turnedBack, axis) >= 0 ? 1f - value : value;
            }
            _axesScratch.Clear();
            int sticksToWrite = System.Math.Min(sticks, profileSticks.Length);
            for (int s = 0; s < sticksToWrite; s++)
            {
                Write(profileSticks[s].XAxis, StickX(s));
                Write(profileSticks[s].YAxis, StickY(s));
            }
            for (int t = 0; t < triggers; t++)
            {
                // The profile names a left and a right trigger and no more, so
                // a third or fourth was built into the descriptor and shown in
                // the grid while nothing ever wrote it. Past the named pair the
                // axis is addressed by its declared key instead, which is what
                // the encoder walks anyway.
                Write(t < profileTriggers.Length ? profileTriggers[t] : DeclaredAxisAt(sticks, triggers, t), TriggerIdx(t));
            }

            if (_switch2Map != null)
            {
                // Written every frame, held or not. A trigger axis the
                // state lacks is HIDMaestro's to guess, and 1.10.1 read
                // the right stick's Y for it: a resting slot held ZR.
                if (_axLeftTrigger != HMAxis.None) _axesScratch[_axLeftTrigger] = zl ? 1f : 0f;
                if (_axRightTrigger != HMAxis.None) _axesScratch[_axRightTrigger] = zr ? 1f : 0f;
            }

            var state = new HMGamepadState
            {
                Axes = _axesScratch,
                Buttons = buttons,
                HighButtons = Word(1) | (ulong)Word(2) << 32,
                Hat = hat,
            };

            // IMU channel (HM v1.3.18, HM#33): MotionSnapshot is already
            // g / deg/s in the SDL sensor frame, and the SDK's field docs
            // direct SDL-reading consumers to submit those values
            // VERBATIM (the per-profile packer owns the wire frame and
            // scale, so the vector round-trips bit-consistent to SDL on
            // the client). Zeroes when the slot maps no motion source.
            if (motion.HasMotion)
            {
                state.AccelGX = motion.AccelX;
                state.AccelGY = motion.AccelY;
                state.AccelGZ = motion.AccelZ;
                state.GyroDpsX = motion.GyroPitch;
                state.GyroDpsY = motion.GyroYaw;
                state.GyroDpsZ = motion.GyroRoll;
            }

            return state;
        }

        /// <summary>The usages a trigger past the named pair takes first,
        /// in order. One array for every call: the lookup runs on every
        /// frame SubmitRawHidState sends.</summary>
        private static readonly HMAxis[] TriggerPool = { HMAxis.Rx, HMAxis.Ry, HMAxis.Slider, HMAxis.Dial };

        /// <summary>The usage the descriptor gave trigger <paramref name="t"/>,
        /// for the triggers past the profile's named pair.
        ///
        /// <para>PadForge emits this descriptor itself, so the answer is the
        /// SDK's own allocation order rather than a guess. Sticks claim pairs
        /// from (X, Y), (Z, Rz), (Rx, Ry), (Slider, Dial); triggers then take
        /// whatever is left of Rx, Ry, Slider, Dial in that order; and a
        /// trigger past the pool is declared on its own Generic Desktop usage
        /// by CreateHMaestroController's ExtraTriggerAxis, in the same
        /// order.</para></summary>
        private static HMAxis DeclaredAxisAt(int sticks, int triggers, int t)
        {
            // Usages the sticks already hold.
            bool rxUsed = sticks >= 3, ryUsed = sticks >= 3;
            bool sliderUsed = sticks >= 4, dialUsed = sticks >= 4;
            int index = 0;
            foreach (HMAxis candidate in TriggerPool)
            {
                bool taken = candidate switch
                {
                    HMAxis.Rx => rxUsed,
                    HMAxis.Ry => ryUsed,
                    HMAxis.Slider => sliderUsed,
                    _ => dialUsed,
                };
                if (taken) continue;
                if (index == t) return candidate;
                index++;
            }
            // Past the pool, in ExtraTriggerAxis's order.
            return (t - index) switch
            {
                0 => HMAxis.Vbrx,
                1 => HMAxis.Vbry,
                2 => HMAxis.Vbrz,
                _ => HMAxis.Vno,
            };
        }

        /// <summary>Submits a frame this process packed against the descriptor
        /// it built, for an Extended layout the fixed gamepad state cannot
        /// express. Data bytes only: the descriptor carries a report id only
        /// when force feedback is on, and the driver heads the frame either
        /// way.
        ///
        /// <para>Carries the idle dedup the fixed path has. The raw submit has
        /// none of its own, so without this an Extended slot would publish at
        /// the full poll rate whether or not anything moved.</para></summary>
        public void SubmitPackedExtendedReport(ReadOnlySpan<byte> report)
        {
            if (_target == null || report.Length == 0) return;
            TickFfb();

            long now = System.Environment.TickCount64;
            if (_lastPackedLength == report.Length
                && now - _lastPackedTick < SubmitKeepaliveMs
                && report.SequenceEqual(new ReadOnlySpan<byte>(_lastPacked, 0, _lastPackedLength)))
                return;

            report.CopyTo(_lastPacked.AsSpan());
            _lastPackedLength = report.Length;
            _lastPackedTick = now;
            _target.SubmitRawReport(report);
        }

        private readonly byte[] _lastPacked = new byte[64];
        private int _lastPackedLength;
        private long _lastPackedTick;

        /// <summary>Detaches this VC from its pad's feedback
        /// (audit 2026-07-25, C38). Called synchronously by
        /// DestroyVirtualController BEFORE it gives the pad new motors: the
        /// driver-side OutputDecoded / OutputReceived handlers die only when
        /// the async dispose reaches _controller.Dispose() (seconds later for
        /// xinputhid), and every one of them guards on FeedbackPadIndex
        /// and on its motors, so parking the one at -1 and dropping the
        /// other makes late callbacks no-op. One already past its guard
        /// writes to motors no pad has any more.</summary>
        public void UnregisterFeedback()
        {
            int pad = FeedbackPadIndex;
            FeedbackPadIndex = -1;
            _motors = null;
            Peripherals.GameLightbarCapture.Withdraw(pad, _gameLightbar);
        }

        /// <summary>Plays a Steam Deck haptic command on this controller's
        /// two <paramref name="motors"/> (#338). Steam drives a Deck's
        /// rumble with vendor feature commands on the controller interface.
        /// <paramref name="report"/> is the whole report, its command at 0 and
        /// its length at 1.
        ///
        /// <para>0xEB is the game's rumble, u16 speeds at 5 and 7 (SDL
        /// src/joystick/hidapi/steam/controller_structs.h,
        /// MsgSimpleRumbleCmd). It runs until the next one.</para>
        ///
        /// <para>0xEA is one haptic of a kind, a strength
        /// (<see cref="DeckHapticLevel"/>) and a length
        /// (<see cref="DeckHapticMs"/>).</para>
        ///
        /// <para>0x8F is a train of pulses: how long each lasts at 3 and the
        /// time after it at 5, u16 in microseconds, their count u16 at 7 and a
        /// signed gain in dB at 9 (Linux hid-steam.c, steam_haptic_pulse). A
        /// train of no length is silence, which is how SteamControllerSinger
        /// ends a note: its count is 0.</para></summary>
        internal void DecodeDeckFeature(ReadOnlySpan<byte> report, Vibration motors)
        {
            switch (report[0])
            {
                case 0xEB when report.Length >= 9:
                    PlayDeckRumble(motors, (ushort)(report[5] | (report[6] << 8)),
                        (ushort)(report[7] | (report[8] << 8)));
                    break;
                case 0xEA when report.Length >= 6:
                {
                    int durMs = DeckHapticMs(report);
                    PlayDeckHaptic(motors, durMs == 0 ? (ushort)0
                        : DeckHapticLevel(report[4], unchecked((sbyte)report[5])), durMs);
                    break;
                }
                case 0x8F when report.Length >= 10:
                {
                    int onUs = report[3] | (report[4] << 8);
                    int offUs = report[5] | (report[6] << 8);
                    int count = report[7] | (report[8] << 8);
                    int durMs = (int)Math.Ceiling((onUs + offUs) * (long)count / 1000.0);
                    int level = durMs == 0 ? 0
                        : Math.Clamp(count * 16 + unchecked((sbyte)report[9]), 0, 255);
                    PlayDeckHaptic(motors, (ushort)(level * 257), durMs);
                    break;
                }
                // An unrecognized command (settings writes, mappings,
                // heartbeats) is Steam configuring the pad, with nothing for
                // the motors.
            }
        }

        /// <summary>How strong a 0xEA haptic plays, of a motor's 65535. The
        /// packet has an intensity of five steps, 0 to 4, and a gain in dB from
        /// -24 to +6, where 0 is the plain strength (SDL MsgTriggerHaptic,
        /// InputPlumber src/drivers/steam_deck/hid_report.rs). The scale is
        /// InputPlumber's, (gain + 24) * (intensity + 1) / 150
        /// (src/input/source/evdev/gamepad.rs:364-368): silent at -24 dB, full
        /// at +6 dB and the top step. A value past an end of its range counts
        /// as that end, so a gain of 0x80, with which SteamHapticsSinger ends a
        /// note (main.cpp:293), is silent.</summary>
        internal static ushort DeckHapticLevel(byte intensity, sbyte gain)
            => (ushort)(Math.Clamp(gain + 24, 0, 30) * (Math.Min((int)intensity, 4) + 1) * 65535 / 150);

        /// <summary>How long a 0xEA haptic plays, in milliseconds. 0 is
        /// silence, negative plays until the next command.
        ///
        /// <para>The packet is SDL's MsgTriggerHaptic behind its two-byte
        /// header (src/joystick/hidapi/steam/controller_structs.h:105-122):
        /// side at 2, command at 3, intensity at 4, gain in dB at 5, frequency
        /// u16 at 6, duration i16 at 8 with "neg = infinite".
        /// SteamHapticsSinger holds a Deck's note with 0x7FFF at that offset
        /// (main.cpp:296-304).</para>
        ///
        /// <para>Only a tone (3), a rumble (4), noise (5) and a sweep (7) have
        /// that duration, "if applicable" in the struct's words. A tick (1)
        /// and a click (2) have a length of their own, 50 ms and 150 ms in
        /// InputPlumber (src/input/source/evdev/gamepad.rs:394-398). A script
        /// (6) names a pattern in the firmware and no length, as in SDL's
        /// MsgHapticScript, and ends as a click does.</para>
        ///
        /// <para>With no end, one tick on a trackpad left both motors at its
        /// strength until a later command said 0.</para></summary>
        internal static int DeckHapticMs(ReadOnlySpan<byte> report) => report[3] switch
        {
            0 => 0,
            1 => 50,
            3 or 4 or 5 or 7 when report.Length >= 10 => (short)(report[8] | (report[9] << 8)),
            _ => 150,
        };

        /// <summary>Sets the two <paramref name="motors"/> to the game's
        /// rumble, until the next one. A haptic still playing is over.</summary>
        private void PlayDeckRumble(Vibration motors, ushort left, ushort right)
        {
            lock (_deckLock)
            {
                _feedbackGeneration++;
                _deckRumbleLeft = left;
                _deckRumbleRight = right;
                SetDeckMotors(motors, left, right);
            }
        }

        /// <summary>Plays a haptic on the two <paramref name="motors"/> over
        /// the game's rumble: each has the stronger of the two, and after
        /// <paramref name="durMs"/> the rumble alone, unless a newer command
        /// came by then. 0 and below arm no stop.
        ///
        /// <para>The yield used to be a magnitude compare, which cannot tell a
        /// newer pulse of equal amplitude from the one it queued against: two
        /// pulses of the same strength and different lengths each cut the
        /// other short. The generation is stamped by every command, so only
        /// the one that queued this stop can still own it.</para>
        ///
        /// <para>The motors and the pack are this controller's own and move
        /// with it at a reorder, so the stop ends the haptic wherever the
        /// controller is by then. Once it is unregistered no pad has them,
        /// and the stop reaches nothing.</para></summary>
        private void PlayDeckHaptic(Vibration motors, ushort level, int durMs)
        {
            long myGen;
            lock (_deckLock)
            {
                myGen = ++_feedbackGeneration;
                SetDeckMotors(motors, Math.Max(_deckRumbleLeft, level), Math.Max(_deckRumbleRight, level));
            }
            if (durMs <= 0) return;
            _ = System.Threading.Tasks.Task.Delay(durMs).ContinueWith(_ =>
            {
                lock (_deckLock)
                {
                    if (_feedbackGeneration == myGen)
                        SetDeckMotors(motors, _deckRumbleLeft, _deckRumbleRight);
                }
            });
        }

        /// <summary>Writes the two <paramref name="motors"/> and the pack.
        /// The caller holds <see cref="_deckLock"/>.</summary>
        private void SetDeckMotors(Vibration motors, ushort left, ushort right)
        {
            motors.LeftMotorSpeed = left;
            motors.RightMotorSpeed = right;
            System.Threading.Volatile.Write(ref _inboundRumblePack,
                Engine.Common.LfeOutputState.Pack(left, right, 0, 0));
        }

        public void RegisterFeedbackCallback(int padIndex, Vibration[] vibrationStates)
        {
            FeedbackPadIndex = padIndex;
            // The per-tick FFB re-evaluation needs the motors too. The
            // packet callback below only runs when the game SENDS
            // something, but PID effect durations expire on the device
            // clock. Without a periodic Apply, the last computed vibration
            // latches on the physical pad the moment a game goes quiet
            // (discussion #125: Jedi Outcast's stuck rumble — the field log
            // showed Apply timestamps exactly matching packet arrivals and
            // nothing after the final packet).
            //
            // They are new ones and not the pad's. This runs on the thread
            // that made the controller, outside the lifecycle lock, and the
            // pad can have another controller's just then: one a reorder is
            // moving through, or one that has won the pad.
            _motors = new Vibration();
            if (_controller == null) return;

            // Virtual DualSense slots get a per-VC pass-through dispatcher
            // that forwards DS5 effect messages (Report 0x02 USB, 0x31 BT, and
            // the state packet that carrier reports 0x32 to 0x39 hold)
            // to the assigned physical DualSense via SDL_SendGamepadEffect.
            // Carries adaptive trigger commands, lightbar RGB, audio bytes,
            // and rumble in a single message.  Created here so its lifetime
            // matches the OutputReceived subscription it serves.
            if (IsDualSenseVirtual && _ds5Dispatcher == null)
            {
                _ds5Dispatcher = new DualSensePassthroughDispatcher(padIndex);
                _ds5Dispatcher.Start();
            }

            // Sony pads (DS5, DS4 in either transport) consume HM v1.3.5's
            // OutputDecoded event for both the rumble decode AND the DS5
            // passthrough forward. The decoded fields surface parsed
            // `leftMotor` / `rightMotor` (transport-agnostic) plus a
            // pre-stripped `sdlPassthrough` byte[] (47 bytes for DS5, 31
            // for DS4) that's already in USB-equivalent form regardless
            // of whether the host wrote Report 0x02 (USB), Report 0x31
            // (BT framing + CRC32) or a carrier 0x32 to 0x39 (BT framing,
            // its state packet only). PadForge forwards `sdlPassthrough`
            // verbatim via SDL_SendGamepadEffect — SDL handles the
            // transport-specific framing for the destination physical pad.
            //
            // Compared to the prior byte-offset approach this also resolves
            // the latent DS5 BT bug where Report 0x31's framing offset
            // shifted every byte by two, plus the off-by-one DS4 read
            // where the old code read the reserved byte instead of
            // leftMotor.
            //
            // The motors are written for every Sony virtual regardless
            // of whether a DualSense passthrough is in flight. Step 2's
            // ApplyForceFeedback reads them to fire SDL_RumbleJoystick on
            // non-Sony devices on the same slot (Xbox, third-party, etc.).
            // Double-fire on the real DualSense is prevented at a different
            // layer: UserEffectsDispatcher's gameDrivenRumble branch zeroes
            // the provider bytes for a passthrough target exactly while the
            // game is writing (audit 2026-07-25, C37 replaced the old
            // unconditional provider skip, which also killed test/macro
            // rumble for the device), so the passthrough dispatcher carries
            // the game's rumble and the Sony dispatcher carries the rest.
            _controller.OutputDecoded += (ctrl, e) =>
            {
                int idx = FeedbackPadIndex;
                var motors = _motors;
                // One look at the lane, as at the two above: a teardown or a
                // reorder takes it away on another thread. A lane that is
                // gone drops what it is given.
                var ds5 = _ds5Dispatcher;
                if (idx < 0 || motors == null) return;

                int declaredSize = _profile.ExtendedOutputReport?.Size ?? -1;

                // The game's lightbar for the slot's mice and keyboards (#494).
                // Every Sony profile's codec decodes a 'lightbar' rgb24 field
                // (byte[3] R,G,B) with the per-transport offsets handled by
                // the profile declaration, so no parser lives here. The
                // family's validity bit says whether THIS write carries the
                // lightbar: DualSense/Edge assert validFlag1 bit 2 (the
                // NotifyExternalSubsystems gate), DualShock 4 asserts
                // validFlag0 bit 1 (SDL k_EPS4EffectLED = 1 << 1). Only a
                // frame the trust gate accepts counts, the declared length and
                // a valid checksum (SonyFrameValid): the Chroma and LIGHTSYNC
                // mirrors this replaced read the field before that gate, so a
                // corrupt Bluetooth frame could paint a keyboard. Any trusted
                // frame also says the game is still there, which keeps the
                // color it set earlier, and the DualSense's player lights
                // (validFlag1 bit 4) are kept the same way (#629).
                GameFrame gameFrame = default;
                if (_profile.VendorId == SonyVid
                    && SonyFrameValid(e.RawBytes.Length, declaredSize, e.CrcValid))
                {
                    long lbNow = Environment.TickCount64;
                    byte lbFlags = e.Fields.TryGetValue(IsDualSenseVirtual ? "validFlag1" : "validFlag0", out var lbFlagsObj)
                        && lbFlagsObj is byte lbFlagsByte ? lbFlagsByte : (byte)0;
                    byte[] lbRgb = e.Fields.TryGetValue("lightbar", out var lbObj)
                        && lbObj is byte[] { Length: >= 3 } lbBytes ? lbBytes : null;
                    bool lbValid = lbRgb != null && (lbFlags & (IsDualSenseVirtual ? 0x04 : 0x02)) != 0;
                    gameFrame = _gameLightbar.NoteFrame(lbNow, lbValid, IsDualSenseVirtual && (lbFlags & 0x10) != 0);
                    if (lbValid && _gameLightbar.Capture(lbRgb[0], lbRgb[1], lbRgb[2], lbNow))
                        Peripherals.GameLightbarCapture.NotifyChanged(idx);
                }

                // Order (#434): the pass-through forward and the
                // per-subsystem mirror run BEFORE the motor gate below
                // writes VibrationStates. The polling thread reads that
                // array, and when a release zeroes it the thread stops the
                // Sony timer and takes one final snapshot. That snapshot
                // has to see the release already in the mirror, or it
                // re-asserts the last nonzero pair with no timer left to
                // correct it.
                // Integrity gate on the passthrough forward (2026-07-25
                // audit): a full-length BT report with a corrupt CRC
                // decodes every field with CrcValid=false, and forwarding
                // it re-frames corrupt bytes into a fresh PHYSICAL write
                // plus poisons the grace-window subsystem mirror. The
                // length leg proves a report 0x31 arrived whole, so its
                // CrcValid is a real comparison. A carrier 0x34 to 0x39
                // arrives without its checksum (CrcChecked false, CrcValid
                // true) and is taken, because HIDMaestro decodes it only
                // when its state packet arrived whole. USB profiles
                // declare no CRC, so CrcValid is trivially true there and
                // only the length leg bites.
                if (ds5 != null
                    && _profile.VendorId == SonyVid
                    // AT LEAST, not exactly, and > 0 so a profile with no
                    // declared report fails closed. See SonyMotorsValid: an
                    // equality here was unsatisfiable on every Bluetooth Sony
                    // profile, because Windows sizes the host write to the
                    // LARGEST declared output report (547) and the driver caps
                    // its slot at 256, so RawBytes never equaled the 78-byte
                    // declared size and every effect frame was dropped.
                    && SonyForwardPayload(e.Fields, e.RawBytes.Length, declaredSize, e.CrcValid) is byte[] effectPayload)
                {
                    ds5.Enqueue(0x02, effectPayload, gameFrame.At);
                    // Capture per-subsystem state from the external write.
                    // The user-effects dispatcher mirrors each touched
                    // subsystem (rumble / triggers / mic / lightbar /
                    // player) for the grace window, while still
                    // animating subsystems the writer didn't touch.
                    // For a remote DualSense this merged output is forwarded at the
                    // PlayStationEffectWriter chokepoint (issue #138), not here.
                    UserEffectsDispatcher.NotifyExternalSubsystems(idx, effectPayload, gameFrame);
                }

                if (TryDecodedMotors(e.Fields, out byte left, out byte right))
                {
                    // The Sony motor bytes are only TRUSTED behind the full
                    // validity gate. The codec inserts leftMotor/rightMotor
                    // unconditionally (the state packet 0x10 arriving whole
                    // selects the decode, not the report ID alone),
                    // but per the protocol contract (linux-hid
                    // hid-playstation.c, dualsense_output_worker /
                    // ds4_output_worker: motor bytes are assigned only
                    // inside the block that asserts VALID_FLAG0 bit 0
                    // (+bit 1 HAPTICS_SELECT on DS5), and an
                    // audio/lightbar-only report carries motor=0 meaning
                    // "ignore", NOT "stop"):
                    //   1. at least the declared report size (Decode silently
                    //      skips out-of-range bytes, so a truncated BT
                    //      report can surface partial fields);
                    //   2. CRC valid (CrcValid alone is insufficient: it
                    //      initializes true and is skipped when the footer
                    //      is absent, so for a report 0x31 the length check
                    //      proves the footer arrived. A carrier 0x34 to 0x39
                    //      arrives without its checksum, CrcChecked false,
                    //      and passes on the length and flag legs);
                    //   3. the motor-valid flag asserted. DS4 bit 0
                    //      (0x01), DS5 bits 0/1 (0x03).
                    // Fail any leg → PRESERVE the previous state, for BOTH
                    // consumers: the #236 LFE pack AND the legacy
                    // VibrationStates write (2026-07-25 audit: the write
                    // shipped ungated, so a lightbar-only report zeroed
                    // rumble on every non-Sony device on the slot). Flag
                    // asserted with both bytes zero IS a real stop.
                    // Sony pads have no trigger motors; those voices stay 0.
                    // The DualSense is the exception on the flag leg: a
                    // trusted frame with the rumble flags CLEAR is a stop,
                    // not an ignore. See sonyRelease below (#434).
                    byte motorMask = IsDualSenseVirtual ? (byte)0x03 : (byte)0x01;
                    e.Fields.TryGetValue("validFlag0", out var vfObj);
                    object vf2Obj = null;
                    if (IsDualSenseVirtual) e.Fields.TryGetValue("validFlag2", out vf2Obj);
                    bool sonyFrameValid = SonyFrameValid(e.RawBytes.Length, declaredSize, e.CrcValid);
                    bool sonyMotorsValid = sonyFrameValid && SonyRumbleClaimed(vfObj, motorMask, vf2Obj);

                    // DualSense release (#434): a trusted frame with every
                    // rumble bit clear (validFlag0 bits 0 and 1, validFlag2
                    // bit 2) is the firmware's stop, and the way SDL3 stops
                    // rumble (SDL_hidapi_ps5.c HIDAPI_DriverPS5_UpdateEffects:
                    // "Leaving emulated rumble bits off will restore audio
                    // haptics"). Preserving the previous motors here left a
                    // stale nonzero pair for every consumer after a game
                    // released that way, and the Sony pass re-authored it
                    // to the pad once the mirror's grace lapsed. The
                    // DualShock 4 keeps the preserve rule: no reference
                    // pins its firmware the same way.
                    bool sonyRelease = SonyRumbleReleased(IsDualSenseVirtual, sonyFrameValid, sonyMotorsValid);
                    byte motorLeft  = sonyRelease ? (byte)0 : left;
                    byte motorRight = sonyRelease ? (byte)0 : right;

                    // Non-Sony producers (Switch Pro's synthesized decode,
                    // any future flag-less profile) keep the original
                    // unconditional trust: the flag semantics are Sony's.
                    if (MotorWriteAllowed(_profile.VendorId, sonyMotorsValid || sonyRelease))
                    {
                        motors.LeftMotorSpeed  = (ushort)(motorLeft  * 257);
                        motors.RightMotorSpeed = (ushort)(motorRight * 257);
                    }

                    if (sonyMotorsValid || sonyRelease)
                    {
                        System.Threading.Volatile.Write(ref _inboundRumblePack,
                            Engine.Common.LfeOutputState.Pack(
                                (ushort)(motorLeft * 257), (ushort)(motorRight * 257), 0, 0));
                    }
                    else if (_profile.VendorId == NintendoVid || DecodesSInputMotors(_profile.Id))
                    {
                        // Switch Pro (HM v1.3.18): the driver decodes the
                        // 0x01/0x10 rumble outputs itself and only emits
                        // the motor fields for genuine rumble frames, and
                        // this wire has no validFlag/CRC to gate on. Same
                        // provenance as the motors above: game-authored
                        // only, so the #236 pack rides directly. The
                        // Switch 2 Pro composite (HM v1.11.0) rides here
                        // too: the SDK decodes its output report 0x02
                        // into the same pair, and a stop arrives as 0, 0.
                        // So do the SInput personas (HM 2.2.0, #584): their
                        // haptics decode into the pair on haptic frames
                        // alone, and a stop is a type 2 write of 0, 0.
                        System.Threading.Volatile.Write(ref _inboundRumblePack,
                            Engine.Common.LfeOutputState.Pack(
                                (ushort)(left * 257), (ushort)(right * 257), 0, 0));
                    }
                }
                // Both DualShock 3 (SIXAXIS) personas decode their own
                // motor fields (TryDualShock3Motors), the plain one since
                // HIDMaestro 1.10.1 (HIDMaestro#65), and the pair above
                // never appears on them, so game rumble reached no consumer.
                else if (TryDualShock3Motors(e.Fields, e.RawBytes.Length, declaredSize,
                             out ushort ds3Large, out ushort ds3Small))
                {
                    motors.LeftMotorSpeed = ds3Large;
                    motors.RightMotorSpeed = ds3Small;
                    System.Threading.Volatile.Write(ref _inboundRumblePack,
                        Engine.Common.LfeOutputState.Pack(ds3Large, ds3Small, 0, 0));
                }
            };

            _controller.OutputReceived += (ctrl, pkt) =>
            {
                // Sony vendor test commands (SetFeature 0x80: deviceId,
                // actionId, params — the report dualsense-tester /
                // ds.daidr.me drives the firmware 1 kHz sine generator,
                // speaker/headphone routing, and calibration actions
                // through). Forward to the assigned physical DualSense so
                // the test works through the virtual pad. Report 0x80 only:
                // Create New Effect (0x11) of a force feedback controller
                // rides the same HidFeature source and is the driver's.
                // GetFeature (0x81 response) round-trips are NOT forwarded —
                // the driver serves feature reads synchronously and has no
                // deferred-response path; fire-and-forget commands like the
                // sine test don't need one.
                int idx = FeedbackPadIndex;
                // One look at the lane, as in the handler above.
                var ds5 = _ds5Dispatcher;

                // A problem recording takes every report a game sends (#600),
                // the vendor test feature forwarded below among them.
                Recording.RecordingTaps.GameReport(idx, pkt.Source, pkt.ReportId, pkt.Data.Span);

                if (ds5 != null
                    && pkt.Source == HMOutputSource.HidFeature
                    && pkt.ReportId == 0x80)
                {
                    ds5.EnqueueFeature(pkt.ReportId, pkt.Data.Span);
                    return;
                }

                // Evidence line (#350): every output packet, before any
                // gate, so a packet dropped by the pad-index guard or
                // decoded by another branch still shows its shape.
                {
                    // Shape only, never the payload: hashing the motor
                    // magnitudes made every rumble frame a "new shape" and
                    // flooded the 500-line diagnostics ring at rumble rate,
                    // evicting the context these lines exist to preserve.
                    var dspan = pkt.Data.Span;
                    int sig = ((int)pkt.Source << 24) ^ (pkt.ReportId << 16) ^ dspan.Length;
                    if (sig != _lastFfbAnyTraceSig)
                    {
                        _lastFfbAnyTraceSig = sig;
                        var hex = new System.Text.StringBuilder(24);
                        for (int i = 0; i < dspan.Length && i < 12; i++)
                            hex.Append(dspan[i].ToString("X2")).Append(' ');
                        Engine.SdlDiagLog.WriteLine(
                            $"FFBANY idx={idx} src={pkt.Source} rid=0x{pkt.ReportId:X2} len={dspan.Length} bytes={hex.ToString().TrimEnd()}");
                    }
                }

                var motors = _motors;
                if (idx < 0 || motors == null) return;

                var data = pkt.Data.Span;
                bool isXbox = HMaestroProfileCatalog.IsXboxProfile(_profile);

                // XInput vibration packet (IOCTL_XUSB_SET_STATE):
                // [00, 08, leftHi, rightHi, reserved]. Chromium browser
                // Gamepad API sends dual-rumble through this path with
                // alternating hi=127 / hi=0 — that's a square-wave
                // duty cycle, not keepalive noise; don't filter zeros.
                //
                // The XUSB SET_STATE wire struct is FIVE bytes and byte 4
                // is a FLAGS byte (OpenXInput src/OpenXinput.cpp
                // InSetState_t: deviceIndex, ledState, leftMotorSpeed,
                // rightMotorSpeed, flags, with 0x01 = LED and 0x02 =
                // VIBRATION). No extended vibration form exists on this
                // wire: OpenXInput reimplements the whole protocol and has
                // no trigger motors, and real impulse-trigger writes arrive
                // on the 7-byte HID 0x0F lane below (probed 2026-05-19 and
                // re-probed 2026-08-29).
                //
                // An earlier read here treated a payload of 7 or more bytes
                // as "XINPUT_VIBRATION_EX" and took bytes 4 and 5 as
                // trigger motors. HM forwards the caller's buffer verbatim
                // at whatever size the caller supplied, so any stack that
                // pads the struct handed the FLAGS byte (0x02, or 0x03 with
                // LED) to the trigger lane, and the Sony impulse-AT pass
                // turned even that value into an ENGAGED vibration-mode
                // adaptive trigger on a DualSense: a faint buzz that
                // resists the pull, on Virtual Xbox 360 slots only, exactly
                // discussion #350's report.
                if (pkt.Source == HMOutputSource.XInput && data.Length >= 5)
                {
                    // Evidence line for the XUSB dialect question (#350): the
                    // wire has more than one SET_STATE shape and the length
                    // gate below decides which bytes are trigger motors, so
                    // record what actually arrives. Signature-gated so a
                    // per-frame XInputSetState logs once per shape, not per
                    // call.
                    {
                        // Length IS the dialect (the #350 question is who
                        // pads the buffer), and the hex line prints every
                        // byte when it fires, so no payload joins the hash
                        // (see the FFBANY shape-only note above). The prior
                        // contract holds too: nothing in this branch reads
                        // past byte 3.
                        int sig = data.Length;
                        if (sig != _lastXusbTraceSig)
                        {
                            _lastXusbTraceSig = sig;
                            var hex = new System.Text.StringBuilder(data.Length * 3);
                            for (int i = 0; i < data.Length && i < 12; i++)
                                hex.Append(data[i].ToString("X2")).Append(' ');
                            Engine.SdlDiagLog.WriteLine(
                                $"FFBXIN slot={idx} len={data.Length} bytes={hex.ToString().TrimEnd()}");
                        }
                    }
                    // An LED-only SET_STATE is not a motor frame. The five-byte
                    // input struct carries flags in byte 4 (0x01 LED, 0x02
                    // vibration), and the reference client's own LED writer sends
                    // exactly that shape with both motors zeroed on device add, on
                    // destroy and on the port flip-flop. Decoding it as a vibration
                    // write cut a game's rumble every time any client touched the
                    // LED ring. Only the exact five-byte form is gated: at longer
                    // lengths the dialect is unsettled (#350) and byte 4 is not
                    // reliably the flags byte, so those keep the prior behavior.
                    if (data.Length == 5 && (data[4] & 0x02) == 0 && (data[4] & 0x01) != 0)
                        return;

                    motors.LeftMotorSpeed = (ushort)(data[2] * 257);
                    motors.RightMotorSpeed = (ushort)(data[3] * 257);

                    // This wire carries no trigger motors, so an XUSB
                    // vibration write always clears them.
                    motors.LeftTriggerMotorSpeed = 0;
                    motors.RightTriggerMotorSpeed = 0;
                    // Inbound pack (#236): same decode, controller-local.
                    // Zeros pass through unfiltered (the square-wave duty
                    // cycle note above applies to the audio path too).
                    System.Threading.Volatile.Write(ref _inboundRumblePack,
                        Engine.Common.LfeOutputState.Pack(
                            (ushort)(data[2] * 257), (ushort)(data[3] * 257),
                            0, 0));
                    return;
                }

                // Steam Deck persona haptics (#338).
                // Through the shared predicate, so the profile id is spelled
                // once. The Bass Shakers gate takes the same predicate inside
                // DecodesFeedbackWithoutPidBlock, and two spellings would let
                // the gate fall behind the decode.
                if (pkt.Source == HMOutputSource.HidFeature
                    && DecodesDeckFeatureFeedback(_profile.Id))
                {
                    // A Deck's reports have no ID. HIDMaestro then hands over
                    // a report's first byte, here the command, as ReportId and
                    // the rest as Data (HMOutputPacket.ReportId).
                    Span<byte> report = stackalloc byte[64];
                    int rest = Math.Min(data.Length, report.Length - 1);
                    report[0] = pkt.ReportId;
                    data[..rest].CopyTo(report[1..]);
                    DecodeDeckFeature(report[..(rest + 1)], motors);
                    return;
                }

                // Xbox Series BT browser-Gamepad / Game Controller Tester
                // / Game Pass app short HID rumble:
                // [trigL, trigR, motorL, motorR, dur, delay, loop].
                // Same shape as SDL3 HIDAPI's HIDAPI_DriverXboxOne_UpdateRumble
                // outbound payload with the 2-byte header (0x03 0x0F)
                // stripped. Motors are 0..100; scale to ushort (~655x).
                //
                // Probe data 2026-05-19 (1518 captures during Game
                // Controller Tester impulse-trigger run, all len=7,
                // src=HidOutput): nonzero trigger values consistently
                // land at bytes 0/1, never at bytes 2/3, and the
                // tail bytes 4/5/6 are constant 0xFF 0x00 0xEB markers.
                // The previous parser shape read motorL/motorR but
                // dropped the trigger bytes entirely — fixed by also
                // surfacing data[0]/data[1] as impulse trigger motors.
                if (isXbox
                    && pkt.Source == HMOutputSource.HidOutput
                    && data.Length >= 4
                    && data.Length < 8)
                {
                    motors.LeftTriggerMotorSpeed = (ushort)(data[0] * 655);
                    motors.RightTriggerMotorSpeed = (ushort)(data[1] * 655);
                    motors.LeftMotorSpeed = (ushort)(data[2] * 655);
                    motors.RightMotorSpeed = (ushort)(data[3] * 655);
                    // Inbound pack (#236): same decode, controller-local.
                    System.Threading.Volatile.Write(ref _inboundRumblePack,
                        Engine.Common.LfeOutputState.Pack(
                            (ushort)(data[2] * 655), (ushort)(data[3] * 655),
                            (ushort)(data[0] * 655), (ushort)(data[1] * 655)));
                    return;
                }

                // Xbox wired / wireless-receiver legacy HID rumble:
                // motor magnitudes at vendor-specific bytes 5/6.
                if (isXbox
                    && pkt.Source == HMOutputSource.HidOutput
                    && data.Length >= 8)
                {
                    motors.LeftMotorSpeed = (ushort)(data[5] * 257);
                    motors.RightMotorSpeed = (ushort)(data[6] * 257);
                    // Inbound pack (#236): body motors only, exactly like
                    // the physical decode above. This packet shape carries
                    // no trigger bytes, so the trigger voices PRESERVE
                    // their previous values rather than inventing a stop.
                    long prevPack = System.Threading.Volatile.Read(ref _inboundRumblePack);
                    System.Threading.Volatile.Write(ref _inboundRumblePack,
                        Engine.Common.LfeOutputState.Pack(
                            (ushort)(data[5] * 257), (ushort)(data[6] * 257),
                            Engine.Common.LfeOutputState.TriggerLeft(prevPack),
                            Engine.Common.LfeOutputState.TriggerRight(prevPack)));
                    return;
                }

                // PID FFB-capable profile (Custom synthetic, catalog
                // profile with the FFB block in its descriptor, OR a
                // Customized+FFB Extended slot rebuilt with
                // AddPidFfbBlock). Decode Set Effect / Set Constant /
                // Set Periodic / Set Condition / Effect Operation /
                // Block Free / Device Control / Device Gain. Apply()
                // aggregates running effects into the Vibration with
                // directional + condition data so
                // SetDirectionalHapticForces routes DirectInput FFB to
                // physical wheels and sticks. Gate is descriptor
                // presence, not VID — catalog profiles keep their
                // original VID/PID.
                // The one feature report, Create New Effect, is the driver's:
                // it answers with the effect's number, and the effect's own
                // reports bring that here.
                if (_ffbDecoder != null && pkt.Source == HMOutputSource.HidOutput)
                {
                    _ffbDecoder.OnHidOutput(pkt.ReportId, data);
                    _ffbDecoder.Apply(motors);
                }
            };
        }

        private static HMButton MapButtons(in Gamepad gp)
        {
            ushort xinputButtons = gp.Buttons;
            HMButton b = HMButton.None;
            if ((xinputButtons & Gamepad.A) != 0) b |= HMButton.A;
            if ((xinputButtons & Gamepad.B) != 0) b |= HMButton.B;
            if ((xinputButtons & Gamepad.X) != 0) b |= HMButton.X;
            if ((xinputButtons & Gamepad.Y) != 0) b |= HMButton.Y;
            if ((xinputButtons & Gamepad.LEFT_SHOULDER) != 0) b |= HMButton.LeftBumper;
            if ((xinputButtons & Gamepad.RIGHT_SHOULDER) != 0) b |= HMButton.RightBumper;
            if ((xinputButtons & Gamepad.BACK) != 0) b |= HMButton.Back;
            if ((xinputButtons & Gamepad.START) != 0) b |= HMButton.Start;
            if ((xinputButtons & Gamepad.LEFT_THUMB) != 0) b |= HMButton.LeftStick;
            if ((xinputButtons & Gamepad.RIGHT_THUMB) != 0) b |= HMButton.RightStick;
            if ((xinputButtons & Gamepad.GUIDE) != 0) b |= HMButton.Guide;
            if ((xinputButtons & Gamepad.TOUCHPAD) != 0) b |= HMButton.Touchpad;
            // HMButton.Share — Xbox Series Share button. HM silently drops
            // the bit on profiles whose descriptor doesn't declare button
            // 13 (Xbox 360 / Xbox One / DualShock 4 / DualSense / etc.),
            // so this set is safe to do unconditionally.
            if (gp.Share) b |= HMButton.Share;
            // DualSense mic mute rides Misc1, SDL's own role for it
            // (misc1:b12 in the PS5 mapping string), the Edge back
            // paddles ride HM's side-named paddle pair, and the Edge Fn
            // pair rides the second pair HM v1.5.1 added for it (HM#48),
            // SDL's LEFT_PADDLE2 / RIGHT_PADDLE2. All five are safe to
            // set unconditionally: since v1.5.1 the buttonMaps carry an
            // explicit -1 for bits a profile does not declare, which is
            // also what ended the identity fallthrough that had Share
            // pressing PS on every Sony pad.
            if (gp.MicMute) b |= HMButton.Misc1;
            if (gp.LeftPaddle) b |= HMButton.LeftPaddle;
            if (gp.RightPaddle) b |= HMButton.RightPaddle;
            if (gp.LeftFunction) b |= HMButton.LeftPaddle2;
            if (gp.RightFunction) b |= HMButton.RightPaddle2;
            return b;
        }

        /// <summary>The Sony motor trust gate (#236 / 2026-07-25 audit), as
        /// one pure predicate so tests can pin its legs: at least the declared
        /// report size (a truncated BT report surfaces partial fields AND
        /// CrcValid=true, since the codec skips CRC when the footer is out
        /// of range), CRC valid, and the motor-valid flag asserted (DS4
        /// mask 0x01, DS5 mask 0x03, per linux-hid hid-playstation.c). A
        /// failing gate means PRESERVE previous motors, never stop.</summary>
        /// <para>The length leg is AT LEAST, not exactly. Its job is to prove
        /// a report 0x31's declared bytes are all present, so its CRC footer
        /// arrived and was compared. A carrier 0x34 to 0x39 arrives without
        /// its footer (CrcChecked false, CrcValid true) and passes on this
        /// leg and the flag leg alone, and an equality made that unsatisfiable on Bluetooth. A BT
        /// DualSense descriptor declares nine output reports (0x31..0x39, up to
        /// 546 payload bytes), so Windows requires every host write to be
        /// OutputReportByteLength = 547 whichever report is being sent. The
        /// driver forwards wrSize-1 = 546 clamped to its 256-byte slot cap, so
        /// RawBytes arrives at 257 against a declaredSize of 78 and the
        /// equality could never hold. That silently failed the gate on every
        /// BT frame: no rumble, no lightbar, no adaptive triggers, and no
        /// VibrationStates write for any device on the slot. USB is unaffected
        /// either way (one 48-byte report, 48 == 48 == >=48).</para>
        ///
        /// <para>declaredSize &gt; 0 is required, not decorative: it is -1 when
        /// the profile declares no extended output report, and a bare
        /// "&gt;= -1" would fail OPEN for exactly the profiles that have no
        /// report to validate against.</para>
        internal static bool SonyMotorsValid(
            int rawByteCount, int declaredSize, bool crcValid, object validFlag0, byte motorMask)
            => SonyFrameValid(rawByteCount, declaredSize, crcValid)
            && SonyRumbleClaimed(validFlag0, motorMask, null);

        /// <summary>The trust legs that do not depend on the flags: a
        /// declared report, at least that many bytes, and a valid CRC.</summary>
        internal static bool SonyFrameValid(int rawByteCount, int declaredSize, bool crcValid)
            => declaredSize > 0
            && rawByteCount >= declaredSize
            && crcValid;

        /// <summary>Whether a Sony output frame claims the motors: the
        /// motor mask in validFlag0 (DS4 bit 0, DS5 bits 0 and 1), or on
        /// the DualSense the improved emulation bit, validFlag2 bit 2,
        /// which a writer on firmware 2.24 or newer can select alone
        /// (SDL3 SDL_hidapi_ps5.c ucEnableBits3 0x04, Linux
        /// DS_OUTPUT_VALID_FLAG2_COMPATIBLE_VIBRATION2). Pass null for
        /// validFlag2 on profiles that do not decode it.</summary>
        internal static bool SonyRumbleClaimed(object validFlag0, byte motorMask, object validFlag2)
            => (validFlag0 is byte vf && (vf & motorMask) != 0)
            || (validFlag2 is byte vf2 && (vf2 & 0x04) != 0);

        /// <summary>The DualSense effect bytes a trusted frame carries for the
        /// pass-through forward: the decoded effectPayload when the frame passes
        /// SonyFrameValid and the payload is not empty, otherwise null, and the
        /// forward is skipped.</summary>
        internal static byte[] SonyForwardPayload(IReadOnlyDictionary<string, object> fields,
            int rawByteCount, int declaredSize, bool crcValid)
            => SonyFrameValid(rawByteCount, declaredSize, crcValid)
            && fields != null
            && fields.TryGetValue("effectPayload", out var payload)
            && payload is byte[] bytes
            && bytes.Length > 0
                ? bytes
                : null;

        /// <summary>Whether a DualSense frame is the release (#434): trusted,
        /// with every rumble bit clear, so the motors stop. A DualShock 4
        /// frame never is.</summary>
        internal static bool SonyRumbleReleased(bool dualSense, bool frameValid, bool motorsValid)
            => dualSense && frameValid && !motorsValid;

        /// <summary>The motors a decoded report sets. A pad with one motor
        /// has one of the two fields: HIDMaestro decodes leftMotor alone for a
        /// Joy-Con (L) and an N64 pad and rightMotor alone for a Joy-Con (R).
        /// The motor the pad does not have stays 0. False when the report sets
        /// neither.</summary>
        internal static bool TryDecodedMotors(IReadOnlyDictionary<string, object> fields, out byte left, out byte right)
        {
            left = right = 0;
            if (fields == null) return false;
            bool hasLeft = fields.TryGetValue("leftMotor", out var leftObj) && leftObj is byte;
            bool hasRight = fields.TryGetValue("rightMotor", out var rightObj) && rightObj is byte;
            if (hasLeft) left = (byte)leftObj;
            if (hasRight) right = (byte)rightObj;
            return hasLeft || hasRight;
        }

        /// <summary>The motors a DualShock 3 output report sets, decoded by
        /// both DualShock 3 (SIXAXIS) profiles at the bytes hid-sony's
        /// struct sixaxis_rumble names: rightMotorOn is the small
        /// (high-frequency) motor, on or off, and leftMotorForce the large
        /// (low-frequency) motor, 0 to 255. SDL's PS3 driver writes the same
        /// two bytes (SDL_hidapi_ps3.c HIDAPI_DriverPS3_UpdateEffects:
        /// rumble_right ? 1 : 0, then rumble_left). The report has no
        /// validity flags. Both hosts send the whole report, motors
        /// included, with every LED change, so a full-length frame is the
        /// current motor state, and a stop is a frame with both motors
        /// off.</summary>
        internal static bool TryDualShock3Motors(IReadOnlyDictionary<string, object> fields,
            int rawLength, int declaredSize, out ushort large, out ushort small)
        {
            large = small = 0;
            if (fields == null || declaredSize <= 0 || rawLength < declaredSize) return false;
            if (!fields.TryGetValue("leftMotorForce", out var forceObj) || forceObj is not byte force) return false;
            if (!fields.TryGetValue("rightMotorOn", out var onObj) || onObj is not byte on) return false;
            large = (ushort)(force * 257);
            small = on != 0 ? ushort.MaxValue : (ushort)0;
            return true;
        }

        /// <summary>Whether a decoded motor pair may land in
        /// VibrationStates: Sony profiles require the full trust gate; any
        /// other vendor (Switch Pro's synthesized decode, future flag-less
        /// profiles) keeps unconditional trust, because the validity-flag
        /// semantics are Sony's.</summary>
        internal static bool MotorWriteAllowed(ushort vendorId, bool sonyMotorsValid)
            => vendorId != SonyVid || sonyMotorsValid;

        /// <summary>True when the descriptor declares a HID PID FFB block.
        /// Detected by the canonical opening signature
        /// <c>05 0F 09 21 A1 02</c> — Usage Page (Physical Interface),
        /// Usage (Set Effect Report), Collection (Logical) — which begins
        /// <see cref="HidDescriptorBuilder.MinimumViablePidFfbBlock"/>. The
        /// Physical Interface usage page (0x0F) is reserved for PID and
        /// doesn't appear in non-FFB controller descriptors, so the leading
        /// pair alone would suffice; matching three bytes deeper just makes
        /// false positives from coincidental byte sequences impossible.
        /// Returns false when the descriptor hex is empty/null.</summary>
        internal static bool DescriptorHasPidFfbBlock(string descriptorHex)
        {
            if (string.IsNullOrEmpty(descriptorHex)) return false;
            // Detect the PID FFB Set Effect Report Collection signature:
            //   09 21        Usage (Set Effect Report)            -- PID 0x21
            //   A1 02        Collection (Logical)
            // Every HID PID FFB descriptor — synthetic or hand-authored —
            // emits this collection inside the PID Usage Page. Matching
            // it directly also catches descriptors that declare Usage
            // Page 0x0F once at the top of their PID block and then have
            // intervening C0 end-collections before each sub-report
            // (SideWinder Force Feedback 2 is the canonical case: the
            // earlier check for the literal "050f0921a102" sequence
            // wanted Usage Page directly adjacent to the Set Effect
            // collection, which AddPidFfbBlock-built profiles satisfy
            // but hand-authored ones don't). False-positive risk is
            // negligible — Usage 0x21 with a Logical Collection has no
            // common meaning outside the PID page.
            return descriptorHex.IndexOf("0921a102", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static HMHat MapHat(ushort xinputButtons)
        {
            bool up = (xinputButtons & Gamepad.DPAD_UP) != 0;
            bool down = (xinputButtons & Gamepad.DPAD_DOWN) != 0;
            bool left = (xinputButtons & Gamepad.DPAD_LEFT) != 0;
            bool right = (xinputButtons & Gamepad.DPAD_RIGHT) != 0;

            if (up && right) return HMHat.NorthEast;
            if (up && left) return HMHat.NorthWest;
            if (down && right) return HMHat.SouthEast;
            if (down && left) return HMHat.SouthWest;
            if (up) return HMHat.North;
            if (down) return HMHat.South;
            if (left) return HMHat.West;
            if (right) return HMHat.East;
            return HMHat.None;
        }
    }
}
