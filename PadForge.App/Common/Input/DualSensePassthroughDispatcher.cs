using System;
using System.Buffers;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using PadForge.Common;
using PadForge.Engine;
using PadForge.Engine.Data;

namespace PadForge.Common.Input
{
    /// <summary>
    /// Per-virtual-DualSense-slot dispatcher for game-driven DS5 effect
    /// output reports (Sony Report ID 0x02 USB / 0x31 BT). The HM
    /// <c>OutputReceived</c> callback runs on the polling thread and must
    /// not block; it rents a buffer from <see cref="ArrayPool{T}"/>,
    /// copies the payload, and writes a single channel record. A
    /// dedicated worker Task drains the channel and writes each packet to
    /// every assigned physical DualSense / DualSense Edge over PadForge's
    /// own HID handle, framed for the pad's transport the way SDL3 frames
    /// it (USB report 0x02, Bluetooth report 0x31 with the CRC32 footer).
    ///
    /// <para>It used to hand the packet to <c>SDL_SendGamepadEffect</c>.
    /// SDL's rumble thread sleeps 10 ms after every write
    /// (SDL_hidapi_rumble.c) and merges a new request only into the newest
    /// pending one when the two flag bytes match. GTA V Enhanced writes a
    /// rumble frame (valid_flag0 0x03) and a trigger frame (0x0E) every
    /// 10 ms, so nothing merged, every lane write queued, and the queue
    /// grew by the difference between the lane's 118 writes a second and
    /// the thread's 90. The pad replayed that backlog for seconds after
    /// the game stopped (#434, both transports, direct USB unaffected).</para>
    ///
    /// <para>Why decoupled: games drive adaptive trigger output reports at
    /// 30-60 Hz during sustained input (Returnal sustained-fire is the
    /// canonical example per HIDMaestro's characterization). HM's 64-slot
    /// ring polled at 8 ms absorbs the input cadence fine, but a synchronous
    /// SDL USB write per packet inside the OutputReceived callback can stack
    /// a few ms each, especially over BT, and approach HM's 512 ms stall
    /// threshold under coalesced spikes. The existing rumble path is safe
    /// by accident — its callback only writes scalars into a state buffer
    /// and Step 5's vibrate-push thread does the actual SDL call on its
    /// own cadence. The new pass-through path needs analogous decoupling
    /// explicitly.</para>
    ///
    /// <para>Edge ↔ Standard size routing: when the captured payload comes
    /// from an Edge virtual (63 bytes for USB) and the assigned physical
    /// is a standard DualSense (47-byte report), the Edge tail bytes are
    /// truncated. The frame carries 47 payload bytes on USB and up to 75
    /// on Bluetooth, the cut SDL3 makes. When the captured payload is
    /// from a standard virtual (47 bytes) and the assigned physical is
    /// Edge, the message is forwarded as-is. Edge's report descriptor
    /// declares 63 bytes but tolerates short writes.</para>
    /// </summary>
    internal sealed class DualSensePassthroughDispatcher : IDisposable
    {
        // Sony VID/PIDs we'll forward to.
        private const ushort SonyVid = 0x054C;
        private const ushort PidStandard = 0x0CE6;
        private const ushort PidEdge = 0x0DF2;
        private const int StandardPayloadSize = 47;

        /// <summary>Report ID of the USB effect report, the first byte of
        /// the USB frame <see cref="BuildEffectReport"/> writes. The Bluetooth
        /// frame is report 0x31 and is framed there too.</summary>
        private const byte ReportIdUsbState = 0x02;

        // Feature commands only. They are EVENTS (audio test start and stop,
        // calibration actions) where order and count both matter, so they
        // queue rather than coalesce, and the mode is Wait so a full channel
        // makes TryWrite return FALSE and the producer can return its rented
        // buffer. See the note on the state latch below for why the state
        // lane no longer uses a channel at all.
        private const int ChannelCapacity = 64;

        private readonly Channel<Ds5Effect> _channel;

        // ── The state latch ──
        //
        // Effect payloads are STATE: each one replaces the one before it, so
        // exactly one is ever worth holding. This used to be a 64-deep bounded
        // channel with FullMode.DropWrite, on the stated belief that TryWrite
        // returns false when full so the producer could return its pooled
        // buffer. It does not. Every Drop mode returns TRUE and discards the
        // item silently, so every discarded packet leaked its ArrayPool rental.
        //
        // Measured, not theorised: a trace from a title driving this lane at
        // 18,000 packets per second (#300) showed enq around 18,000 with
        // coalesced plus written around 7,550, and drop=0 with the depth pinned
        // at 64. The missing ~10,500 per second were leaking their buffers, at
        // which point ArrayPool simply allocates more and the GC pays for it.
        //
        // A single slot removes the whole class: the producer folds its payload
        // into whatever is waiting and immediately returns both inputs, so
        // nothing is ever silently dropped and nothing can leak, however fast
        // the game writes.
        private readonly object _latchLock = new();
        private Ds5Effect _latest;
        private bool _hasLatest;
        private readonly SemaphoreSlim _signal = new(0, 1);
        private readonly CancellationTokenSource _cts = new();
        private Task _worker;
        private readonly int _padIndex;
        private volatile bool _disposed;

        /// <summary>Live dispatcher per slot, so the identity writer can ask
        /// whether the pass-through still holds game state on the pad
        /// (IsHoldingState) without a reference to the instance.</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, DualSensePassthroughDispatcher> _bySlot = new();

        /// <summary>True while the slot's pads hold game state that this
        /// pass-through has not yet released. The identity writer suppresses
        /// its 30 Hz lightbar assert for this WHOLE window, not just the
        /// mirror's 1.5 s grace: the pass-through re-asserts the game's
        /// bytes for up to the idle window after the last packet, and two
        /// writers on one bar is the #300 flashing.</summary>
        public static bool IsHoldingState(int padIndex)
            => _bySlot.TryGetValue(padIndex, out var d) && d._drivingState;

        /// <summary>True while this slot's pass-through is holding the
        /// LIGHTBAR specifically: it has forwarded a payload that asserted
        /// the lightbar enable bit, recently enough that the game still owns
        /// the bar.
        ///
        /// <para>This exists because <see cref="IsHoldingState"/> is the
        /// wrong question for the bar and answering it that way was a
        /// shipped regression (#334). That flag latches on ANY forwarded
        /// effect payload: adaptive triggers, rumble, audio, player LED.
        /// A host that drives triggers and never touches the bar therefore
        /// held it for the whole 15 s idle window, the identity writer
        /// suppressed its own lightbar enable for exactly as long, and the
        /// pad sat on its firmware default blue while the Lighting group did
        /// nothing. The pips and the mic LED kept working the whole time
        /// because they gate through GateMirroredSubsystem instead, which
        /// is what made it read as "only the lightbar is broken".</para>
        ///
        /// <para>The #300 flashing fix is unchanged: a game that really is
        /// driving the bar still stamps this on every bar-asserting packet
        /// and still owns the subsystem for the same window.</para></summary>
        public static bool IsHoldingLightbar(int padIndex)
            => _bySlot.TryGetValue(padIndex, out var d) && d.HoldingLightbar;

        private bool HoldingLightbar
        {
            get
            {
                if (!_drivingState) return false;
                long stamp = System.Threading.Volatile.Read(ref _lightbarDrivenTicks);
                return stamp != 0
                    && Environment.TickCount64 - stamp < SourceIdleReleaseMs;
            }
        }

        /// <param name="triggersAt">When the slot's game last wrote, if the
        /// pads take a trigger effect of it that this lane does not forward,
        /// as they do after a reorder. The lane ends that effect the way it
        /// ends one it has forwarded. 0 for none.</param>
        public DualSensePassthroughDispatcher(int padIndex, long triggersAt = 0)
        {
            _padIndex = padIndex;
            _lastSourcePacketTicks = triggersAt;
            _drivingState = triggersAt != 0;
            _bySlot[padIndex] = this;
            _channel = Channel.CreateBounded<Ds5Effect>(new BoundedChannelOptions(ChannelCapacity)
            {
                // Wait, so TryWrite reports a full channel instead of eating
                // the item: the producer needs that answer to return its
                // rented buffer.
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false,
            });
        }

        /// <summary>Starts the background worker. Idempotent: a second call
        /// is a no-op.</summary>
        public void Start()
        {
            if (_worker != null) return;
            _worker = Task.Run(() => DispatchLoopAsync(_cts.Token));
        }

        // ── Effect-lane heartbeat (PADFORGE_DIAG only) ──
        //
        // The field reports this exists for: adaptive triggers keep acting
        // after the game closes, and the lag grows over a session. Both are
        // invisible from the outside, because a stuck trigger and a trigger
        // being re-written every tick feel similar and neither says who is
        // writing. One line per second answers it directly.
        //
        //   enq       packets the GAME produced this second. 0 means the game
        //             stopped writing, which is the whole question after exit.
        //   drop      enqueues refused because the channel was full. Sustained
        //             drops mean the pad cannot keep up with the game.
        //   wr        packets actually written to the physical pad.
        //   depth     packets still queued right now. A depth that climbs and
        //             stays high IS the growing delay, measured rather than
        //             inferred.
        //   wmax      worst single write in ms this second. A Bluetooth link
        //             under audio load shows up here first.
        //   sinceEnq  ms since the last game packet. The decisive field after
        //             a game exits: if wr keeps counting while sinceEnq climbs,
        //             the backlog is still draining; if BOTH are quiet and the
        //             pad still moves, the writer is somewhere else entirely
        //             (UserEffectsDispatcher's own 30 Hz effect pass), which is
        //             a different bug from this lane.
        //   coal      packets merged into a frame that was already waiting.
        //   dup       of those, packets that repeated this lane's last write.
        private long _hbEnq, _hbDrop, _hbWr, _hbLastLog, _hbLastEnqTicks, _hbCoalesced, _hbDup;
        private double _hbWorstWriteMs;

        // Floor on the gap between forwarded state packets, so the
        // pad's link sees a bounded rate no matter how fast the game writes.
        // (Family explainer for BOTH floors below.)
        //
        // Every payload on this lane is STATE, not an event: a trigger
        // program, a lightbar color, rumble levels. Frames that arrive inside
        // one interval are merged, not dropped, so sending the merged frame at
        // a cap leaves the pad in the state all of them would have left it in,
        // and 8 ms is far finer than any of it is perceived at.
        //
        // What it prevents: this dispatcher forwarded one packet per
        // packet the game wrote, and the design assumption written at the top
        // of this file is 30-60 Hz. A title that writes faster than the
        // physical link can carry does not back up in our channel, which
        // drains into SDL quickly. It backs up BELOW us in the OS Bluetooth
        // write path, which is deep enough to hold a minute and keeps
        // draining after the game exits. That is a growing delay no buffer of
        // ours can bound, reported on GTA V Enhanced (#300) while three other
        // titles showed nothing. Capping the outgoing rate removes the
        // mechanism instead of trying to size a queue against it.
        //
        // Games inside the documented cadence are unaffected: at 60 Hz
        // packets arrive ~16 ms apart, so every one is sent the moment it
        // arrives and nothing is ever coalesced.
        /// <summary>Bluetooth floor. A DualSense BT link delivers on its
        /// connection interval, so writing faster than this does not reach the
        /// pad sooner, it queues below us. That queue is what produced the
        /// original runaway delay, so this stays.
        ///
        /// <para>Measured on the bench (#434, 2026-09-12, a DualSense over
        /// Bluetooth driven with GTA V Enhanced's two-frame pattern): the
        /// lane wrote 117 frames a second at this floor for 8 s and the pad
        /// stopped within 100 ms of the game's zero-motor frame, so the link
        /// carried that rate without a queue forming below. A 16 ms floor
        /// changed nothing about the tail, which came from the frames
        /// themselves, not their rate.</para></summary>
        private const long MinWriteIntervalBtMs = 8;    // 125 Hz

        /// <summary>USB floor. Same as Bluetooth, and the reasoning is the
        /// same for both.
        ///
        /// <para>This was 2 ms, 500 Hz, on the grounds that the field trace
        /// measured each write at 0.0 to 0.3 ms so a finer floor cost nothing.
        /// That inference was wrong. wmax times the CALL, and a buffered write
        /// returns the moment the driver accepts it, so it cannot see a queue
        /// forming below us. Writing faster than the pad drains simply moves
        /// the backlog somewhere this process cannot measure, which is exactly
        /// the unbounded growing delay Jobima1st kept reporting on USB and
        /// never on Bluetooth (#300). Every lane PadForge instruments read
        /// clean while he watched it get worse: depth 1, wmax 0.1, poll 1000
        /// Hz. Since #434 the lane writes the pad over its own handle and
        /// waits for the completion, so wmax is the physical write, and the
        /// SDL rumble queue that hid a backlog of its own is out of the
        /// path. The floor stays for the link's sake.</para>
        ///
        /// <para>The reference settles the rate. DualSenseY-v2 drives adaptive
        /// triggers, haptics and the lightbar on a physical DualSense from a
        /// 10 ms loop, 100 writes a second (source/application.cpp:239). It is
        /// the same implementation the fifteen-second release window came
        /// from. 8 ms is inside that, and it is the rate the same reporter
        /// calls perfect on Bluetooth, so it is the one cadence in this whole
        /// thread with a good result attached to it.</para></summary>
        private const long MinWriteIntervalUsbMs = 8;   // 125 Hz

        private long _lastWriteTicks;

        // ── Releasing the pad when the game goes away ──
        //
        // A physical DualSense holds its effect state in firmware. An adaptive
        // trigger program stays loaded until something loads a different one,
        // with no timeout in the hardware, so when a game exits mid-effect the
        // trigger it left behind is still there. Two reporters hit this in #300
        // (haptics and triggers "keep running" after closing the game, and the
        // trigger click audible after exit).
        //
        // Nothing in the chain announces a departure. The virtual bus drivers
        // do not carry it: ViGEmClient's only notifications are output reports
        // (Client.h, EVT_VIGEM_X360_NOTIFICATION / EVT_VIGEM_DS4_NOTIFICATION),
        // and VIIPER exposes nothing equivalent either. So every tool that
        // forwards effect state to real hardware answers this the same way,
        // with a staleness window.
        //
        // The proven reference is DualSenseY-v2, which takes trigger and haptic
        // instructions from a game over the DSX protocol and writes them to a
        // physical DualSense, i.e. exactly this job. Its rule is
        // source/udp.cpp:326, UDP::IsActive():
        //
        //     steady_clock::now() - m_LastUpdate <= seconds(15)
        //
        // Fifteen seconds of silence and the driving app is treated as gone.
        // That number is adopted here rather than invented.
        //
        // Why not shorter, which is the trap this walked into once already: a
        // game can set a trigger program at level load and never rewrite it
        // while the player keeps playing. Releasing on a short window takes the
        // trigger away from a game that is still running. PadForge did assert
        // over a 1500 ms grace once and it cost the mic LED and the adaptive
        // triggers on hardware, 2026-08-01. Fifteen seconds is an order of
        // magnitude clear of that, and this emits ONE frame instead of
        // asserting continuously, so a game that comes back simply wins.
        private const long SourceIdleReleaseMs = 15_000;

        /// <summary>Tick of the last packet from the game, 0 before the first.
        /// Written by producer threads, read by the worker.</summary>
        private long _lastSourcePacketTicks;

        /// <summary>Whether the pads hold what a game has set since the last
        /// release: a payload of it was forwarded, or a trigger effect of it
        /// came along in a reorder. Without it an idle lane would re-release
        /// forever, and a session where the game never wrote would release
        /// something it never took. The worker's alone while it runs.</summary>
        private volatile bool _drivingState;

        /// <summary>TickCount64 of the last forwarded payload that asserted
        /// the lightbar enable bit (validFlag1 bit 2). 0 = the lane has
        /// never driven the bar. Read through <see cref="HoldingLightbar"/>;
        /// see the note there for why "is the lane busy" is not a usable
        /// answer for this subsystem.</summary>
        private long _lightbarDrivenTicks;

        /// <summary>valid_flag0 bits 2 and 3: the right and left adaptive
        /// trigger blocks. Confirmed against dualsense-tester, whose trigger
        /// update sets exactly these two
        /// (src/router/DualSense/views/OutputPanel.vue:230).</summary>
        private const byte TriggerEffectValidBits = 0x0C;

        /// <summary>Offsets of the two trigger MODE bytes in the report-ID
        /// stripped payload. Triple-confirmed: the SDL3 fork's
        /// DS5EffectsState_t (rgucRightTriggerEffect at 10,
        /// rgucLeftTriggerEffect at 21, SDL_hidapi_ps5.c:177 at 50bbb8d7b4) and
        /// dualsense-tester's field order (adaptiveTriggerRightMode 10,
        /// adaptiveTriggerLeftMode 21, outputStruct.ts).</summary>
        private const int RightTriggerModeOffset = 10;
        private const int LeftTriggerModeOffset = 21;

        /// <summary>The pads that a frame of this lane left a trigger effect on,
        /// and which of the two, by their bits in valid_flag0. The release above
        /// goes to the slot's pads, and one of these may have left the slot. Locked
        /// on itself: the worker notes its frames here, and the release at the
        /// program's end takes them (<see cref="TakeTriggersOn"/>).</summary>
        private readonly Dictionary<Guid, (DualSenseTarget Pad, byte On)> _triggersOn = new();

        /// <summary>Whether a pad has left the slot since the worker's last
        /// look.</summary>
        private volatile bool _padLeft;

        /// <summary>A pass of the slot found a pad gone from it. The worker looks
        /// whether that pad has a game's trigger effect on
        /// (<see cref="LetGoOfPadsThatLeft"/>).</summary>
        internal static void NotePadLeft(int padIndex)
        {
            if (!_bySlot.TryGetValue(padIndex, out var d) || d._disposed) return;
            d._padLeft = true;
            if (d._signal.CurrentCount == 0)
            {
                try { d._signal.Release(); } catch (SemaphoreFullException) { } catch (ObjectDisposedException) { }
            }
        }

        /// <summary>Notes what a frame says to a pad's triggers.</summary>
        private void NoteTriggers(in DualSenseTarget target, ReadOnlySpan<byte> payload)
        {
            if ((payload[0] & TriggerEffectValidBits) == 0) return;
            lock (_triggersOn)
            {
                _triggersOn.TryGetValue(target.DeviceGuid, out var was);
                byte on = Ds5EffectSynthesizer.TriggersOnAfter(was.On, payload[0],
                    payload[RightTriggerModeOffset], payload[LeftTriggerModeOffset]);
                if (on == 0) _triggersOn.Remove(target.DeviceGuid);
                else _triggersOn[target.DeviceGuid] = (target, on);
            }
        }

        /// <summary>Ends the game's trigger effects on the pads that left the
        /// slot with one on. Nobody else knows of them: the slot's passes do not
        /// write a game's effect to a pad this lane writes, unless one runs in its
        /// grace window.</summary>
        private void LetGoOfPadsThatLeft() => LetGoOf(device => !IsPassthroughTarget(_padIndex, device));

        /// <summary>Ends them on the pads this lane's slot does not write, for a
        /// lane whose slot another controller takes. The first pass of that
        /// controller's says everything to the pads its slot writes. One that
        /// stands on a lower slot too gets nothing from it.</summary>
        private void LetGoOfPadsAnotherSlotWrites() => LetGoOf(device => !UserEffectsDispatcher.Writes(_padIndex, device));

        private void LetGoOf(Func<Guid, bool> ends)
        {
            foreach (var (device, pad, on) in TriggersOn())
            {
                if (!ends(device)) continue;
                lock (_triggersOn) _triggersOn.Remove(device);
                UserEffectsDispatcher.EndLaneTriggers(device, pad.DevicePath, pad.IsEdge ? PidEdge : PidStandard, on);
            }
        }

        private List<(Guid Device, DualSenseTarget Pad, byte On)> TriggersOn()
        {
            var on = new List<(Guid, DualSenseTarget, byte)>();
            lock (_triggersOn)
                foreach (var (device, (pad, bits)) in _triggersOn) on.Add((device, pad, bits));
            return on;
        }

        /// <summary>The program lets go of every pad while the lanes run. Each
        /// pad with a game's trigger effect on goes to the caller, which ends it,
        /// and the lanes forget them.</summary>
        internal static void TakeTriggersOn(Action<Guid, string, ushort, byte> end)
        {
            foreach (var lane in _bySlot.Values)
            {
                var on = lane.TriggersOn();
                if (on.Count == 0) continue;
                foreach (var (device, pad, bits) in on)
                {
                    lock (lane._triggersOn) lane._triggersOn.Remove(device);
                    end(device, pad.DevicePath, pad.IsEdge ? PidEdge : PidStandard, bits);
                }
            }
        }

        /// <summary>Whether the pad should be released, given how long the
        /// game's stream has been silent. Pure, so the rule is testable without
        /// a controller or a clock.</summary>
        internal static bool ShouldReleaseIdleSource(
            bool driving, long lastSourcePacketTicks, long nowTicks)
            => driving
               && lastSourcePacketTicks != 0
               && nowTicks - lastSourcePacketTicks >= SourceIdleReleaseMs;

        /// <summary>Builds the release frame: both adaptive triggers set to
        /// mode 0 (off) with zeroed parameters, and NOTHING else claimed.
        ///
        /// <para>Only the trigger valid bits are set, so every other field in
        /// the report is inert. That is deliberate and load bearing. The
        /// lightbar, the player pips, the mic LED and the whole audio surface
        /// are PadForge's own to author, and UserEffectsDispatcher is already
        /// writing them on its Sony pass. A release frame that claimed those
        /// too would fight it. Rumble is left alone for the same reason: it is
        /// already released, because the external override expires after
        /// ExternalSubsystemGraceMs and that pass then writes PadForge's own
        /// zero. The idle release goes out through the same write as a game's
        /// frame, so while that pass claims rumble of its own, the write
        /// carries the claim (<see cref="InjectRumbleClaim"/>). The shutdown
        /// release carries none (<see cref="RumbleClaimForWrite"/>).</para></summary>
        internal static byte[] BuildTriggerReleasePayload(byte[] buffer)
        {
            Array.Clear(buffer, 0, StandardPayloadSize);
            buffer[0] = TriggerEffectValidBits;
            buffer[RightTriggerModeOffset] = 0;   // mode 0 = off
            buffer[LeftTriggerModeOffset] = 0;
            return buffer;
        }

        /// <summary>valid_flag1 bit 2, the lightbar color enable. SDL sets
        /// exactly this bit to author the bar (SDL_hidapi_ps5.c:764 at 50bbb8d7b4,
        /// "Enable LED color").</summary>
        private const byte LightbarValidBit = 0x04;

        /// <summary>Lightbar RGB offsets in the report-ID stripped payload,
        /// from the SDL3 fork's DS5EffectsState_t (ucLedRed 44, ucLedGreen 45,
        /// ucLedBlue 46) and dualsense-tester's field order.</summary>
        private const int LedRedOffset = 44;

        /// <summary>Adds the slot's identity color to a release frame, so a
        /// pad handed back on shutdown carries PadForge's own color instead
        /// of whatever the game left.
        ///
        /// <para>The idle reclaim in UserEffectsDispatcher needs fifteen
        /// seconds of quiet to re-arm, and closing PadForge is the case where
        /// those seconds never arrive. Measured in the field (#300): the trace
        /// carries LIGHTBAR out ... ledBit=False rgb=48,255,255 right up to
        /// the last line, the game's cyan, ten seconds after it exited and
        /// with the app closing. Same gap the trigger had, one subsystem
        /// over.</para></summary>
        internal static byte[] AddIdentityLightbar(byte[] buffer, byte r, byte g, byte b)
        {
            buffer[1] |= LightbarValidBit;
            buffer[LedRedOffset] = r;
            buffer[LedRedOffset + 1] = g;
            buffer[LedRedOffset + 2] = b;
            return buffer;
        }

        /// <summary>Transport of the targets seen on the last dispatch. Written
        /// by the worker inside DispatchOne, read by the worker when pacing the
        /// next write, so no synchronization is needed.</summary>
        private bool _lastTargetsWereBt = true;

        private long MinWriteIntervalMs => _lastTargetsWereBt
            ? MinWriteIntervalBtMs : MinWriteIntervalUsbMs;

        /// <summary>The payload most recently written by THIS lane. Used only
        /// to recognize a repeat. A repeat is merged into a waiting frame like
        /// any other packet and latched on its own otherwise, so it still
        /// re-asserts the game's state over the 30 Hz pass. See
        /// <see cref="Enqueue"/>.</summary>
        private byte[] _lastSent;
        private int _lastSentLength;

        /// <summary>Whether a payload is byte for byte what this lane most
        /// recently wrote. Pure, so the rule is testable without a controller.
        ///
        /// <para>Note what this does NOT say: it does not say the pad still
        /// holds that payload. This lane is not the pad's only writer.
        /// UserEffectsDispatcher's Sony pass writes the same report to the same
        /// device at 30 Hz whenever it is authoring or mirroring a subsystem,
        /// so between two of our writes the pad's state can be something else
        /// entirely.</para></summary>
        internal static bool IsRepeatOfLastSent(
            ReadOnlySpan<byte> incoming, byte[] lastSent, int lastSentLength)
            => lastSent != null
               && lastSentLength == incoming.Length
               && incoming.SequenceEqual(lastSent.AsSpan(0, lastSentLength));

        /// <summary>Merges two effect payloads the way the pad would apply
        /// them in order, older first, into <paramref name="dest"/>, and
        /// returns the merged length.
        ///
        /// <para>A DS5 output report updates only the subsystems its valid
        /// flags name (valid_flag0 at 0, valid_flag1 at 1, valid_flag2 at 38).
        /// GTA V Enhanced writes its state as two reports back to back every
        /// 10 ms, a rumble frame (0x03 with the motor bytes) and a trigger
        /// frame (0x0E with both trigger blocks and unflagged zero motors),
        /// and direct USB delivers both. A latch that kept only the newest
        /// frame dropped one of the pair, and when the dropped one was the
        /// game's final zero-motor rumble frame the pad never received its
        /// stop (#434). So the newer frame's bytes win everywhere, and every
        /// field the older frame flagged that the newer did not is restored
        /// with its bit, which is the state the pad holds after applying
        /// both. One flag is a mode, not a field: valid_flag0 bit 1
        /// (haptics select) chooses the emulated rumble as the haptic
        /// source for the frame, and a frame without it puts the pad back
        /// on audio haptics, which is how SDL3 stops rumble. Measured on the
        /// bench (#434): a pad left on a frame with bit 0 and a motor value
        /// rumbled for 2.5 s of silence and stopped within 100 ms of the
        /// first frame without bit 1. So bit 1 is the newer frame's, never a
        /// union, and the older frame's motor flag and bytes are restored
        /// only into a frame that still selects rumble. Field map per SDL3
        /// DS5EffectsState_t and Linux hid-playstation
        /// dualsense_output_report_common: valid_flag0 bit 0 motors [2..3]
        /// (valid_flag2 bit 2 gates the same bytes), bit 1 haptics select
        /// (no bytes), bits 2 and 3 the trigger blocks [10..20] and
        /// [21..31], bits 4 to 7 the audio bytes [4..7];
        /// valid_flag1 bit 0 mic LED [8], bit 1 power save [9], bit 2
        /// lightbar [44..46], bit 3 release LEDs (no bytes), bit 4 player
        /// LEDs [43], bit 6 motor power [36] (DS4Windows DualSenseDevice.cs
        /// outputReport[37]), bit 7 audio_flags2 [37]; valid_flag2 bit 0 LED
        /// brightness [42], bit 1 lightbar setup [41]. The Edge tail beyond
        /// byte 46 comes from whichever frame carries it, the newer first.
        /// Pure, so the rule is testable without a controller.</para></summary>
        internal static int MergeEffectPayload(ReadOnlySpan<byte> older, ReadOnlySpan<byte> newer, Span<byte> dest)
        {
            int len = Math.Max(older.Length, newer.Length);
            var d = dest.Slice(0, len);
            d.Clear();
            older.CopyTo(d);
            newer.CopyTo(d);
            if (older.Length == 0 || newer.Length == 0) return len;

            byte o0 = older[0], n0 = newer[0];
            byte keep0 = (byte)(o0 & ~n0);
            bool newerRumbleMode = (n0 & 0x02) != 0;
            bool newerHasMotors = (n0 & 0x01) != 0 || (newer.Length > 38 && (newer[38] & 0x04) != 0);
            bool restoreMotors = newerRumbleMode && !newerHasMotors;
            if ((keep0 & 0x01) != 0 && restoreMotors) Restore(older, d, 2, 2);
            if ((keep0 & 0x04) != 0) Restore(older, d, 10, 11);
            if ((keep0 & 0x08) != 0) Restore(older, d, 21, 11);
            if ((keep0 & 0x10) != 0) Restore(older, d, 4, 1);
            if ((keep0 & 0x20) != 0) Restore(older, d, 5, 1);
            if ((keep0 & 0x40) != 0) Restore(older, d, 6, 1);
            if ((keep0 & 0x80) != 0) Restore(older, d, 7, 1);
            byte merged0 = (byte)(o0 | n0);
            if (!newerRumbleMode) merged0 &= unchecked((byte)~0x02);
            if (!restoreMotors && (n0 & 0x01) == 0) merged0 &= unchecked((byte)~0x01);
            d[0] = merged0;

            if (older.Length > 1 && newer.Length > 1)
            {
                byte o1 = older[1], n1 = newer[1];
                byte keep1 = (byte)(o1 & ~n1);
                if ((keep1 & 0x01) != 0) Restore(older, d, 8, 1);
                if ((keep1 & 0x02) != 0) Restore(older, d, 9, 1);
                if ((keep1 & 0x04) != 0) Restore(older, d, 44, 3);
                if ((keep1 & 0x10) != 0) Restore(older, d, 43, 1);
                if ((keep1 & 0x40) != 0) Restore(older, d, 36, 1);
                if ((keep1 & 0x80) != 0) Restore(older, d, 37, 1);
                d[1] = (byte)(o1 | n1);
            }

            if (older.Length > 38 && newer.Length > 38)
            {
                byte o2 = older[38], n2 = newer[38];
                byte keep2 = (byte)(o2 & ~n2);
                if ((keep2 & 0x01) != 0) Restore(older, d, 42, 1);
                if ((keep2 & 0x02) != 0) Restore(older, d, 41, 1);
                if ((keep2 & 0x04) != 0 && restoreMotors) Restore(older, d, 2, 2);
                byte merged2 = (byte)(o2 | n2);
                if (!restoreMotors && (n2 & 0x04) == 0) merged2 &= unchecked((byte)~0x04);
                d[38] = merged2;
            }
            return len;
        }

        private static void Restore(ReadOnlySpan<byte> older, Span<byte> dest, int offset, int count)
        {
            if (older.Length < offset + count) return;
            older.Slice(offset, count).CopyTo(dest.Slice(offset, count));
        }

        // ── PadForge's rumble on a pass-through target ──
        //
        // Two writers share this pad: this lane forwarding the game's frames,
        // and UserEffectsDispatcher's 30 Hz pass. While PadForge owns the
        // rumble (macro rumble, audio rumble, steering angle rumble, test
        // rumble, persona haptics as rumble) and the game drives nothing but
        // audio haptics, the pass asserts haptics select with the motors and
        // every game frame forwarded here leaves bit 1 clear. A frame without
        // bit 1 puts the pad back on audio haptics (SDL3 SDL_hidapi_ps5.c
        // HIDAPI_DriverPS5_UpdateEffects, "Leaving emulated rumble bits off
        // will restore audio haptics", pydualsense's output flag notes, duaLib
        // dataStructures.h UseRumbleNotHaptics), and the #434 bench measured
        // the pad stopping within 100 ms of the first such frame. So the
        // rumble alternated with the game's writes. The #300 lesson for the
        // lightbar applies: one state on the wire from both writers. The pass
        // publishes the rumble it asserts per device, and this lane writes
        // that rumble into each forwarded frame that does not select rumble
        // itself. A frame with bit 1 set is the game driving rumble and goes
        // out with the game's, through the pad's own gains
        // (UserEffectsDispatcher.GameRumbleFor). The pass mirrors the same
        // rumble then and publishes nothing.

        /// <summary>How long a published claim stands without a refresh:
        /// three of the dispatcher's 33 ms passes. A pass that stops running
        /// (its timer parked after the stop frame, the device handed to
        /// another slot, the dispatcher disposed) lets its claim lapse instead
        /// of pinning the pad's rumble.</summary>
        internal const long RumbleClaimFreshMs = 100;

        private sealed class RumbleClaimCell { public long Packed; }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, RumbleClaimCell> s_rumbleClaims = new();

        /// <summary>The claim a pass frame carrying <paramref name="rumble"/>
        /// makes on the pass-through lane, packed as validFlag0 rumble bits in
        /// byte 0, the validFlag2 improved emulation bit in byte 1, the right
        /// motor in byte 2 and the left in byte 3, or 0 for no claim. A frame
        /// that mirrors a game's rumble claims nothing, and so does one that
        /// asserts no rumble bit. The stop frame claims nothing either: its
        /// motors are zero, and the game's own frame without bit 1 already
        /// stops emulated rumble, so writing the stop into it would only cut
        /// the game's audio haptics. Pure.</summary>
        internal static long RumbleClaimFor(in Ds5EffectSynthesizer.RumbleState rumble)
        {
            if (rumble.External) return 0L;
            if ((rumble.Flag0Bits & 0x03) == 0 && (rumble.Flag2Bits & 0x04) == 0) return 0L;
            if ((rumble.Right | rumble.Left) == 0) return 0L;
            return (long)(uint)(rumble.Flag0Bits & 0x03)
                | ((long)(rumble.Flag2Bits & 0x04) << 8)
                | ((long)rumble.Right << 16)
                | ((long)rumble.Left << 24);
        }

        /// <summary>Records what the dispatcher's pass asserts for rumble on
        /// <paramref name="device"/> this pass. Called on every pass for every
        /// DualSense the pass writes, so a claim that ends is replaced by
        /// none. Lock-free for the reader.</summary>
        internal static void PublishRumbleClaim(Guid device, in Ds5EffectSynthesizer.RumbleState rumble, long nowMs)
        {
            if (device == Guid.Empty) return;
            long claim = RumbleClaimFor(rumble);
            long packed = claim == 0 ? 0L : claim | ((long)(uint)nowMs << 32);
            var cell = s_rumbleClaims.GetOrAdd(device, static _ => new RumbleClaimCell());
            Volatile.Write(ref cell.Packed, packed);
        }

        /// <summary>The claim published for <paramref name="device"/>, or 0
        /// when there is none or it is older than
        /// <see cref="RumbleClaimFreshMs"/>. Any thread.</summary>
        internal static long CurrentRumbleClaim(Guid device, long nowMs)
        {
            if (!s_rumbleClaims.TryGetValue(device, out var cell)) return 0L;
            return FreshRumbleClaim(Volatile.Read(ref cell.Packed), nowMs);
        }

        /// <summary>The claim this lane writes into a frame for
        /// <paramref name="device"/>: the published one, or none once the lane
        /// is disposed. Disposal's release frame is the lane's last write and
        /// hands the pad back as PadForge closes. A claim from the pass's
        /// final frames would leave PadForge's rumble running on the pad after
        /// it exits, where the release's clear bit 1 stops it.</summary>
        internal long RumbleClaimForWrite(Guid device, long nowMs)
            => _disposed ? 0L : CurrentRumbleClaim(device, nowMs);

        /// <summary>The claim bytes of a published value, or 0 once it is
        /// older than <see cref="RumbleClaimFreshMs"/>. Pure.</summary>
        internal static long FreshRumbleClaim(long packed, long nowMs)
        {
            long claim = packed & 0xFFFFFFFFL;
            if (claim == 0) return 0L;
            uint age = unchecked((uint)nowMs - (uint)(packed >> 32));
            return age <= RumbleClaimFreshMs ? claim : 0L;
        }

        /// <summary>Writes a claim into a report-ID-stripped effect payload
        /// whose valid_flag0 bit 1 is clear: the claim's rumble bits ORed
        /// into byte 0, its improved emulation bit into byte 38 when the
        /// payload reaches it, and its motors at bytes 2 (right) and 3 (left),
        /// the offsets of SDL3's DS5EffectsState_t (ucRumbleRight at 2,
        /// ucRumbleLeft at 3). A payload with bit 1 set is left as it is,
        /// because the game is driving rumble. Returns whether the payload
        /// changed. Pure.</summary>
        internal static bool InjectRumbleClaim(Span<byte> payload, long claim)
        {
            if (claim == 0 || payload.Length < 4) return false;
            if ((payload[0] & 0x02) != 0) return false;
            payload[0] |= (byte)(claim & 0x03);
            if (payload.Length > 38) payload[38] |= (byte)((claim >> 8) & 0x04);
            payload[2] = (byte)(claim >> 16);
            payload[3] = (byte)(claim >> 24);
            return true;
        }

        /// <summary>Forwards one packet and records the write cost.</summary>
        private void WriteOne(in Ds5Effect effect)
        {
            // Record what the pad now holds, so the producer can recognize a
            // repeat of it at the door. Under the latch lock, because the
            // producer reads this on every packet.
            if (!effect.IsFeature)
            {
                lock (_latchLock)
                {
                    if (_lastSent == null || _lastSent.Length < effect.Length)
                        _lastSent = new byte[effect.Length];
                    effect.Buffer.AsSpan(0, effect.Length).CopyTo(_lastSent);
                    _lastSentLength = effect.Length;
                }
            }

            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                DispatchOne(effect);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(effect.Buffer);
            }
            if (!SdlDiagLog.IsMirroring) return;
            Interlocked.Increment(ref _hbWr);
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0)
                        * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if (ms > _hbWorstWriteMs) _hbWorstWriteMs = ms;
        }

        private void HeartbeatNoteEnqueue(bool accepted)
        {
            if (!SdlDiagLog.IsMirroring) return;
            if (accepted) { Interlocked.Increment(ref _hbEnq); Interlocked.Exchange(ref _hbLastEnqTicks, Environment.TickCount64); }
            else Interlocked.Increment(ref _hbDrop);
        }

        private void HeartbeatTick()
        {
            if (!SdlDiagLog.IsMirroring) return;
            long now = Environment.TickCount64;
            if (_hbLastLog == 0) { _hbLastLog = now; return; }
            if (now - _hbLastLog < 1000) return;

            long lastEnq = Interlocked.Read(ref _hbLastEnqTicks);
            // Depth is 0 or 1 by construction now (one state slot), plus
            // whatever vendor commands are queued. It stays in the line as the
            // proof of that: a depth pinned at a queue length was the shape of
            // the leak this replaced.
            int depth = (_hasLatest ? 1 : 0)
                + (_channel.Reader.CanCount ? _channel.Reader.Count : 0);
            SdlDiagLog.WriteLine(
                "DS5EFFECT slot=" + _padIndex
                + " enq=" + Interlocked.Exchange(ref _hbEnq, 0)
                + " drop=" + Interlocked.Exchange(ref _hbDrop, 0)
                + " wr=" + Interlocked.Exchange(ref _hbWr, 0)
                + " coal=" + Interlocked.Exchange(ref _hbCoalesced, 0)
                + " dup=" + Interlocked.Exchange(ref _hbDup, 0)
                + " bt=" + (_lastTargetsWereBt ? 1 : 0)
                + " depth=" + depth
                + " wmax=" + _hbWorstWriteMs.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
                + " sinceEnq=" + (lastEnq == 0 ? -1 : now - lastEnq));
            _hbLastLog = now;
            _hbWorstWriteMs = 0;
        }

        /// <summary>The polling thread enqueues here. Returns immediately
        /// after a buffer rent, a copy and one latch merge, with no blocking
        /// I/O. The state lane has no channel: a payload that arrives while one
        /// waits is merged into it and both inputs go straight back to the
        /// pool, so nothing is dropped and nothing leaks. A disposal that flips
        /// the flag mid-flight is drained by the same method.</summary>
        /// <param name="at">When the frame came, or 0 for now. The dispatcher's
        /// record of the game carries the same time, so this lane's hold on the
        /// bar ends with it, and the pass that finds the record over takes the
        /// bar back (#629).</param>
        public void Enqueue(byte reportId, ReadOnlySpan<byte> payload, long at = 0)
        {
            if (_disposed) return;
            if (payload.IsEmpty) return;
            if (at == 0) at = Environment.TickCount64;

            // The game is alive. Stamped for EVERY packet including repeats,
            // because a repeat still proves someone is writing, and stamped
            // outside the diag gate because the release depends on it.
            Volatile.Write(ref _lastSourcePacketTicks, at);

            // Separately: is the game driving the BAR, or just talking? Only
            // a payload asserting validFlag1 bit 2 hands the lightbar to the
            // pass-through. payload[1] is validFlag1, the same decode
            // UserEffectsDispatcher.NotifyExternalSubsystems uses to mirror
            // the RGB at payload[44..46]. Without this distinction any effect
            // traffic at all took the bar away from the Lighting group (#334).
            if (payload.Length > 1 && (payload[1] & 0x04) != 0)
                Volatile.Write(ref _lightbarDrivenTicks, at);

            // Rent at least payload.Length; ArrayPool may return a larger buffer.
            byte[] buf = ArrayPool<byte>.Shared.Rent(payload.Length);
            payload.CopyTo(buf);

            var effect = new Ds5Effect(buf, payload.Length, reportId, IsFeature: false);
            Ds5Effect superseded = default;
            bool hadSuperseded;
            bool repeat;
            lock (_latchLock)
            {
                // Two reports, one state (#434). GTA V Enhanced writes a
                // rumble frame and a trigger frame back to back every 10 ms,
                // and the pad applies each report's flagged fields only, so
                // the two are one state and direct USB delivers both. This
                // latch used to keep the newest frame alone, which dropped
                // one of every pair and, when the dropped one was the final
                // zero-motor rumble frame, left the pad rumbling with no stop
                // ever sent. A frame that arrives while one waits is now
                // MERGED into it, newer fields winning, older flagged fields
                // surviving, so the written frame is what the pad would hold
                // after both.
                //
                // The two lessons of #300 still hold under merging. A burst of
                // 19,000 repeats a second cannot evict a waiting change: a
                // repeat carries the fields the pad already holds, and merging
                // it into the change leaves the change's fields in place. And
                // a repeat with nothing waiting is latched and written, because
                // this lane is not the pad's only writer: UserEffectsDispatcher
                // writes the same report at 30 Hz while mirroring, and the
                // repeat re-asserts the game's state over it.
                repeat = IsRepeatOfLastSent(buf.AsSpan(0, payload.Length), _lastSent, _lastSentLength);
                hadSuperseded = _hasLatest;
                if (hadSuperseded)
                {
                    superseded = _latest;
                    int mergedLen = Math.Max(_latest.Length, payload.Length);
                    byte[] merged = ArrayPool<byte>.Shared.Rent(mergedLen);
                    MergeEffectPayload(
                        _latest.Buffer.AsSpan(0, _latest.Length),
                        buf.AsSpan(0, payload.Length),
                        merged.AsSpan(0, mergedLen));
                    _latest = new Ds5Effect(merged, mergedLen, reportId, IsFeature: false);
                }
                else
                {
                    _latest = effect;
                    _hasLatest = true;
                }
            }
            if (hadSuperseded)
            {
                // Both inputs of the merge go back to the pool here, the
                // instant they are folded in. A silently dropped item is never
                // handed back to anyone, which is why the channel could not do
                // this.
                ArrayPool<byte>.Shared.Return(superseded.Buffer);
                ArrayPool<byte>.Shared.Return(buf);
                if (SdlDiagLog.IsMirroring)
                {
                    Interlocked.Increment(ref _hbCoalesced);
                    if (repeat) Interlocked.Increment(ref _hbDup);
                }
            }
            // A producer that passed the _disposed check and then latched
            // while Dispose was draining would leak its one rental; drain
            // it ourselves when the flag flipped mid-flight.
            if (_disposed)
            {
                lock (_latchLock)
                {
                    if (_hasLatest)
                    {
                        ArrayPool<byte>.Shared.Return(_latest.Buffer);
                        _hasLatest = false;
                    }
                }
            }
            HeartbeatNoteEnqueue(accepted: true);
            if (_signal.CurrentCount == 0)
            {
                try { _signal.Release(); } catch (SemaphoreFullException) { } catch (ObjectDisposedException) { }
            }
        }

        /// <summary>Enqueues a Sony vendor test command (SetFeature 0x80
        /// body, report-ID-stripped as published by the driver) for
        /// forwarding to the assigned physical DualSenses via
        /// HidD_SetFeature. Same rent-copy-enqueue contract as
        /// <see cref="Enqueue"/>.</summary>
        public void EnqueueFeature(byte reportId, ReadOnlySpan<byte> payload)
        {
            if (_disposed) return;
            if (payload.IsEmpty) return;

            Volatile.Write(ref _lastSourcePacketTicks, Environment.TickCount64);

            byte[] buf = ArrayPool<byte>.Shared.Rent(payload.Length);
            payload.CopyTo(buf);

            var effect = new Ds5Effect(buf, payload.Length, reportId, IsFeature: true);
            if (!_channel.Writer.TryWrite(effect))
            {
                // Full (Wait mode reports it) or completed on a Dispose race.
                ArrayPool<byte>.Shared.Return(buf);
                HeartbeatNoteEnqueue(accepted: false);
                return;
            }
            HeartbeatNoteEnqueue(accepted: true);
            if (_signal.CurrentCount == 0)
            {
                try { _signal.Release(); } catch (SemaphoreFullException) { } catch (ObjectDisposedException) { }
            }
        }

        /// <summary>Suppresses the shutdown trigger/lightbar release for a
        /// dispose that hands the pad to a successor in the same call (the
        /// pad-index migration): the game keeps driving through the
        /// successor, and a release frame mid-stream zeroes the triggers
        /// and stomps the bar with the OLD slot's color until the game's
        /// next write.</summary>
        internal void SkipShutdownRelease() => _skipShutdownRelease = true;
        private volatile bool _skipShutdownRelease;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            // Stop the worker FIRST, then hand the triggers back. The
            // release frame must be the LAST write on this lane: written
            // while the worker still ran, an in-flight game payload (taken
            // from the latch, pacing in Task.Delay) could land AFTER the
            // release and re-load the trigger it had just handed back, with
            // nothing left to release again. Stopping first also keeps the
            // channel's SingleReader contract intact for the drain below.
            try { _channel.Writer.TryComplete(); } catch { }
            try { _cts.Cancel(); } catch { }
            try { _signal.Release(); } catch (SemaphoreFullException) { } catch (ObjectDisposedException) { }
            // The worker may be inside a physical write, which waits up to
            // LaneWriteTimeoutMs for the completion, so give it that plus the
            // pacing delay before the release frame goes out behind it.
            //
            // Whether it actually exited is the release's precondition, and the
            // answer was being thrown away: the bounded wait returns false on a
            // timeout rather than throwing, so a still-running worker read the
            // same as a stopped one. This window is not a bound on the worker
            // either. A canceled raw write drains through an unbounded result
            // call, and the feature write is synchronous, so both can outlast
            // it. Writing the release behind a live worker is exactly the
            // ordering the note above exists to prevent.
            bool workerExited = true;
            try { workerExited = _worker == null || _worker.Wait(TimeSpan.FromMilliseconds(1500)); } catch { }

            // The release itself. The idle release needs fifteen seconds of
            // silence to fire, and PadForge closing is the one case where
            // those seconds never arrive. Jobima1st (#300) closes the app
            // immediately after the game, and reported the pad still
            // acting; the same test passed here only because the tester
            // waited. Whatever the game left loaded then stays loaded
            // forever, because the only thing that would have cleared it
            // just exited.
            if (_drivingState && !_skipShutdownRelease && workerExited)
            {
                _drivingState = false;
                System.Threading.Volatile.Write(ref _lightbarDrivenTicks, 0);
                try
                {
                    byte[] release = ArrayPool<byte>.Shared.Rent(StandardPayloadSize);
                    BuildTriggerReleasePayload(release);

                    // Take the bar back on the way out too. Resolved the same
                    // way the identity writer resolves it, including the
                    // documented padIndex + 1 fallback for a slot that is not
                    // in any group's order list.
                    int playerNumber = SettingsManager.SlotOrders.GetGlobalSlotNumber(_padIndex);
                    if (playerNumber <= 0) playerNumber = _padIndex + 1;
                    var (lr, lg, lb) = PlayerIdentityDefaults.ColorFor(playerNumber);
                    AddIdentityLightbar(release, lr, lg, lb);

                    WriteOne(new Ds5Effect(release, StandardPayloadSize, ReportIdUsbState, IsFeature: false));
                    SdlDiagLog.WriteLine(
                        "DS5EFFECT slot=" + _padIndex + " RELEASE triggers+lightbar (shutdown)");
                }
                catch { /* shutdown must not throw */ }
            }

            // A deleted slot's rows go before its controller does, so the
            // release above found none of its pads. With no release, the pads
            // that the slot's next controller does not write are left.
            if (workerExited)
            {
                try
                {
                    if (_skipShutdownRelease) LetGoOfPadsAnotherSlotWrites();
                    else LetGoOfPadsThatLeft();
                }
                catch { /* shutdown must not throw */ }
            }

            // Hand every rental back. The worker has stopped (or timed
            // out), and the latch holds at most one payload. The
            // OutputReceived subscription must be unsubscribed BEFORE
            // Dispose to stop new enqueues; HMaestroVirtualController owns
            // that ordering.
            lock (_latchLock)
            {
                if (_hasLatest)
                {
                    ArrayPool<byte>.Shared.Return(_latest.Buffer);
                    _hasLatest = false;
                }
            }
            while (_channel.Reader.TryRead(out var leftover))
                ArrayPool<byte>.Shared.Return(leftover.Buffer);

            _bySlot.TryRemove(new System.Collections.Generic.KeyValuePair<int, DualSensePassthroughDispatcher>(_padIndex, this));
            try { _cts.Dispose(); } catch { }
            try { _signal.Dispose(); } catch { }
        }

        [System.Runtime.InteropServices.DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint uPeriod);
        [System.Runtime.InteropServices.DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint uPeriod);

        private async Task DispatchLoopAsync(CancellationToken ct)
        {
            var reader = _channel.Reader;
            // The 1..8 ms Task.Delay pacing runs at the timer's resolution:
            // without this, a session with no controller audio (the only
            // other timeBeginPeriod caller) paces at ~15 ms and the "125 Hz"
            // floor degrades to ~64 Hz, under the reference's 100 Hz.
            bool timerArmed = false;
            try { timerArmed = timeBeginPeriod(1) == 0; } catch { }
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    // Wake on a producer signal, or once a second so the
                    // heartbeat still beats while the game writes nothing. Its
                    // silence then means the WORKER stopped, which is a
                    // different finding from an idle lane.
                    try { await _signal.WaitAsync(1000, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }

                    // Vendor commands first, in order, never coalesced and
                    // never rate limited.
                    while (reader.TryRead(out var feature))
                        WriteOne(feature);

                    // Then the newest state, at most one per
                    // MinWriteIntervalMs. Taking the latch clears it, so a
                    // payload is written exactly once and anything that arrives
                    // while we pace has already displaced its predecessor at
                    // the producer.
                    Ds5Effect pending = default;
                    bool havePending;
                    lock (_latchLock)
                    {
                        havePending = _hasLatest;
                        if (havePending) { pending = _latest; _hasLatest = false; }
                    }

                    if (havePending)
                    {
                        long sinceMs = _lastWriteTicks == 0 ? long.MaxValue
                            : (System.Diagnostics.Stopwatch.GetTimestamp() - _lastWriteTicks)
                              * 1000 / System.Diagnostics.Stopwatch.Frequency;
                        if (sinceMs < MinWriteIntervalMs)
                        {
                            try { await Task.Delay((int)(MinWriteIntervalMs - sinceMs), ct).ConfigureAwait(false); }
                            catch (OperationCanceledException) { ArrayPool<byte>.Shared.Return(pending.Buffer); break; }
                        }
                        WriteOne(pending);
                        _lastWriteTicks = System.Diagnostics.Stopwatch.GetTimestamp();

                        // Set HERE rather than inside WriteOne, which the release
                        // frame also goes through. Latching it there would re-arm
                        // the release the instant it fired and repeat it every
                        // second forever. Only a payload the GAME produced counts
                        // as this lane driving the pad.
                        _drivingState = true;
                    }
                    ReleaseIfSourceIdle();
                    if (_padLeft)
                    {
                        _padLeft = false;
                        LetGoOfPadsThatLeft();
                    }
                    HeartbeatTick();
                }
            }
            catch (OperationCanceledException) { /* Dispose path */ }
            catch (Exception ex)
            {
                // Last-resort guard so a transient SDL error doesn't kill
                // the worker. Per-packet errors are already swallowed in
                // DispatchOne. A worker death here also silently kills the
                // idle release and the heartbeat, so it must at least say
                // so.
                SdlDiagLog.WriteLine("DS5EFFECT slot=" + _padIndex + " worker DIED: " + ex.Message);
            }
            finally
            {
                if (timerArmed) { try { timeEndPeriod(1); } catch { } }
            }
        }

        /// <summary>Hands the adaptive triggers back once the game's stream has
        /// been silent long enough to call it gone. The slot's dispatcher then
        /// puts the pads' own trigger effects back, and ends the game's on a
        /// DualSense on another PC, which is not this lane's to write. Runs on
        /// the worker, which wakes at least once a second even with
        /// nothing arriving, so an idle lane still reaches this.</summary>
        private void ReleaseIfSourceIdle()
        {
            if (_disposed) return;
            if (!ShouldReleaseIdleSource(
                    _drivingState,
                    Volatile.Read(ref _lastSourcePacketTicks),
                    Environment.TickCount64))
                return;

            // Cleared FIRST, so a target resolving to nothing (pad unplugged,
            // slot unassigned) does not leave this retrying every second.
            _drivingState = false;
            // The bar stamp stands down with the lane. Leaving it set would
            // keep the identity writer suppressed past the release that just
            // handed the bar back, which is the same window bug one level in.
            System.Threading.Volatile.Write(ref _lightbarDrivenTicks, 0);

            byte[] buf = ArrayPool<byte>.Shared.Rent(StandardPayloadSize);
            BuildTriggerReleasePayload(buf);

            // Through WriteOne like any other payload, so _lastSent ends up
            // describing the release frame and the pacing accounting stays
            // whole. WriteOne returns the rental.
            WriteOne(new Ds5Effect(buf, StandardPayloadSize, ReportIdUsbState, IsFeature: false));
            _lastWriteTicks = System.Diagnostics.Stopwatch.GetTimestamp();

            SdlDiagLog.WriteLine(
                "DS5EFFECT slot=" + _padIndex + " RELEASE triggers (source idle "
                + SourceIdleReleaseMs + "ms)");
            UserEffectsDispatcher.TriggersHandedBack(_padIndex);
        }

        private void DispatchOne(in Ds5Effect effect)
        {
            // The program has let go of every pad and its message may still
            // stand on the screen, so no game's frame goes out any more. A lane
            // that is disposed writes its own release.
            if (UserEffectsDispatcher.PadsReleased && !_disposed) return;

            // Resolve assigned DualSense physicals on every packet. Lookup
            // is a small linear scan over UserSettings entries with
            // MapTo == padIndex.  Caching via a slot flag is a Commit 1.5
            // optimization if profiling shows it matters.
            var targets = ResolveAssignedDualSenseHandles(_padIndex);
            if (targets == null || targets.Count == 0) return;

            // Pace the NEXT write against the transport actually in use. A
            // mixed set takes the Bluetooth floor, since the slowest link sets
            // the rate the pad set can absorb.
            bool anyBt = false;
            for (int i = 0; i < targets.Count; i++)
                if (targets[i].IsBt) { anyBt = true; break; }
            _lastTargetsWereBt = anyBt;

            // Feature lane: Sony vendor test command (SetFeature 0x80 —
            // firmware sine generator, speaker/headphone routing,
            // calibration actions). SDL_SendGamepadEffect only carries
            // output reports, so these go out via HidD_SetFeature on the
            // device path; BT targets get the 0x53-seeded feature CRC.
            if (effect.IsFeature)
            {
                // Sony vendor audio test (deviceId 6 = AUDIO): while the
                // firmware waveout runs, the tester owns the pad's audio
                // plane — see AudioPassthroughService.SetVendorAudioTest.
                // The routing byte is sticky, so the effects dispatcher
                // must rewrite it NOW (restore on start, re-assert on
                // end); its timer only runs for lightbar animation, hence
                // the explicit dispatch nudge.
                //
                // Activity STARTS on either the route-config command
                // (action 4, BUILTIN_MIC_CALIB_DATA_VERIFY — the reference
                // tester sends it ~20 ms before the tone, which gives the
                // routing restore a head start over the waveout onset) or
                // a WAVEOUT_CTRL on (action 2, param != 0). It ENDS only
                // on WAVEOUT_CTRL off (action 2, param == 0) — or the
                // 60 s expiry for abandoned tests.
                if (effect.Length >= 3 && effect.Buffer[0] == 6
                    && (effect.Buffer[1] == 2 || effect.Buffer[1] == 4))
                {
                    bool testOn = effect.Buffer[1] == 4 || effect.Buffer[2] != 0;
                    foreach (var t in targets)
                    {
                        AudioPassthroughService.SetVendorAudioTest(t.DeviceGuid, testOn);

                        // Replay the tester's most recently MASKED audio
                        // state. The tester mutes the OTHER output before
                        // each waveout (speaker volume 0 for the headphone
                        // test) because the firmware's wave-route latches:
                        // the headphone test's route-config carries
                        // params[2]=0 for the speaker slot and zero means
                        // "unchanged", so after any speaker test the
                        // headphone tone ALSO plays on the speaker — at
                        // whatever volume the pad holds. Our mask had eaten
                        // that mute (and the asserts pinned volume high),
                        // which is exactly the bleed-after-speaker-test the
                        // field trace captured.
                        if (testOn && _maskedAudioStash.TryGetValue(t.DeviceGuid, out var stash))
                        {
                            var replay = new byte[StandardPayloadSize];
                            lock (stash)
                            {
                                replay[0] = stash[0];   // valid_flag0 audio bits (union)
                                replay[1] = stash[1];   // valid_flag1 audio_flags2 bit
                                replay[4] = stash[2];   // headphone volume
                                replay[5] = stash[3];   // speaker volume
                                replay[6] = stash[4];   // mic volume
                                replay[7] = stash[5];   // audio_flags
                                replay[37] = stash[6];  // audio_flags2
                            }
                            try
                            {
                                WriteEffectReport(t, replay, StandardPayloadSize,
                                    RumbleClaimForWrite(t.DeviceGuid, Environment.TickCount64));
                            }
                            catch { }
                        }
                    }
                    UserEffectsDispatcher.NotifySoundRoutingChanged(_padIndex);
                }

                byte[] report = new byte[effect.Length + 1];
                report[0] = effect.ReportId;
                Array.Copy(effect.Buffer, 0, report, 1, effect.Length);
                foreach (var target in targets)
                {
                    if (string.IsNullOrEmpty(target.DevicePath)) continue;
                    try { RawHidOutput.SetFeature(target.DevicePath, report, target.IsBt); }
                    catch { }
                }
                return;
            }

            // Lazily-built copy of the payload with the audio-control
            // surface masked, shared across targets that need it.
            byte[] sanitized = null;

            foreach (var target in targets)
            {
                int forwardLen = effect.Length;

                // Edge → Standard size routing: when our captured payload
                // is the 63-byte Edge form but the target is a 47-byte
                // standard DualSense, truncate.  Edge tail bytes are
                // profile/paddle-specific and meaningless on standard.
                if (target.IsEdge == false && forwardLen > StandardPayloadSize)
                    forwardLen = StandardPayloadSize;

                // Game audio-control bytes forward by default. While
                // PadForge owns the device's audio session (mirror or a
                // sound macro — i.e. an active sink), mask the audio
                // fields so the game's packet can't clobber the speaker
                // routing / volume / pre-gain mid-stream. Triggers,
                // lightbar and LEDs forward untouched either way, and
                // the game gets the pad back when the sink drops.
                byte[] buf = effect.Buffer;
                bool wantsPath = AudioPassthroughService.WantsSpeakerPath(target.DeviceGuid);
                bool hasAudioBits = effect.Length > 7
                    && (((effect.Buffer[0] & 0xF0) != 0) || ((effect.Buffer[1] & 0x80) != 0));
                if (wantsPath)
                {
                    // Stash the audio surface we're about to strip when the
                    // packet actually carries one (any audio valid bit set),
                    // so a vendor-test activation can replay the writer's
                    // intended audio state.
                    if (hasAudioBits)
                    {
                        // ACCUMULATE, don't overwrite: the reference tester
                        // splits one volume update into two packets (vf0 =
                        // 0xA0 carrying the speaker volume, then vf0 = 0x90
                        // carrying the headphone volume). Overwriting kept
                        // only the last packet's valid bits, so the replay
                        // shipped spkVol=0 WITHOUT its valid bit and the
                        // firmware ignored the mute — the cold-start bleed.
                        // Each field updates only when its valid bit is set;
                        // the replay carries the union.
                        var stash = _maskedAudioStash.GetOrAdd(target.DeviceGuid, _ => new byte[7]);
                        lock (stash)
                        {
                            byte vf0 = (byte)(effect.Buffer[0] & 0xF0);
                            byte vf1 = (byte)(effect.Buffer[1] & 0x80);
                            stash[0] |= vf0;
                            stash[1] |= vf1;
                            if ((vf0 & 0x10) != 0) stash[2] = effect.Buffer[4]; // headphone vol
                            if ((vf0 & 0x20) != 0) stash[3] = effect.Buffer[5]; // speaker vol
                            if ((vf0 & 0x40) != 0) stash[4] = effect.Buffer[6]; // mic vol
                            if ((vf0 & 0x80) != 0) stash[5] = effect.Buffer[7]; // audio_flags
                            if (vf1 != 0 && effect.Length > 37) stash[6] = effect.Buffer[37]; // audio_flags2
                        }
                    }

                    if (sanitized == null)
                    {
                        sanitized = new byte[effect.Length];
                        Array.Copy(effect.Buffer, sanitized, effect.Length);
                        MaskAudioControl(sanitized);
                    }
                    buf = sanitized;
                }

                // The game's rumble goes through the pad's own gains. The
                // slot's other pads read the same buffer, so a frame that
                // changes is a copy.
                if (forwardLen >= StandardPayloadSize && RunsAMotor(buf))
                {
                    var (right, left) = UserEffectsDispatcher.GameRumbleFor(_padIndex, target.DeviceGuid, buf[2], buf[3]);
                    if (right != buf[2] || left != buf[3])
                    {
                        buf = buf.AsSpan(0, forwardLen).ToArray();
                        buf[2] = right;
                        buf[3] = left;
                    }
                }

                try
                {
                    // PadForge's rumble on this pad goes into a frame that does
                    // not select rumble itself (see RumbleClaimFreshMs).
                    long claim = RumbleClaimForWrite(target.DeviceGuid, Environment.TickCount64);
                    WriteEffectReport(target, buf, forwardLen, claim);
                }
                catch
                {
                    // Per-packet error. DualSense disconnected mid-write,
                    // path gone stale, etc. Drop and continue.
                }
            }
        }

        internal const int UsbEffectReportSize = 48;
        internal const int BtEffectReportSize = 78;

        /// <summary>Writes one report-ID-stripped effect payload to a physical
        /// pad over PadForge's own HID handle, framed for the pad's transport.
        /// Open-per-write: the shape PlayStationEffectWriter.WriteRaw kept
        /// after a held-open Bluetooth handle made rumble discontinuous on
        /// hardware. <paramref name="rumbleClaim"/> is PadForge's rumble on
        /// the pad (<see cref="CurrentRumbleClaim"/>), written into the
        /// report's copy of the payload and never into the caller's.
        ///
        /// <para>The slot's pads are read once for a frame and written one after
        /// the other, so a pad can leave the slot before its turn. The pass that
        /// finds it gone stops its motors (<see cref="UserEffectsDispatcher"/>),
        /// and this frame lands behind that stop. So a frame that runs a motor
        /// is followed by a look whether the pad is still the slot's, and by a
        /// stop when it is not.</para></summary>
        private void WriteEffectReport(in DualSenseTarget target, byte[] payload, int length, long rumbleClaim)
        {
            if (string.IsNullOrEmpty(target.DevicePath) || payload == null) return;
            if (length > payload.Length) length = payload.Length;
            byte[] report = BuildEffectReport(target.IsBt, payload.AsSpan(0, length), rumbleClaim);
            SendReport(target, report);
            NoteTriggers(target, report.AsSpan(PayloadStart(target.IsBt)));
            bool runs = RunsAMotor(report.AsSpan(PayloadStart(target.IsBt)));
            // The pads were let go while this frame went out.
            if (UserEffectsDispatcher.PadsReleased && !_disposed)
            {
                UserEffectsDispatcher.LetGoBehindALane(target.DeviceGuid, target.DevicePath,
                    target.IsEdge ? PidEdge : PidStandard, motors: runs);
                return;
            }
            if (!runs) return;
            if (IsPassthroughTarget(_padIndex, target.DeviceGuid)) return;
            var stop = new byte[StandardPayloadSize];
            stop[0] = 0x03;
            stop[38] = 0x04;
            SendReport(target, BuildEffectReport(target.IsBt, stop));
        }

        /// <summary>Whether a payload selects rumble, by one of the bits
        /// <see cref="RumbleClaimFor"/> names, with a motor on.</summary>
        private static bool RunsAMotor(ReadOnlySpan<byte> payload)
            => ((payload[0] & 0x03) != 0 || (payload[38] & 0x04) != 0) && (payload[2] | payload[3]) != 0;

        /// <summary>Where the payload starts in a report that
        /// <see cref="BuildEffectReport"/> framed.</summary>
        private static int PayloadStart(bool bluetooth) => bluetooth ? 3 : 1;

        /// <summary>Test seam: stands in for the write of a report. Null in
        /// production.</summary>
        internal static Func<string, byte[], bool> ReportSeam;

        /// <summary>Writes one framed report and logs it after the physical
        /// write with its result, as the pad received it.</summary>
        private static void SendReport(in DualSenseTarget target, byte[] report)
        {
            var seam = ReportSeam;
            bool written = seam != null
                ? seam(target.DevicePath, report)
                : RawHidOutput.WriteOnce(target.DevicePath, report, LaneWriteTimeoutMs);
            int start = PayloadStart(target.IsBt);
            Ds5WriteTrace.Log(written ? "lane" : "lane-fail", report, start, report.Length - start);
        }

        /// <summary>How long one physical write may wait for its completion.
        /// A DualSense completes an output report within a few milliseconds
        /// on USB and within its connection interval on Bluetooth. A stalled
        /// device must not hold the worker, and Dispose, for the writer's
        /// default second.</summary>
        private const int LaneWriteTimeoutMs = 250;

        /// <summary>Frames a DS5 effect payload the way SDL3 does
        /// (SDL_hidapi_ps5.c HIDAPI_DriverPS5_InternalSendJoystickEffect): USB
        /// report 0x02 with 47 payload bytes; Bluetooth report 0x31, tag and
        /// sequence byte 0x00, magic 0x10, up to 75 payload bytes, and the
        /// CRC32 of the 0xA2 header byte plus bytes 0..73 little-endian at
        /// 74..77. A longer payload (the Edge form) is cut where SDL3 cuts
        /// it. A <paramref name="rumbleClaim"/> goes into the report's payload
        /// bytes (<see cref="InjectRumbleClaim"/>) before the CRC is stamped,
        /// so the CRC covers it, and the caller's payload stays as the game
        /// wrote it.</summary>
        internal static byte[] BuildEffectReport(bool bluetooth, ReadOnlySpan<byte> payload, long rumbleClaim = 0)
        {
            if (bluetooth)
            {
                var report = new byte[BtEffectReportSize];
                report[0] = 0x31;
                report[1] = 0x00;
                report[2] = 0x10;
                int n = Math.Min(payload.Length, BtEffectReportSize - 3);
                payload.Slice(0, n).CopyTo(report.AsSpan(3));
                InjectRumbleClaim(report.AsSpan(3, n), rumbleClaim);
                PlayStationEffectWriter.StampSonyBtOutputCrc(report);
                return report;
            }
            var usb = new byte[UsbEffectReportSize];
            usb[0] = ReportIdUsbState;
            int m = Math.Min(payload.Length, UsbEffectReportSize - 1);
            payload.Slice(0, m).CopyTo(usb.AsSpan(1));
            InjectRumbleClaim(usb.AsSpan(1, m), rumbleClaim);
            return usb;
        }

        /// <summary>Clears the audio-control surface of a report-ID-stripped
        /// DS5 effect payload (the 47-byte <c>DS5EffectsState_t</c> form,
        /// common prefix shared by the 63-byte Edge form): valid_flag0 bits
        /// 4-7 (headphone / speaker / mic volume, audio control), the four
        /// volume / audio_flags bytes at [4..7], and the
        /// valid_flag1-bit-7-gated audio_flags2 pre-gain at common+37.
        /// Offsets per dualsensectl's packed output struct — same layout
        /// PlayStationEffectWriter.ApplyAudioControl2 pokes (USB report byte 38 =
        /// payload byte 37).</summary>
        private static void MaskAudioControl(byte[] p)
        {
            if (p.Length < 8) return;
            p[0] &= 0x0F;   // valid_flag0: drop headphone/speaker/mic volume + audio control
            p[1] &= 0x7F;   // valid_flag1: drop audio_flags2 (pre-gain) gate
            p[4] = 0;       // headphone volume
            p[5] = 0;       // speaker volume
            p[6] = 0;       // mic volume
            p[7] = 0;       // audio_flags (output routing)
            if (p.Length > 37) p[37] = 0; // audio_flags2 (speaker pre-gain)
        }

        /// <summary>Returns the SDL gamepad handles for every physical
        /// DualSense / DualSense Edge currently mapped to
        /// <paramref name="padIndex"/>. Returns an empty list when none
        /// are mapped or all are offline.  Uses
        /// <see cref="SettingsManager.UserSettings"/> +
        /// <see cref="SettingsManager.UserDevices"/> as the resolution
        /// path; safe to call from any thread because both collections
        /// guard via SyncRoot internally.</summary>
        private static List<DualSenseTarget> ResolveAssignedDualSenseHandles(int padIndex)
        {
            var settings = SettingsManager.UserSettings;
            var devices = SettingsManager.UserDevices;
            if (settings == null || devices == null) return null;

            // Snapshot the InstanceGuid set under settings' lock.
            var guids = new List<Guid>(4);
            lock (settings.SyncRoot)
            {
                foreach (var us in settings.Items)
                {
                    if (us == null) continue;
                    if (us.MapTo != padIndex) continue;
                    if (us.InstanceGuid == Guid.Empty) continue;
                    guids.Add(us.InstanceGuid);
                }
            }
            if (guids.Count == 0) return null;

            var result = new List<DualSenseTarget>(guids.Count);
            lock (devices.SyncRoot)
            {
                foreach (var ud in devices.Items)
                {
                    if (ud == null || !ud.IsOnline) continue;
                    if (ud.VendorId != SonyVid) continue;
                    bool isStandard = ud.ProdId == PidStandard;
                    bool isEdge = ud.ProdId == PidEdge;
                    if (!isStandard && !isEdge) continue;
                    if (!guids.Contains(ud.InstanceGuid)) continue;

                    IntPtr handle = ud.Device?.GamepadHandle ?? IntPtr.Zero;
                    if (handle == IntPtr.Zero) continue;

                    string path = ud.DevicePath ?? string.Empty;
                    bool isBt = path.IndexOf("{00001124", StringComparison.OrdinalIgnoreCase) >= 0;
                    result.Add(new DualSenseTarget(handle, isEdge, ud.InstanceGuid, path, isBt));
                }
            }
            return result.Count == 0 ? null : result;
        }

        /// <summary>Per-target tuple used during dispatch.  IsEdge gates
        /// the size-routing decision (truncate Edge → Standard); DeviceGuid
        /// keys the audio-session ownership check; DevicePath + IsBt serve
        /// the feature-report lane (HidD_SetFeature + BT CRC).</summary>
        private readonly record struct DualSenseTarget(IntPtr GamepadHandle, bool IsEdge, Guid DeviceGuid, string DevicePath, bool IsBt);

        /// <summary>Channel record carrying a rented buffer plus the
        /// payload length and originating Report ID.  The buffer is owned
        /// by the worker after enqueue; the worker returns it to the
        /// pool after dispatch.  IsFeature routes the packet down the
        /// HidD_SetFeature lane instead of SDL_SendGamepadEffect.</summary>
        private readonly record struct Ds5Effect(byte[] Buffer, int Length, byte ReportId, bool IsFeature);

        /// <summary>Per-target stash of the most recently MASKED audio
        /// surface (valid_flag0 audio bits, valid_flag1 audio_flags2 bit,
        /// volume/audio_flags bytes [4..7], audio_flags2 [37]). The
        /// reference tester writes its audio state — speaker volume 0 for
        /// the headphone test, 85 for the speaker test — ~20 ms BEFORE
        /// the test commands, while the mirror still owns the pad and the
        /// mask strips it. Replaying the stash at test activation hands
        /// the tester exactly the audio state it asked for; without this,
        /// the firmware's cross-output leak plays the headphone tone
        /// through a speaker still sitting at the mirror's volume.</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, byte[]> _maskedAudioStash = new();


        /// <summary>Returns true when the specific device identified by
        /// <paramref name="deviceGuid"/> is a passthrough target for
        /// <paramref name="padIndex"/>. Used by
        /// <c>UserEffectsDispatcher</c>'s Sony pass to zero its own rumble
        /// bytes for this device while a game's rumble is mirrored, and to
        /// stand its lightbar down while this lane holds the bar
        /// (<c>ShouldAssertLightbar</c>), since the game's frames already
        /// reach the device through this lane. Non-DualSense
        /// Sony devices on the same slot (DS4) and non-Sony devices (Xbox via
        /// Step 2) receive rumble normally.</summary>
        public static bool IsPassthroughTarget(int padIndex, Guid deviceGuid)
        {
            if (deviceGuid == Guid.Empty) return false;

            var settings = SettingsManager.UserSettings;
            var devices = SettingsManager.UserDevices;
            if (settings == null || devices == null) return false;

            // Cheap path: must be mapped to the slot.
            bool mapped = false;
            lock (settings.SyncRoot)
            {
                foreach (var us in settings.Items)
                {
                    if (us == null) continue;
                    if (us.MapTo != padIndex) continue;
                    if (us.InstanceGuid != deviceGuid) continue;
                    mapped = true;
                    break;
                }
            }
            if (!mapped) return false;

            lock (devices.SyncRoot)
            {
                foreach (var ud in devices.Items)
                {
                    if (ud == null) continue;
                    if (ud.InstanceGuid != deviceGuid) continue;
                    if (!ud.IsOnline) return false;
                    if (ud.VendorId != SonyVid) return false;
                    // A pad this lane cannot write is not a pass-through target,
                    // however Sony its identifiers are. Since #434 the lane
                    // writes over its own handle, keyed on the device path, and
                    // a peer device lives on another machine: the resolver skips
                    // it and nothing is forwarded. Answering yes here still
                    // zeroed the mirror's rumble bytes, so a remote DualSense
                    // got silence from both writers at once. The relay carries
                    // the mirror's frame for those, and the mirror is then the
                    // only writer, which is the whole reason this predicate
                    // exists.
                    if (RemoteLinkOutputRouter.IsPeerPath(ud.DevicePath)) return false;
                    return ud.ProdId == PidStandard || ud.ProdId == PidEdge;
                }
            }
            return false;
        }
    }
}
