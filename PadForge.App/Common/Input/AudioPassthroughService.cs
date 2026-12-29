using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Concentus;
using Concentus.Enums;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace PadForge.Common.Input
{
    /// <summary>
    /// Issue #83 — per-assigned-device controller audio. Owns one audio sink
    /// per speaker-capable Sony pad (DualSense / Edge / DualShock 4) assigned
    /// to a slot, and feeds each sink from two sources: the slot's macro
    /// sounds (always) and a WASAPI loopback mirror of the system default
    /// output (per-device toggle, <c>DeviceSlotConfig.AudioPassthroughEnabled</c>).
    ///
    /// <para><b>Behavioral reference:</b> DualSenseY-v2's
    /// <c>audioPassthrough.cpp</c> (cloned at <c>..\DualSenseY-v2</c>).
    /// It publishes no license, so it was read for behavior only, and the
    /// C# here is original. The behavior it documents:</para>
    /// <list type="bullet">
    /// <item><b>USB</b> — the pad's USB Audio Class endpoint is found by
    /// Container-ID match (the HID interface and the UAC interface of the
    /// same physical pad share a container). Playback at 48 kHz float,
    /// frames per the reference: channel 0 zeroed, channel 1 carries the
    /// mono program mix (the firmware's speaker tap), remaining channels
    /// (DualSense haptic actuators) zeroed.
    /// (<c>PlaybackDualsenseDataCallback</c> / <c>PlaybackDualshock4DataCallback</c>,
    /// <c>FindDeviceByContainerIdWindows</c>.)</item>
    /// <item><b>Bluetooth</b> — no Windows endpoint exists; audio is sent to
    /// the firmware's speaker stream in Sony BT HID frames: report 0x35
    /// (334 bytes) carrying a 0x11 session header packet and a 0x13 packet
    /// (0x16 would be the headset jack) whose payload is one Opus frame —
    /// 48 kHz stereo, 10 ms, hard CBR 160 kbps so every frame is exactly
    /// 200 bytes — CRC32 tail, one report every ~10.67 ms. Research credit:
    /// egormanga's SAxense (transport/packet grammar,
    /// https://apps.sdore.me/SAxense), u/Idkiamaguy645 (combined notes +
    /// testing), and awalol's dualsense-bt-haptics HeadsetPlayMusic tool
    /// (the speaker recipe).</item>
    /// </list>
    ///
    /// <para>The DS5 dispatcher asserts the firmware speaker output path +
    /// volume in the effect report while a device's sink is active —
    /// <see cref="WantsSpeakerPath"/> / <see cref="TryConsumeSpeakerPathCleared"/>.</para>
    /// </summary>
    internal static partial class AudioPassthroughService
    {
        private const int MaxPads = 16;
        private const int Rate = 48000;

        // Sony speaker-capable pads (mirrors UserEffectsDispatcher).
        private const ushort SonyVid = 0x054C;
        private static readonly ushort[] Ds5Pids = { 0x0CE6, 0x0DF2 };
        private static readonly ushort[] Ds4Pids = { 0x05C4, 0x09CC, 0x0BA0 };

        /// <summary>Whether a DualShock 4 has audio on the link it is on.
        /// Bluetooth always does (SBC over report 0x17). On USB the second
        /// model (0x09CC, CUH-ZCT2) presents a USB headset, 2-channel 32 kHz
        /// out and a 1-channel 16 kHz microphone (the CUH-ZCT2E descriptor
        /// dump in DJm00n/ControllersInfo, HIDMaestro's
        /// dualshock-4-v2-composite profile), and Sony's wireless adapter
        /// (0x0BA0) presents an audio device of its own. The USB sink finds
        /// either endpoint by its container, as it finds a DualSense's, and
        /// feature report 0xE0 sends it to the headset, the speaker or both
        /// (#546, <see cref="Ds4UsbAudio"/>). Sony's own release for the
        /// CUH-ZCT2 lists "USB HID Class, USB Audio Class" as new, and the
        /// first model (0x05C4) has no USB audio.</summary>
        internal static bool Ds4HasAudio(ushort productId, bool isBluetooth)
            => isBluetooth || productId is 0x09CC or 0x0BA0;

        /// <summary>A DualShock 4's link as the owner tells a peer, by the path
        /// test its own sink makes. Null for every other device.</summary>
        internal static bool? Ds4LinkToShare(Engine.Data.UserDevice ud)
            => ud.VendorId == SonyVid && Ds4Pids.Contains((ushort)ud.ProdId)
                ? (ud.DevicePath ?? "").IndexOf("{00001124", StringComparison.OrdinalIgnoreCase) >= 0
                : null;

        /// <summary>Whether a DualShock 4's row counts as on Bluetooth: its path
        /// says on this PC, and its owner says for a peer's copy. An owner that
        /// says nothing reads as wired, which is what a peer:// path read as
        /// before owners said.</summary>
        internal static bool Ds4LinkIsBluetooth(Engine.Data.UserDevice ud)
            => ud.Device is Engine.RemoteLink.RemotePeerDevice peer
                ? peer.OwnerOnBluetooth == true
                : (ud.DevicePath ?? "").IndexOf("{00001124", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>A peer's copy of a DualShock 4 whose owner says it is on a
        /// cable, on a model with no USB audio. Sound shipped to it plays
        /// nowhere, so it takes no sink, like the pad on the owner's own PC. An
        /// owner that says nothing keeps the sink.</summary>
        private static bool PeerDs4HasNoAudio(Engine.Data.UserDevice ud)
            => ud.Device is Engine.RemoteLink.RemotePeerDevice { OwnerOnBluetooth: false }
               && Ds4Pids.Contains((ushort)ud.ProdId) && !Ds4HasAudio((ushort)ud.ProdId, false);

        /// <summary>Whether a pad takes the slot's macro sounds: every pad
        /// but a DualShock 4 on USB whose route plays only through the jack
        /// (Headphones (Stereo) or (Mono), <see cref="Ds4UsbAudio"/>) while its
        /// jack has not reported headphones. With nothing plugged in, those
        /// sounds play on the PC, as they would without the pad. A route with
        /// the speaker takes them always (#546).</summary>
        internal static bool TakesMacroSounds(bool usbDs4, int resolvedPath, Guid device)
            => !usbDs4 || !Ds4UsbAudio.IsHeadphoneOnlyPath(resolvedPath)
               || TryGetHeadphoneJack(device) == true;

        // Read under _lock, so it takes the path the sink last resolved
        // (Sink.ResolvedPath), never the provider, which takes settings locks.
        private static bool TakesMacroSounds(Sink s) => TakesMacroSounds(s.UsbDs4, s.ResolvedPath, s.DeviceGuid);

        /// <summary>The slot of a remote-fed sink, on no pad of this PC.</summary>
        private const int RemoteFedSlot = 255;

        // The Output Path a peer's effect report last named for a DualSense of
        // this PC. Firmware holds what the report set, so a remote-fed sink maps
        // its channels to match. A later peer's report replaces it.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, int> _remotePeerPath = new();

        /// <summary>Owner side: reads the output path a peer's DualSense effect
        /// body asserts (valid_flag0 bit 7, the path in bits 4-5 of byte 7, one
        /// below the Output Path value,
        /// <see cref="Ds5EffectSynthesizer.BuildFields"/>). A DualShock 4's body
        /// has no such bytes: its USB route goes as a feature report, and its
        /// Bluetooth one rides the sound stream.</summary>
        internal static void NoteRemoteSonyBody(Guid device, ushort productId, byte[] body)
        {
            if (!Ds5Pids.Contains(productId) || body == null || body.Length < 8 || (body[0] & 0x80) == 0) return;
            NoteRemotePath(device, body[7]);
        }

        /// <summary>The path a peer asserted, from its audio control byte.</summary>
        internal static void NoteRemotePath(Guid device, byte audioControl)
            => _remotePeerPath[device] = ((audioControl >> 4) & 0x03) + 1;

        /// <summary>No peer holds the pad any more, so a remote-fed sink maps
        /// its channels by this PC's own Output Path again.</summary>
        internal static void ForgetRemotePath(Guid device) => _remotePeerPath.TryRemove(device, out _);

        /// <summary>A device's resolved Output Path on a slot, 0 (Automatic)
        /// when nothing answers. A remote-fed sink's is what the peer's reports
        /// named, and the owner's own without one. Never called under
        /// <see cref="_lock"/>.</summary>
        private static int ResolvedPathOf(int slot, Guid device)
        {
            if (slot == RemoteFedSlot && _remotePeerPath.TryGetValue(device, out int peerPath)) return peerPath;
            try { return DeviceAudioOutputPathProvider?.Invoke(slot, device) ?? 0; }
            catch { return 0; }
        }

        private static readonly object _lock = new();

        // ─────────────────────────────────────────────
        //  App wiring
        // ─────────────────────────────────────────────

        /// <summary>Per-slot per-device passthrough config, wired by
        /// InputService against the live DeviceSlotConfig dictionaries:
        /// returns (deviceGuid, passthroughEnabled, mirrorSourceEndpointId)
        /// for a slot. An empty source means the system default device.</summary>
        public static Func<int, IEnumerable<(Guid Device, bool PassthroughOn, string MirrorSource)>> PassthroughConfigProvider { get; set; }

        /// <summary>Per (slot, device) settings for the audio DSP chain
        /// (#347): crossfeed level, EQ enable, encoded band list, preamp,
        /// limiter enable and ceiling, plus the configured output path so the
        /// chain can tell a stereo headphone route from a mono or speaker one.
        /// Read on the worker at reconcile cadence, never per audio frame.</summary>
        public static Func<int, Guid, (int Crossfeed, bool EqOn, string Bands, double PreampDb,
                                       bool LimOn, int Ceiling, int OutputPath,
                                       int CutHz, double FeedDb)?> DspConfigProvider { get; set; }

        // ─────────────────────────────────────────────
        //  Sink model
        // ─────────────────────────────────────────────

        private sealed class Sink
        {
            public Guid DeviceGuid;
            public int Slot;
            public bool IsBt;
            public bool IsDs4;
            /// <summary>A DualShock 4 on USB, a wired second model or a pad on
            /// Sony's adapter, whose route the effects dispatcher sets
            /// (<see cref="Ds4UsbAudio"/>).</summary>
            public bool UsbDs4;

            /// <summary>The device's resolved Output Path as the sink last read
            /// it: the USB render thread per output block, the worker per
            /// reconcile. Macro routing reads it under <see cref="_lock"/>,
            /// where the path provider must not be called.</summary>
            public volatile int ResolvedPath;
            public string HidPath;
            public bool PassthroughOn;

            /// <summary>Endpoint ID this sink's mirror captures; "" = the
            /// system default device (re-resolved every worker pass).</summary>
            public string MirrorSourceId = "";

            /// <summary>Per-device audio DSP (#347). Lives on the Sink for the
            /// same reason the Opus encoder does: its filters carry
            /// per-channel history, and two DualSense on one slot must not
            /// share it. Reconfigured on the worker, read on the render or BT
            /// thread, never rebuilt from the audio path.</summary>
            public readonly MirrorChain Dsp = new();

            /// <summary>The resolved capture feeding this sink's mirror, or
            /// null (mirror off / source unavailable / own endpoint).</summary>
            public CaptureEntry Capture;

            /// <summary>The pad's PnP container (set when the USB transport
            /// is built) — used to keep the loopback mirror from capturing
            /// the pad's own endpoint back into itself.</summary>
            public Guid Container;

            /// <summary>Macro sounds targeted at this sink (48 kHz stereo float).</summary>
            public MixingSampleProvider MacroMixer;
            /// <summary>Macro + optional loopback mirror.</summary>
            public SinkSource Source;

            /// <summary>Remote output relay (#138): this sink renders speaker PCM
            /// arriving over the link from a consumer, not the local loopback+macro
            /// mix. The transport (BT Opus/SBC or USB) is the real local device; only
            /// the PCM source is the network ring.</summary>
            public bool RemoteFed;
            public RemoteAudioRing Remote;

            /// <summary>The USB route the worker last wrote for a remote-fed
            /// DualShock 4 (<see cref="UserEffectsDispatcher.WriteRemoteFedRoute"/>),
            /// -1 for none. A new transport is a pad that may have reset, so it
            /// starts over. Worker only.</summary>
            public int RemoteRoute = -1;

            /// <summary>Consumer side (#138): this pad lives on a peer (HidPath is
            /// "peer://..."). It has NO local device transport — the stream thread's
            /// peer lane pulls <see cref="Source"/>.Read (the same test-tone + macro +
            /// passthrough mix a local pad gets) and ships it to the owner, who
            /// re-renders to the real pad speaker. HidPath is the RemoteLinkOutputRouter
            /// ship key. ShipBuf/ShipCount are the float->s16 carry, stream thread only.</summary>
            public bool IsPeer;
            public byte[] ShipBuf;
            public int ShipCount;

            /// <summary>Last tick the source produced a non-silent sample
            /// (written by <see cref="SinkSource.Read"/>). A DualSense's BT
            /// stream pauses after 2 s of silence so an idle pad's radio
            /// rests. A DualShock 4's keeps streaming silence (#528).</summary>
            public long LastAudibleTicks;

            /// <summary>Set by the BT stream thread on a failed write; the
            /// worker detaches and rebuilds/tears down. Streaming threads
            /// never do transport I/O themselves.</summary>
            public volatile bool TransportFailed;

            // ── DualSense BT lane (Opus over report 0x35) — BT thread only.
            /// <summary>Per-sink Opus encoder for the DS5 BT speaker stream
            /// (created and used only on the BT thread).</summary>
            public IOpusEncoder Ds5OpusEncoder;

            /// <summary>Per-sink DS5 BT audio sequence tag (report byte 1 high
            /// nibble) and 0x11-header rolling packet counter. These were global,
            /// so a second DualSense made each firmware see a sequence jumping by
            /// two and drop/garble the audio. One counter pair per pad keeps every
            /// stream monotonic (BT thread only).</summary>
            public int Ds5Seq;
            public byte Ds5PktCounter;

            // History: the haptic stream had its OWN counter pair here, on
            // the theory that the firmware tracks a sequence per report id.
            // It does not: both 0x32 and 0x35 carry the packet 0x11 audio
            // SESSION header, and the device tracks that one session, so two
            // counters feeding it made the session's counter jump back and
            // forth whenever both streams were live. That is discussion #300
            // (speaker and haptics could not start together). The precedent
            // cited for splitting them was dualsense-bt-haptics running a
            // counter for 0x32 beside one for 0x31, but 0x31 is the input
            // state report and carries no 0x11 header, so it was never the
            // analogous case. Both lanes now share Ds5Seq / Ds5PktCounter
            // above, and a tick that has both sends ONE combined report.
            /// <summary>Last tick the decimated haptic block held signal; the
            /// 0x32 stream idles after 2 s of silence like the speaker lane,
            /// instead of interleaving zero-payload reports forever.</summary>
            public long Ds5HapticAudibleTicks;
            // Mirror underrun bookkeeping and the adaptive cushion
            // (#325). BT tick thread only, like every counter here: the
            // mirror read, the trim, and the heartbeat all run on it.
            public int MirrorUnderruns;        // short-read events since last heartbeat
            public int MirrorZeroFillFrames;   // zero-filled frames since last heartbeat
            public int MirrorLagTarget = BtTargetLag;
            public long MirrorCleanSinceTicks;   // silent-second decay timer (Read's silent branch)

            /// <summary>BT mic session state for the persona feed. The
            /// open/close toggle report rides this sink's 0x32 stream (BT
            /// thread only). A rebuilt transport starts a fresh one
            /// (DetachTransport_NoLock).</summary>
            public Ds5MicSession Ds5Mic = new();

            // ── DualShock 4 BT lane (SBC over report 0x17) — BT thread only.
            /// <summary>Clean-room SBC encoder (32 kHz JS/SNR/bitpool 48).</summary>
            public Ds4SbcEncoder Ds4Sbc;
            /// <summary>Resampled 32 kHz s16 interleaved samples awaiting a
            /// full 256-sample encode block.</summary>
            public short[] Ds4Pending;
            public int Ds4PendingCount;
            /// <summary>48→32 kHz linear-resampler phase carry, in input
            /// samples, persisted across ticks so the 3:2 ratio stays exact.</summary>
            public double Ds4ResamplePhase;
            /// <summary>Last input sample pair of the previous tick — the
            /// left interpolation endpoint for output positions that land in
            /// the tick-boundary gap, so the resampler is continuous across
            /// ticks (libsamplerate's stream API gives the reference
            /// implementation this for free).</summary>
            public float Ds4CarryL, Ds4CarryR;
            /// <summary>Encoded 109-byte SBC frames awaiting a 4-frame 0x17
            /// report.</summary>
            public System.Collections.Generic.Queue<byte[]> Ds4Frames;
            /// <summary>The frame arrays the lane reuses: a frame goes back
            /// here once its report copied it, so the 250 frames a second a
            /// DualShock 4 streams, silence included, allocate nothing.</summary>
            public System.Collections.Generic.Stack<byte[]> Ds4FreeFrames;
            /// <summary>One report buffer per size, reused for every report:
            /// the write pool copies a report into its own buffer
            /// (BtWritePool.TrySend).</summary>
            public byte[] Ds4Report4, Ds4Report2;
            /// <summary>16-bit frame counter at report bytes [3..4]; advances
            /// by frames-per-report (DS4AudioStreamer HidAudioRouterWorker).</summary>
            public ushort Ds4FrameCounter;

            // USB
            public IWavePlayer Player;
            public EventHandler<StoppedEventArgs> PlayerStopped;

            // BT
            public IntPtr BtHandle = new IntPtr(-1);
            /// <summary>Fire-and-forget overlapped write pool (created with
            /// the transport on the worker; used on the BT thread).</summary>
            public BtWritePool Tx;
        }

        /// <summary>Non-blocking overlapped HID writes. Each send queues into
        /// the kernel's HID IRP queue and returns immediately — the field
        /// telemetry showed single blocking writes taking a full 16 ms under
        /// link backpressure, stalling the stream loop and starving the ring.
        /// The kernel queue is the jitter buffer; we never wait on the radio.
        /// Eight slots ≈ 80 ms in flight; when all are busy the link is
        /// saturated and the frame is skipped (the stall clamp re-primes).</summary>
        internal sealed class BtWritePool : IDisposable
        {
            private const int Slots = 8;
            private const int OverlappedSize = 32; // x64 OVERLAPPED
            private readonly byte[][] _buf = new byte[Slots][];
            private readonly GCHandle[] _pin = new GCHandle[Slots];
            private readonly IntPtr[] _ev = new IntPtr[Slots];
            private readonly IntPtr[] _ol = new IntPtr[Slots];
            private readonly IntPtr[] _handles = new IntPtr[Slots];
            private readonly Action<IntPtr, IntPtr> _cancel;
            private int _next;
            internal System.Threading.Tasks.Task Cleanup { get; private set; } = System.Threading.Tasks.Task.CompletedTask;

            // TrySend runs on the BT thread, Dispose on the worker: a send
            // already past the sink's Tx null-check could otherwise touch
            // freed events / native OVERLAPPED memory. Uncontended in normal
            // operation, so the cost at ~94 Hz is nanoseconds.
            private readonly object _gate = new();
            private bool _disposed;

            public BtWritePool(int reportSize, Action<IntPtr, IntPtr> cancel = null)
            {
                _cancel = cancel ?? ((handle, overlap) => NativeMethods.CancelIoEx(handle, overlap));
                for (int i = 0; i < Slots; i++)
                {
                    _buf[i] = new byte[reportSize];
                    _pin[i] = GCHandle.Alloc(_buf[i], GCHandleType.Pinned);
                    _ev[i] = NativeMethods.CreateEventW(IntPtr.Zero, true, true, null); // signaled = free
                    _ol[i] = Marshal.AllocHGlobal(OverlappedSize);
                }
            }

            /// <summary>Queues one report. Returns false with
            /// <paramref name="hardFail"/> false when the pool is saturated
            /// (skip the frame), true on an I/O error (tear down).</summary>
            public bool TrySend(IntPtr handle, byte[] report, out bool hardFail)
            {
                hardFail = false;
                lock (_gate)
                {
                    if (_disposed) { hardFail = true; return false; }
                    int s = _next;
                    if (NativeMethods.WaitForSingleObject(_ev[s], 0) != 0)
                        return false; // oldest write still in flight — saturated

                    // Write exactly the report's length — the DS4 lane sends
                    // both 462-byte 0x17 and 270-byte 0x14 reports through a
                    // pool sized for the larger one.
                    int len = Math.Min(report.Length, _buf[s].Length);
                    Buffer.BlockCopy(report, 0, _buf[s], 0, len);
                    NativeMethods.ResetEvent(_ev[s]);
                    for (int o = 0; o < OverlappedSize - 8; o += 8)
                        Marshal.WriteInt64(_ol[s], o, 0);
                    Marshal.WriteIntPtr(_ol[s], 24, _ev[s]);
                    _handles[s] = handle;

                    if (!NativeMethods.WriteFileRaw(handle, _pin[s].AddrOfPinnedObject(),
                            (uint)len, IntPtr.Zero, _ol[s]))
                    {
                        if (Marshal.GetLastWin32Error() != 997 /*ERROR_IO_PENDING*/)
                        {
                            NativeMethods.SetEvent(_ev[s]); // slot stays free
                            hardFail = true;
                            return false;
                        }
                    }
                    _next = (s + 1) % Slots;
                    return true;
                }
            }

            /// <summary>Close send admission, cancel writes from any thread,
            /// and retain each slot until its native completion arrives.</summary>
            public void Dispose()
            {
                lock (_gate)
                {
                    if (_disposed) return;
                    _disposed = true;
                    for (int i = 0; i < Slots; i++)
                    {
                        if (_handles[i] != IntPtr.Zero && _handles[i] != new IntPtr(-1))
                            _cancel(_handles[i], _ol[i]);
                    }
                    var pending = new List<int>();
                    for (int i = 0; i < Slots; i++)
                    {
                        if (_ev[i] == IntPtr.Zero || NativeMethods.WaitForSingleObject(_ev[i], 100) == 0)
                            ReleaseSlot(i);
                        else
                            pending.Add(i);
                    }
                    if (pending.Count > 0)
                        Cleanup = System.Threading.Tasks.Task.Run(() =>
                        {
                            // Handle closure can finish a cancellation after the
                            // bounded drain. Keep storage owned until then.
                            foreach (int slot in pending)
                                if (NativeMethods.WaitForSingleObject(_ev[slot], uint.MaxValue) == 0)
                                    lock (_gate) ReleaseSlot(slot);
                        });
                }
            }

            private void ReleaseSlot(int slot)
            {
                if (_ev[slot] != IntPtr.Zero) NativeMethods.CloseHandle(_ev[slot]);
                _ev[slot] = IntPtr.Zero;
                if (_ol[slot] != IntPtr.Zero) Marshal.FreeHGlobal(_ol[slot]);
                _ol[slot] = IntPtr.Zero;
                if (_pin[slot].IsAllocated) _pin[slot].Free();
                _handles[slot] = IntPtr.Zero;
            }
        }

        private static readonly Dictionary<Guid, Sink> _sinks = new();
        private static Thread _btThread;
        private static Thread _workerThread;
        internal static Action<Thread> AudioWorkerPassCompleted;
        internal static Action<int> AudioRoutingNotified;
        internal static TimeProvider AudioPacingClock = TimeProvider.System;
        internal static Action<bool> AudioPacingBoundary;
        private static bool IsCurrentAudioWorker(Thread worker)
            => _running && ReferenceEquals(System.Threading.Volatile.Read(ref _workerThread), worker);
        private static readonly AutoResetEvent _workSignal = new(false);
        private static volatile bool _running;

        // Speaker-path bookkeeping for the DS5 dispatcher.
        private static readonly HashSet<Guid> _speakerPathCleared = new();

        /// <summary>Previous pass's per-slot "has a live sink" state, so the
        /// reconcile can spot the RISING edge and nudge the effects dispatcher.
        /// Worker-thread only, like the reconcile that owns it.</summary>
        private static readonly bool[] _lastRouted = new bool[MaxPads];

        // ─────────────────────────────────────────────
        //  Loopback captures (one per mirror source, per-sink cursors)
        // ─────────────────────────────────────────────

        private const int RingFrames = Rate / 2; // 0.5 s of 48k stereo

        /// <summary>One running loopback capture and its ring. A sink's
        /// mirror source resolves to one of these; several pads can share
        /// one. The ring array doubles as its own lock object.</summary>
        internal sealed class CaptureEntry
        {
            public string EndpointId;
            public Guid Container;
            public IWaveIn Cap;
            public volatile bool Dead;   // RecordingStopped fired; worker recreates
            public readonly float[] Ring = new float[RingFrames * 2];
            public long Write;           // total frames written (monotonic), under lock(Ring)
        }

        private static readonly Dictionary<string, CaptureEntry> _captures = new(StringComparer.Ordinal);
        internal static Func<string, CaptureEntry> LoopbackCaptureFactory = StartCaptureEntry;

        /// <summary>Worker-only. Maintains one capture per distinct mirror
        /// source among passthrough-enabled sinks. A sink's MirrorSourceId of
        /// "" means "the system default device", re-resolved every pass so a
        /// default change follows automatically (DSY-v2's validate cadence).
        /// Brief locks around state; all COM and capture start/stop happens
        /// unlocked so no other thread ever waits on device I/O.</summary>
        private static void ReconcileCapturesOnWorker(Thread worker)
        {
            List<Sink> mirrors;
            lock (_lock)
            {
                if (!IsCurrentAudioWorker(worker)) return;
                mirrors = _sinks.Values.Where(s => s.PassthroughOn).ToList();
            }

            string defaultId = "";
            try
            {
                using var en0 = new MMDeviceEnumerator();
                using var dd = en0.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                defaultId = dd.ID;
            }
            catch { }

            var wantedIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var s in mirrors)
            {
                string id = string.IsNullOrEmpty(s.MirrorSourceId) ? defaultId : s.MirrorSourceId;
                if (!string.IsNullOrEmpty(id)) wantedIds.Add(id);
            }

            // Detach unwanted / dead captures under the lock, dispose outside.
            var drop = new List<CaptureEntry>();
            lock (_lock)
            {
                if (!IsCurrentAudioWorker(worker)) return;
                foreach (var kv in _captures.ToList())
                {
                    if (wantedIds.Contains(kv.Key) && !kv.Value.Dead) continue;
                    drop.Add(kv.Value);
                    _captures.Remove(kv.Key);
                }
            }
            foreach (var e in drop) StopCaptureEntry(e);

            // Start missing captures (COM + StartRecording, unlocked).
            foreach (var id in wantedIds)
            {
                bool have;
                lock (_lock)
                {
                    if (!IsCurrentAudioWorker(worker)) return;
                    have = _captures.ContainsKey(id);
                }
                if (have) continue;
                var entry = LoopbackCaptureFactory(id);
                if (entry == null) continue;
                bool committed = false;
                lock (_lock)
                {
                    if (IsCurrentAudioWorker(worker) && !_captures.ContainsKey(id)) { _captures[id] = entry; committed = true; }
                }
                if (!committed) StopCaptureEntry(entry);
            }

            // Point each mirror sink at its entry — except a pad's own
            // endpoint, which must never feed back into itself.
            lock (_lock)
            {
                if (!IsCurrentAudioWorker(worker)) return;
                foreach (var s in _sinks.Values)
                {
                    if (!s.PassthroughOn) { s.Capture = null; continue; }
                    string id = string.IsNullOrEmpty(s.MirrorSourceId) ? defaultId : s.MirrorSourceId;
                    _captures.TryGetValue(id, out var entry);
                    if (entry != null && entry.Container != Guid.Empty && entry.Container == s.Container)
                    {
                        entry = null;
                    }
                    s.Capture = entry;
                }
            }
        }

        private static CaptureEntry StartCaptureEntry(string endpointId)
        {
            try
            {
                using var en = new MMDeviceEnumerator();
                using var dev = en.GetDevice(endpointId);
                if (dev.State != DeviceState.Active)
                {
                    return null;
                }
                return CreateCaptureEntry(endpointId, GetEndpointContainerId(dev), new EndpointCapture(dev, loopback: true));
            }
            catch { return null; }
        }

        /// <summary>Takes ownership of a capture and wires its sample callback.
        /// Unsupported formats and failed starts release the capture.</summary>
        internal static CaptureEntry CreateCaptureEntry(string endpointId, Guid container, IWaveIn cap)
        {
            if (cap == null) return null;
            bool started = false;
            try
            {
                if (!CapturePcmFormat.TryCreate(cap.WaveFormat, out var format)) return null;
                var entry = new CaptureEntry { EndpointId = endpointId, Container = container, Cap = cap };
                double step = (double)format.SampleRate / Rate;

                double pos = 0;
                cap.DataAvailable += (s, e) =>
                {
                    // Convert to 48 kHz stereo float and append to the ring.
                    int srcFrames = e.BytesRecorded / format.BlockAlign;
                    if (srcFrames <= 0) return;
                    lock (entry.Ring)
                    {
                        for (; pos < srcFrames; pos += step)
                        {
                            int f = (int)pos;
                            int offset = f * format.BlockAlign;
                            float l = format.Read(e.Buffer, offset);
                            float r = format.Channels > 1 ? format.Read(e.Buffer, offset + format.BytesPerSample) : l;
                            long idx = (entry.Write % RingFrames) * 2;
                            entry.Ring[idx] = l;
                            entry.Ring[idx + 1] = r;
                            entry.Write++;
                        }
                        pos -= srcFrames;
                    }
                };
                cap.RecordingStopped += (s, e) => entry.Dead = true; // worker recreates
                cap.StartRecording();
                started = true;
                return entry;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (!started) { try { cap.Dispose(); } catch { } }
            }
        }

        private static void StopCaptureEntry(CaptureEntry e)
        {
            try { e.Cap?.StopRecording(); } catch { }
            try { e.Cap?.Dispose(); } catch { }
            e.Cap = null;
        }

        /// <summary>Per-sink source: the sink's own macro mixer plus (when
        /// the passthrough toggle is on) this sink's cursor over the shared
        /// loopback ring. 48 kHz stereo float.</summary>
        private sealed class SinkSource : ISampleProvider
        {
            private readonly Sink _sink;
            private long _cursor = -1;
            private CaptureEntry _lastCap; // cursor resets when the source swaps

            /// <summary>Frames the cursor trails the live edge after the last
            /// read, or -1 when the mirror is off. The BT thread reads this to
            /// rate-match its send cadence to the capture clock.</summary>
            public int LoopbackLagFrames = -1;

            /// <summary>Whether the stream was inside the idle gate's 2 s
            /// silence window at the last Read. Computed at the point of use
            /// (#325 audit): the previous design had the BT tick stamp a
            /// suppression flag once per tick, which latched stale across a
            /// BT-to-USB transport flip (the Sink and this SinkSource are
            /// reused; the USB lane's Read runs on the WASAPI render thread
            /// and never re-stamped it), permanently disabling the adaptive
            /// cushion AND its diagnostics on that sink. Deriving it from
            /// LastAudibleTicks here gives every lane the same gate for
            /// free.</summary>
            private bool StreamWasSilent()
                => Environment.TickCount64 - _sink.LastAudibleTicks > 2000;

            /// <summary>Silent recenter (#325 wobble fix): jump the cursor to
            /// exactly the target cushion. Called by the BT tick only while
            /// the stream is inaudible, where a cursor jump discards silence
            /// and costs nothing a listener can hear. This is what keeps the
            /// audible-phase trim at the inaudible clamp: playback starts
            /// from a centered cushion instead of trimming its way there by
            /// pitch bend.
            ///
            /// The jump refuses to skip AUDIBLE content (#325 audit): the
            /// audibility stamp is taken from what the cursor CONSUMED, a
            /// cushion-depth behind the live edge, so the first frames of a
            /// sound can already sit in the skip span while the stamp still
            /// reads silence. The span is scanned before jumping; any real
            /// sample vetoes the move and the audible path handles the
            /// cushion instead.</summary>
            public void RecenterLoopbackCursor(int targetLag)
            {
                var cap = _sink.Capture;
                if (!_sink.PassthroughOn || cap == null) return;
                lock (cap.Ring)
                {
                    _lastCap = cap;
                    long avail = cap.Write;
                    long newCursor = Math.Max(0, avail - targetLag);
                    if (_cursor >= 0 && newCursor > _cursor)
                    {
                        for (long f = _cursor; f < newCursor; f++)
                        {
                            long idx = (f % RingFrames) * 2;
                            if (cap.Ring[idx] > 1e-4f || cap.Ring[idx] < -1e-4f
                                || cap.Ring[idx + 1] > 1e-4f || cap.Ring[idx + 1] < -1e-4f)
                                return;   // audible content in the span: no jump
                        }
                    }
                    _cursor = newCursor;
                    LoopbackLagFrames = (int)(avail - _cursor);
                }
            }

            public SinkSource(Sink sink) { _sink = sink; }

            public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);

            public int Read(float[] buffer, int offset, int count)
            {
                // Remote output relay (#138): a remote-fed sink renders the speaker PCM
                // the consumer shipped over the link, in place of local loopback+macros.
                if (_sink.RemoteFed && _sink.Remote != null)
                {
                    _sink.Remote.ReadFloat(buffer, offset, count);
                    LoopbackLagFrames = -1;
                    for (int i = 0; i < count; i++)
                        if (buffer[offset + i] > 1e-4f || buffer[offset + i] < -1e-4f)
                        { _sink.LastAudibleTicks = Environment.TickCount64; break; }
                    return count;
                }

                // Macro mixer (ReadFully → zeros when idle).
                int read = _sink.MacroMixer.Read(buffer, offset, count);
                for (int i = read; i < count; i++) buffer[offset + i] = 0f;

                var cap = _sink.Capture;
                if (_sink.PassthroughOn && cap != null)
                {
                    // Full scale: the master volume is the macro sounds' level
                    // (SoundMacroService.PlacementVolume), and a DualSense's
                    // firmware speaker volume byte (UserEffectsDispatcher)
                    // carries it for the whole speaker.
                    // While AUDIBLE, the cursor is steered by the BT thread's
                    // trim, never by jumping here (a hard jump drops audio):
                    // this branch resyncs only on a genuine stall (cursor
                    // invalid, ran past the live edge, or a quarter-second
                    // behind). While SILENT, RecenterLoopbackCursor may jump
                    // the cursor outright, after proving the skipped span
                    // holds no audible content.
                    const int CatastropheLag = 12000; // 250 ms @ 48 kHz, above the 100 ms target ceiling
                    int resyncCushion = _sink.MirrorLagTarget;   // land at the tuned depth (#325)
                    lock (cap.Ring)
                    {
                        long avail = cap.Write;
                        if (!ReferenceEquals(cap, _lastCap)) { _cursor = -1; _lastCap = cap; }
                        if (_cursor < 0 || _cursor > avail || avail - _cursor > CatastropheLag)
                            _cursor = Math.Max(0, avail - resyncCushion);
                        int frames = count / 2;
                        int canRead = (int)Math.Min(frames, avail - _cursor);
                        for (int f = 0; f < canRead; f++)
                        {
                            long idx = ((_cursor + f) % RingFrames) * 2;
                            buffer[offset + f * 2] += cap.Ring[idx];
                            buffer[offset + f * 2 + 1] += cap.Ring[idx + 1];
                        }
                        _cursor += canRead;
                        LoopbackLagFrames = (int)(avail - _cursor);
                        bool silent = StreamWasSilent();
                        if (canRead < frames && !silent)
                        {
                            // The ring bottomed out: the shortfall stays
                            // zero-filled, which is an audible gap (#325).
                            // Count it and buy more cushion, so the next
                            // burst of the same size lands in headroom
                            // instead of silence. Only while the stream is
                            // audible: a short read during silence (the
                            // WASAPI ring filling at capture start, or an
                            // idle stretch) loses nothing a listener can
                            // hear, and counting those bought latency whose
                            // later decay re-engaged the trim mid-tone (the
                            // #325 wobble).
                            _sink.MirrorUnderruns++;
                            _sink.MirrorZeroFillFrames += frames - canRead;
                            _sink.MirrorLagTarget = EscalateLagTarget(_sink.MirrorLagTarget);
                        }
                        else if (silent)
                        {
                            // Decay lives HERE, at the one point every lane
                            // passes through (#325 audit): parking it in the
                            // BT tick left USB and peer sinks with a one-way
                            // ratchet to the 100 ms ceiling, since their
                            // reads never ran the tick's silent branch. One
                            // step per silent second; the learned headroom
                            // deliberately persists across short pauses so a
                            // bursty machine does not re-crack after every
                            // gap.
                            long nowDecay = Environment.TickCount64;
                            if (_sink.MirrorCleanSinceTicks == 0) _sink.MirrorCleanSinceTicks = nowDecay;
                            if (nowDecay - _sink.MirrorCleanSinceTicks >= 1000)
                            {
                                _sink.MirrorCleanSinceTicks = nowDecay;
                                _sink.MirrorLagTarget = DecayLagTarget(_sink.MirrorLagTarget);
                            }
                        }
                        else _sink.MirrorCleanSinceTicks = 0;
                    }
                }
                else LoopbackLagFrames = -1;

                // Composite persona speaker mix (HM#39): the PCM the game
                // rendered into the virtual pad's endpoint, additive like
                // the branches above. Gain was applied at ring write from
                // the endpoint's UAC volume/mute, so this is a plain sum.
                if (_personaSpeakerRings.TryGetValue(_sink.DeviceGuid, out var persona))
                    persona.ReadFloatAdd(buffer, offset, count);

                // Controller-audio DSP (#347): crossfeed, parametric EQ and
                // the limiter, applied to the summed mix and BEFORE the
                // transport encodes it. Upstream of Opus on purpose, so the
                // encoder allocates bits to the signal the user actually
                // wants, and so the limiter can protect it from a
                // gain-positive EQ. In place and frame-count preserving, so
                // nothing here can disturb the BT lane's cushion arithmetic.
                var dsp = _sink.Dsp;
                if (dsp != null && dsp.Active)
                    dsp.Process(buffer.AsSpan(offset, count), count / 2);

                // Activity stamp for the BT idle gate: any non-silent sample
                // keeps the stream sending; 2 s of silence pauses it.
                for (int i = 0; i < count; i++)
                {
                    if (buffer[offset + i] > 1e-4f || buffer[offset + i] < -1e-4f)
                    {
                        _sink.LastAudibleTicks = Environment.TickCount64;
                        break;
                    }
                }
                return count;
            }
        }

        /// <summary>Owning slot and device's RESOLVED AudioOutputPath as an
        /// int (DeviceSlotConfig enum: 0 Automatic .. 4 SpeakerOnly), with
        /// Follow Headphone Jack already turned into 1, 4 or 0 by the jack
        /// (InputService.ResolveDeviceAudioOutputPath). Wired by InputService.
        /// A null provider or a throw resolves 0.</summary>
        internal static Func<int, Guid, int> DeviceAudioOutputPathProvider;

        /// <summary>Owning slot and device's configured DualSense BT audio buffer length.
        /// Wired by InputService. A null provider or a throw resolves to
        /// <see cref="Ds5AudioBufferLengthDefault"/>, so a missing wire
        /// cannot change what goes on the wire.</summary>
        internal static Func<int, Guid, int> DeviceAudioBufferLengthProvider;

        /// <summary>The shipped default, and the reference implementation's
        /// own (DS5Dongle src/config.cpp:100 falls back to 48).
        ///
        /// <para>PadForge sent 255 until #314. vlue-c then measured speaker
        /// delay across the range on a DualSense and a DualSense Edge against
        /// both personas: about 223 ms at 255, 161 at 128, 110 at 64, 70 at 32
        /// and 54 at 16, with frequent dropouts appearing at 16 and none
        /// above it. 48 sits inside the 32-to-64 band he found practical AND
        /// is what the reference ships to everyone, which is two independent
        /// reasons rather than a number picked off his graph.</para>
        ///
        /// <para>Anyone whose adapter cannot hold it raises the slider. That
        /// is the whole point of the setting existing.</para></summary>
        internal const byte Ds5AudioBufferLengthDefault = 48;

        /// <summary>What PadForge sent before #314. Kept named so a test can
        /// pin that the old value still works when chosen explicitly.</summary>
        internal const byte Ds5AudioBufferLengthLegacy = 0xFF;

        /// <summary>Floor from the reference implementation, which refuses
        /// anything lower (DS5Dongle src/config.cpp:99).</summary>
        internal const byte Ds5AudioBufferLengthMin = 16;

        /// <summary>Clamps a requested buffer length into the range the
        /// reference accepts. Pure, so the rule is testable without a
        /// controller. Anything unset or out of range resolves to the
        /// default rather than to a corrupt header byte: an out-of-range
        /// value came from a corrupt or hand-edited source, and the
        /// default is the trustworthy answer, not the nearest bound
        /// (contract pinned by PersonaAudioBridgeTests).</summary>
        internal static byte ClampAudioBufferLength(int requested)
            => requested < Ds5AudioBufferLengthMin || requested > 255
               ? Ds5AudioBufferLengthDefault
               : (byte)requested;

        /// <summary>The buffer-length byte to put in this device's packet
        /// 0x11 header.</summary>
        private static byte ResolveAudioBufferLength(int slot, Guid deviceGuid)
        {
            try
            {
                int v = DeviceAudioBufferLengthProvider?.Invoke(slot, deviceGuid)
                        ?? Ds5AudioBufferLengthDefault;
                return ClampAudioBufferLength(v);
            }
            catch { return Ds5AudioBufferLengthDefault; }
        }

        // Last observed headphone-jack state per pad, from the input status
        // byte (duaLib /*53.0*/ PluggedHeadphones), written by the persona
        // readers and by JackWatch over USB or Bluetooth. Absent = never
        // observed. Retained after the reader stops: a stale reading beats
        // flapping the route to Default mid-song.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, bool> s_padJackState = new();

        internal static void NoteHeadphoneJack(Guid pad, bool plugged)
        {
            if (pad != Guid.Empty) s_padJackState[pad] = plugged;
        }

        internal static bool? TryGetHeadphoneJack(Guid pad)
            => s_padJackState.TryGetValue(pad, out var v) ? v : (bool?)null;

        /// <summary>True while a RESOLVED output path carries genuine stereo
        /// to the cups, which is the only route crossfeed belongs on (#347).
        ///
        /// <para>TWO paths qualify, and missing the second one is what made
        /// the whole DSP chain inaudible on a default configuration.
        /// StereoHeadset writes firmware path 0, L_R_X in duaLib's
        /// dataStructures.h line 284: left to the left cup, right to the
        /// right, nothing to the speaker. Automatic writes NOTHING, which
        /// leaves the pad on firmware path 0, the same route. duaLib states
        /// that resting path in its own words at duaLib.cpp line 279, where it
        /// seeds the last-state cache out of range "so the audio path can
        /// reset back to 0 on first write". Nobody has to touch Output Path to
        /// be listening in stereo, and almost nobody does.</para>
        ///
        /// <para>The rest really are mono at the cup: MonoHeadset is L_L_X,
        /// HeadsetAndSpeaker is L_L_R with the headset side mono, SpeakerOnly
        /// is X_X_R.</para>
        ///
        /// <para>Automatic carries one residual and the asymmetry settles it.
        /// A #83 macro speaker block can move the firmware off path 0 while
        /// the config still reads Automatic, so crossfeed can run over a mono
        /// downmix. It is a proven no-op there, which the stays-mono test
        /// pins, and costs four filters a sample. The other way round costs
        /// the feature.</para></summary>
        internal static bool IsStereoHeadphoneRoute(int resolvedPath)
            => resolvedPath == 0 || resolvedPath == 1;

        /// <summary>Resolves a configured AudioOutputPath to the
        /// EFFECTIVE path this frame. FollowHeadphoneJack (5) becomes
        /// StereoHeadset while the jack reads plugged, SpeakerOnly while
        /// it reads unplugged, and Default when no reading exists, so an
        /// unobservable jack degrades to stock behavior instead of
        /// guessing. Every consumer of the path (the dispatcher's
        /// register write, the BT lane pid, the USB channel shaper) MUST
        /// route through this so a plug/unplug switches all three
        /// coherently; the dispatcher's change gating then turns the
        /// transition into the one-shot route re-arm, exactly
        /// DS5_Bridge's bt_rearm_speaker_output_route.</summary>
        internal static int ResolveOutputPath(int configured, Guid device)
        {
            if (configured != 5) return configured;
            bool? jack = TryGetHeadphoneJack(device);
            if (jack == true) return 1;    // StereoHeadset
            if (jack == false) return 4;   // SpeakerOnly
            return 0;                       // unknown: Default
        }

        // ── Headphone-jack observation, independent of the persona lane ─────
        //
        // The jack bit used to be read ONLY by two PersonaFeed-owned threads
        // (the USB jack reader and the BT mic reader). A PersonaFeed exists
        // only when the slot's virtual controller is a composite USB persona,
        // which is to say only when there IS a virtual DualSense. Without one
        // the bit was never observed, TryGetHeadphoneJack returned null,
        // ResolveOutputPath fell through to Default, and the DualSense
        // firmware default routes program audio to the headphones and keeps
        // the internal speaker silent. Follow Headphone Jack therefore did
        // nothing and Mirror System Audio was silent, with no error anywhere.
        //
        // The jack matters exactly when a sink exists, so the sink owns this
        // watch now. The persona readers still run and still call
        // NoteHeadphoneJack; a pad they already cover is skipped rather than
        // given a second reader.
        private sealed class JackWatch
        {
            public System.Threading.Thread Thread;
            public volatile bool Stop;
            public IntPtr Handle = IntPtr.Zero;
            public string Path;
            public bool IsBt;
            /// <summary>A DualShock 4, on Bluetooth (#528) or on USB: its own
            /// report shape.</summary>
            public bool IsDs4;
            /// <summary>The last open failed. Keep the entry until the retry
            /// deadline so repeated reconciliation does not spin up readers.</summary>
            public volatile bool OpenFailed;
            public long RetryAfterTick;
            public bool ReportOpenFailure = true;
            public System.Threading.Tasks.Task Cancellation = System.Threading.Tasks.Task.CompletedTask;
        }

        private const long JackWatchRetryMs = 5000;

        /// <summary>Whether a failed read says the device left or the handle
        /// is no good any more, the errors the Ds3 and PS Move readers end on
        /// (Ds3DirectService and PsMoveDirectService: ERROR_DEVICE_NOT_CONNECTED,
        /// ERROR_FILE_NOT_FOUND, ERROR_INVALID_HANDLE, ERROR_OPERATION_ABORTED).
        /// A reader ends on one, so the next reconcile opens the device again
        /// at whatever node it came back on. Any other failure is waited
        /// out.</summary>
        internal static bool ReadEndsReader(int error)
            => error is NativeMethods.ErrorDeviceNotConnected or NativeMethods.ErrorFileNotFound
                     or NativeMethods.ErrorInvalidHandle or NativeMethods.ErrorOperationAborted;

        /// <summary>A read error a test gives in place of the device's, by
        /// pad: non-zero fails that read with that error.</summary>
        internal static Func<Guid, int> ReadErrorForTest;

        /// <summary>The read's outcome with a test's error laid over it.</summary>
        private static bool ReadOrFault(Guid pad, bool read, ref int error)
        {
            int fault = ReadErrorForTest?.Invoke(pad) ?? 0;
            if (fault == 0) return read;
            error = fault;
            return false;
        }
        private static readonly object _jackLock = new();
        private static readonly Dictionary<Guid, JackWatch> _jackWatch = new();
        internal static Action<Guid, bool, byte[], int> JackWatchReadBoundary;

        /// <summary>True while a persona lane already reads this pad's status
        /// byte, so the sink-owned watch stays out of its way.</summary>
        private static bool PersonaCoversJack(Guid pad)
        {
            foreach (var f in SnapshotPersonaFeeds())
                if (f != null && (f.UsbJackPadGuid == pad || f.BtMicPadGuid == pad))
                    return true;
            return false;
        }

        private static void EnsureJackWatch(Guid pad, string hidPath, bool isBt, bool isDs4 = false)
        {
            if (pad == Guid.Empty || string.IsNullOrEmpty(hidPath)) return;
            if (PersonaCoversJack(pad)) { StopJackWatch(pad); return; }
            lock (_jackLock)
            {
                bool repeatedFailure = false;
                if (_jackWatch.TryGetValue(pad, out var cur))
                {
                    // Keep a healthy reader. A failed open retries after its
                    // deadline. A changed path or transport restarts immediately.
                    if (cur.IsBt == isBt && cur.IsDs4 == isDs4
                        && string.Equals(cur.Path, hidPath, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!cur.OpenFailed || Environment.TickCount64 < cur.RetryAfterTick) return;
                        repeatedFailure = true;
                    }
                    StopJackWatch_NoLock(pad);
                }
                var w = new JackWatch { Path = hidPath, IsBt = isBt, IsDs4 = isDs4, ReportOpenFailure = !repeatedFailure };
                var th = new System.Threading.Thread(() => JackWatchLoop(w, pad))
                { IsBackground = true, Name = "PadForge.JackWatch" };
                w.Thread = th;
                _jackWatch[pad] = w;
                th.Start();
            }
        }

        private static void StopJackWatch(Guid pad)
        {
            lock (_jackLock) StopJackWatch_NoLock(pad);
        }

        private static void StopJackWatch_NoLock(Guid pad)
        {
            if (!_jackWatch.TryGetValue(pad, out var w)) return;
            _jackWatch.Remove(pad);
            w.Stop = true;
            // The reader owns its handle through the final read and close.
            // Cancel without invalidating a handle it can still use.
            var h = w.Handle;
            if (h == IntPtr.Zero || h == new IntPtr(-1)) return;
            NativeMethods.CancelIoEx(h, IntPtr.Zero);
            w.Cancellation = System.Threading.Tasks.Task.Run(() =>
            {
                // Stop can land after the loop's guard but before ReadFile.
                // Repeat cancellation until that reader drains. The same lock
                // protects the reader's close, so a reused handle is never canceled.
                while (w.Thread?.IsAlive == true)
                {
                    lock (_jackLock)
                    {
                        if (w.Handle == IntPtr.Zero) return;
                        NativeMethods.CancelIoEx(w.Handle, IntPtr.Zero);
                    }
                    if (w.Thread.Join(25)) return;
                }
            });
        }

        /// <summary>Reads the pad's input report and notes the
        /// PluggedHeadphones bit. Read-only, so it cannot collide with the
        /// effect writer's single-writer contract, the same argument the
        /// persona reader makes for its own parallel handle.
        ///
        /// <para>USB is report 0x01 with the status at struct offset 53, raw
        /// byte 54. Bluetooth is report 0x31 whose packet starts at data[2],
        /// putting the same struct offset at raw byte 55. Both are duaLib
        /// dataStructures.h /*53.0*/ PluggedHeadphones.</para>
        ///
        /// <para>A Bluetooth DualShock 4 (#528) sends reports 0x11 to 0x19,
        /// and every one with controller state carries the status byte at
        /// raw offset 32, headphones in bit 5 and a microphone in bit 6
        /// (ds4drv device.py, ds4mac). Its microphone mode sends reports up
        /// to 547 bytes, so the buffer holds the largest. A DualShock 4 on USB,
        /// a wired second model or a pad on Sony's adapter, sends report 0x01
        /// with the same byte at raw offset 30
        /// (Ds4BtAudio.UsbStatusOffset).</para></summary>
        private static void JackWatchLoop(JackWatch w, Guid pad)
        {
            IntPtr h = NativeMethods.OpenHidSync(w.Path);
            if (h == IntPtr.Zero || h == new IntPtr(-1))
            {
                if (w.ReportOpenFailure)
                    Engine.SdlDiagLog.WriteLine("JACKWATCH open FAILED bt=" + w.IsBt);
                // Retain the deadline and failure history for this path. A
                // transient open failure must not disable jack detection until
                // the next transport change or engine restart.
                lock (_jackLock)
                    if (_jackWatch.TryGetValue(pad, out var cur) && ReferenceEquals(cur, w))
                    {
                        cur.RetryAfterTick = Environment.TickCount64 + JackWatchRetryMs;
                        cur.OpenFailed = true;
                    }
                return;
            }
            lock (_jackLock)
            {
                // Stopped while we were opening: close our own handle and go.
                if (w.Stop) { NativeMethods.CloseHandle(h); return; }
                w.Handle = h;
            }
            byte wantId = w.IsBt ? (byte)0x31 : (byte)0x01;
            int need = w.IsDs4
                ? (w.IsBt ? Ds4BtAudio.ControlReportSize : Ds4BtAudio.UsbReportSize)
                : (w.IsBt ? 56 : 55);
            int bitByte = w.IsBt ? 55 : 54;
            var report = new byte[w.IsDs4 ? Ds4BtAudio.MaxInputReportSize : 78];
            bool haveLast = false, last = false;
            try
            {
                while (!w.Stop)
                {
                    JackWatchReadBoundary?.Invoke(pad, true, report, 0);
                    bool read = NativeMethods.ReadFileSync(h, report, report.Length, out int got, out int error);
                    read = ReadOrFault(pad, read, ref error);
                    JackWatchReadBoundary?.Invoke(pad, false, report, got);
                    if (!read || got < need)
                    {
                        if (w.Stop) break;
                        // The pad left this node: end, so the finally drops
                        // the entry and the next pass opens the pad again.
                        if (!read && ReadEndsReader(error))
                        {
                            Engine.SdlDiagLog.WriteLine("JACKWATCH read ended error=" + error + " bt=" + w.IsBt);
                            break;
                        }
                        System.Threading.Thread.Sleep(50);
                        continue;
                    }
                    bool plugged;
                    if (w.IsDs4)
                    {
                        byte status;
                        if (w.IsBt ? !Ds4BtAudio.TryReadStatus(report, got, out status)
                                   : !Ds4BtAudio.TryReadUsbStatus(report, got, out status)) continue;
                        plugged = (status & Ds4BtAudio.StatusHeadphones) != 0;
                        // The microphone state arms the Bluetooth microphone
                        // only. On USB the microphone is the pad's audio endpoint.
                        if (w.IsBt) NoteDs4MicPlugged(pad, (status & Ds4BtAudio.StatusMicrophone) != 0);
                    }
                    else
                    {
                        if (report[0] != wantId) continue;
                        // A Bluetooth 0x31 with the microphone flag carries
                        // Opus in bytes 3 to 73, not the state struct, as
                        // BtMicLoop and VoiceBtMicLoop read it.
                        if (w.IsBt && (report[1] & 0x02) != 0) continue;
                        plugged = (report[bitByte] & 0x01) != 0;
                    }
                    bool changed;
                    lock (_jackLock)
                    {
                        if (w.Stop || !_jackWatch.TryGetValue(pad, out var current)
                            || !ReferenceEquals(current, w)) break;
                        changed = !haveLast || plugged != last;
                        if (changed)
                        {
                            haveLast = true; last = plugged;
                            NoteHeadphoneJack(pad, plugged);
                        }
                    }
                    if (changed)
                    {
                        // The resolver + the dispatcher's change gating turn
                        // this into the route re-arm.
                        UserEffectsDispatcher.NotifySoundRoutingChanged(SlotOfDevice(pad));
                        // A USB DualShock 4's jack decides whether its slot's
                        // macro sounds play on the pad or on the PC, which the
                        // worker settles (TakesMacroSounds).
                        if (w.IsDs4 && !w.IsBt) _workSignal.Set();
                        Engine.SdlDiagLog.WriteLine("JACKWATCH plugged=" + plugged + " bt=" + w.IsBt + " ds4=" + w.IsDs4);
                    }
                }
            }
            catch { }
            finally
            {
                lock (_jackLock)
                {
                    if (_jackWatch.TryGetValue(pad, out var cur) && ReferenceEquals(cur, w))
                        _jackWatch.Remove(pad);
                    w.Handle = IntPtr.Zero;
                    NativeMethods.CloseHandle(h);
                }
            }
        }

        /// <summary>Slot currently holding a sink for this device, or -1.
        /// Used to aim the route re-arm at the right dispatcher.</summary>
        private static int SlotOfDevice(Guid pad)
        {
            lock (_lock)
                return _sinks.TryGetValue(pad, out var s) ? s.Slot : -1;
        }

        /// <summary>Maps one stereo source frame onto the pad's UAC
        /// channels 0/1 for the configured output path.
        ///
        /// <para>The pad's UAC channel roles depend on OutputPathSelect:
        /// under path 0 (stereo headset) ch0/ch1 are headphone L/R;
        /// under path 1/2 ch0 feeds both ears (mono headset) and ch1
        /// feeds the speaker (path 2) or nothing (path 1); under path 3
        /// the speaker plays ch1. The original hardcoded (0, mono)
        /// shape was correct ONLY for the speaker paths, so selecting
        /// Headphones (Stereo) played silence in the left ear and a
        /// mono downmix in the right. Owner-reported 2026-08-01.</para>
        ///
        /// <para>A DualShock 4 on USB takes the same four routes through
        /// feature report 0xE0, so its sink maps through here too (#546,
        /// <see cref="Ds4UsbAudio"/>).</para></summary>
        internal static void MapMirrorChannels(int path, float l, float r,
            out float ch0, out float ch1)
        {
            switch (path)
            {
                case 1:   // StereoHeadset (firmware 0, L_R_X)
                    ch0 = l;
                    ch1 = r;
                    break;
                case 2:   // MonoHeadset (firmware 1, L_L_X): ch0 to both ears
                    ch0 = Math.Clamp((l + r) * 0.5f, -1f, 1f);
                    ch1 = 0f;
                    break;
                case 3:   // HeadsetAndSpeaker (firmware 2, L_L_R)
                    ch0 = Math.Clamp((l + r) * 0.5f, -1f, 1f);
                    ch1 = ch0;
                    break;
                default:  // Automatic / SpeakerOnly: the speaker plays ch1
                    ch0 = 0f;
                    ch1 = Math.Clamp((l + r) * 0.5f, -1f, 1f);
                    break;
            }
        }

        /// <summary>USB frame shaper per the DSY-v2 playback callbacks:
        /// channels 0 and 1 carry the program mix as the resolved Output
        /// Path routes it, read for each block (MapMirrorChannels),
        /// channels 2 and 3 (the DualSense's haptic actuators) carry the
        /// persona's haptics while a composite persona feeds the pad and are
        /// 0 otherwise, and channels 4 and up are 0.
        /// IWaveProvider carrying the endpoint's own mix format: shared-mode
        /// WASAPI rejects a non-extensible format beyond stereo
        /// (E_INVALIDARG — the DS5 endpoint is extensible float 48k 4ch),
        /// and NAudio's ISampleProvider Init path refuses extensible-float,
        /// so the float→byte hop happens here.</summary>
        private sealed class UsbFrameProvider : IWaveProvider
        {
            private readonly ISampleProvider _src;
            private readonly int _outChannels;
            private float[] _pull = new float[4096];
            private float[] _frames = new float[8192];

            public UsbFrameProvider(ISampleProvider src, WaveFormat endpointFormat, Sink sink)
            {
                _src = src;
                WaveFormat = endpointFormat;
                _outChannels = endpointFormat.Channels;
                _deviceGuid = sink.DeviceGuid;
                _sink = sink;
            }

            public WaveFormat WaveFormat { get; }
            private readonly Guid _deviceGuid;
            private readonly Sink _sink;
            private short[] _haptic = Array.Empty<short>();

            public int Read(byte[] buffer, int offset, int count)
            {
                int frames = count / (4 * _outChannels);
                int need = frames * 2;
                if (_pull.Length < need) _pull = new float[need];
                if (_frames.Length < frames * _outChannels) _frames = new float[frames * _outChannels];
                _src.Read(_pull, 0, need);

                // Authored haptics (HM#39): the real pad's UAC channels
                // 2/3 are its voice-coil actuators, zeroed until a
                // composite persona feeds them. Same 48 kHz s16 stereo on
                // both sides, so this is a pass-through, no resample.
                PersonaHapticRing hring = null;
                bool haveHaptics = _outChannels >= 4
                    && _deviceGuid != default
                    && _personaHapticRings.TryGetValue(_deviceGuid, out hring);
                if (haveHaptics)
                {
                    if (_haptic.Length < frames * 2) _haptic = new short[frames * 2];
                    // Keep the captured ring while its producer retires it.
                    // Re-indexing after removal can abort the render thread.
                    hring.ReadFrames(_haptic, frames);
                }

                // A live transport can move to another slot without a rebuild.
                // Read its current owner for each output block. A DualShock 4's
                // USB routes are the DualSense's (Ds4UsbAudio), so one map
                // serves both.
                int outPath = ResolvedPathOf(_sink.Slot, _deviceGuid);
                _sink.ResolvedPath = outPath;

                for (int f = 0; f < frames; f++)
                {
                    int o = f * _outChannels;
                    MapMirrorChannels(outPath, _pull[f * 2], _pull[f * 2 + 1],
                        out _frames[o], out _frames[o + 1]);
                    if (haveHaptics)
                    {
                        _frames[o + 2] = _haptic[f * 2] / 32768f;
                        _frames[o + 3] = _haptic[f * 2 + 1] / 32768f;
                        for (int c = 4; c < _outChannels; c++) _frames[o + c] = 0f;
                    }
                    else
                    {
                        for (int c = 2; c < _outChannels; c++) _frames[o + c] = 0f;
                    }
                }
                Buffer.BlockCopy(_frames, 0, buffer, offset, frames * _outChannels * 4);
                return frames * _outChannels * 4;
            }
        }

        // ─────────────────────────────────────────────
        //  Public surface
        // ─────────────────────────────────────────────

        /// <summary>The macro mixers a slot's sounds should play into — one
        /// per active controller sink on that slot. Pure state read: all
        /// transport I/O happens on the worker thread, never on the caller
        /// (engine / UI). <paramref name="pendingActivation"/> is true when
        /// the slot has eligible speaker pads whose sinks aren't live yet —
        /// the caller should drop the sound (not leak it to the PC speakers);
        /// the worker is signaled and the next trigger lands on the pad.
        /// OwnsMaster is true where the sink applies the slot's master volume
        /// itself, so the caller leaves the samples at the action's
        /// volume.</summary>
        public static List<(MixingSampleProvider Mixer, bool OwnsMaster)> GetSlotSinkMixers(int slot, out bool pendingActivation, Guid? deviceFilter = null)
        {
            bool anyEligible = false;
            foreach (var (padGuid, ud) in EnumerateAssignedSonyPads(slot))
            {
                // A peer:// pad's route is the owner's to set, and the consumer
                // just ships the mix. Eligible so a remote DS4 (whose peer path
                // lacks the BT container guid) isn't wrongly excluded by the
                // wired-DS4 filter below, unless its owner says it has no audio.
                if ((ud.DevicePath ?? "").StartsWith("peer://", StringComparison.Ordinal))
                {
                    if (PeerDs4HasNoAudio(ud)) continue;
                    anyEligible = true;
                    break;
                }
                bool isBt = (ud.DevicePath ?? "").IndexOf("{00001124", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isDs4 = Ds4Pids.Contains((ushort)ud.ProdId);
                // A wired first-model DS4 has no audio. See ReconcileOnWorker.
                if (isDs4 && !Ds4HasAudio((ushort)ud.ProdId, isBt)) continue;
                // A DualShock 4 on USB, a wired second model or a pad on
                // Sony's adapter, on a route that plays only through the jack
                // hears macro sounds only while headphones are in it (#546).
                if (isDs4 && !TakesMacroSounds(!isBt, isBt ? 0 : ResolvedPathOf(slot, padGuid), padGuid)) continue;
                anyEligible = true;
                break;
            }

            List<(MixingSampleProvider Mixer, bool OwnsMaster)> live;
            lock (_lock)
            {
                EnsureThreads_NoLock();
                // The Audio group's test signal names its device and plays there
                // whatever the jack says. Macro sounds skip a headset-only pad
                // with nothing in its jack.
                live = _sinks.Values
                    .Where(s => s.Slot == slot && SinkAlive(s)
                                && (deviceFilter == null ? TakesMacroSounds(s) : s.DeviceGuid == deviceFilter.Value))
                    // A DualSense carries the slot's master volume in its
                    // firmware speaker byte, and a peer's owner replays that
                    // byte. PadForge drives a DualShock 4's speaker at one
                    // level and leaves its USB endpoint to Windows, so its
                    // macro sounds carry the master volume in their samples,
                    // and a peer's copy of one ships them that way.
                    .Select(s => (s.MacroMixer, !s.IsDs4))
                    .ToList();
            }
            pendingActivation = anyEligible && live.Count == 0;
            if (pendingActivation) _workSignal.Set();
            return live;
        }

        // Physical pads with a forwarded Sony vendor audio test (firmware
        // waveout) in flight, with an auto-expiry tick. While a test runs
        // the TESTER owns the pad's audio plane: WantsSpeakerPath reports
        // false — which suspends both the effects dispatcher's speaker-path
        // asserts and the passthrough dispatcher's audio-control masking —
        // and the BT mirror stream pauses so the Opus frames don't fight
        // the firmware tone. Without this, a headphone waveout test bled
        // through the speaker because the mirror kept the speaker path and
        // volume asserted and masked the tester's own volume writes.
        private static readonly Dictionary<Guid, long> _vendorAudioTests = new();

        /// <summary>Marks a forwarded vendor audio test active/inactive on
        /// a physical pad. Expires after 60 s on its own in case the
        /// test's off command never arrives (closed browser tab).
        ///
        /// Suspending the asserts is NOT enough: the routing byte is
        /// sticky in firmware. Our mirror holds output_path_select = 3
        /// (X_X_R — headphone muted, speaker taps the shared bus's R
        /// channel, per InputPlumber's SetState struct docs), and the
        /// firmware waveout injects into that same bus, so a headphone
        /// test audibly bled from the speaker until the routing was
        /// actively restored. Queue the existing speaker-path-clear
        /// one-shot (audioControlFlags = 0 → output_path L_R_X) so the
        /// effects dispatcher rewrites the routing before the tone
        /// starts; the test-end re-assert brings the mirror back.</summary>
        public static void SetVendorAudioTest(Guid deviceGuid, bool active)
        {
            lock (_lock)
            {
                if (active)
                {
                    _vendorAudioTests[deviceGuid] = Environment.TickCount64 + 60_000;
                    _speakerPathCleared.Add(deviceGuid);
                }
                else
                {
                    _vendorAudioTests.Remove(deviceGuid);
                }
            }
        }

        private static bool VendorAudioTestActive_NoLock(Guid guid)
        {
            if (!_vendorAudioTests.TryGetValue(guid, out long exp)) return false;
            if (Environment.TickCount64 >= exp) { _vendorAudioTests.Remove(guid); return false; }
            return true;
        }

        /// <summary>True while the device has an active sink — the DS5
        /// dispatcher asserts the firmware speaker output path + volume.
        /// False while a forwarded vendor audio test owns the pad.</summary>
        public static bool WantsSpeakerPath(Guid deviceGuid)
        {
            lock (_lock)
                return _sinks.TryGetValue(deviceGuid, out var s) && SinkAlive(s)
                    && !VendorAudioTestActive_NoLock(deviceGuid);
        }

        /// <summary>The slot-wide form of <see cref="WantsSpeakerPath"/>: does
        /// ANY device on this slot currently want the firmware speaker path.
        ///
        /// <para>The effects dispatcher needs this to keep its timer alive.
        /// The speaker-path assert rides the same output report as the rumble
        /// bytes, so it needs a writer running for exactly the same reason,
        /// and UpdateAnimTimer had no term for it. On a slot whose lightbar is
        /// static and whose pad is not rumbling, nothing ran the dispatcher,
        /// so the assert landed only if some unrelated feature happened to be
        /// holding the timer open.</para>
        ///
        /// <para>Called from the polling thread at the dispatcher's own
        /// cadence, never per audio frame. Takes only this service's lock and
        /// calls nothing back, so it cannot invert with the dispatcher's
        /// timer lock.</para></summary>
        public static bool SlotWantsSpeakerPath(int padIndex)
        {
            if ((uint)padIndex >= MaxPads) return false;
            lock (_lock)
            {
                foreach (var s in _sinks.Values)
                    if (s.Slot == padIndex && !s.IsPeer && SinkAlive(s)
                        && !VendorAudioTestActive_NoLock(s.DeviceGuid))
                        return true;
            }
            return false;
        }

        /// <summary>Non-consuming read of the one-shot below. The dispatcher
        /// builds its payload under one lock and performs the blocking HID
        /// write later under another, and that write can be dropped as stale or
        /// fail outright. Consuming at build time therefore armed the flag,
        /// dropped the write, and left the firmware speaker path asserted with
        /// nothing left to restore it. Peek while building, consume only once
        /// the write has actually landed.</summary>
        public static bool PeekSpeakerPathCleared(Guid deviceGuid)
        {
            lock (_lock)
                return _speakerPathCleared.Contains(deviceGuid);
        }

        /// <summary>One-shot per device after its sink is torn down, so the
        /// dispatcher restores the firmware headphone path once.</summary>
        public static bool TryConsumeSpeakerPathCleared(Guid deviceGuid)
        {
            lock (_lock)
                return _speakerPathCleared.Remove(deviceGuid);
        }

        // ── Remote speaker audio (issue #138) ───────────────────────────────
        // A consumer ships the speaker PCM it produced for a shared pad; the owner
        // renders it to the real pad speaker through the existing Sink transport.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, RemoteAudioRing> _remoteRings = new();
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, long> _remoteAudioDemand = new();
        private static readonly object _remoteAudioGate = new();
        internal static Action<Guid> RemoteAudioExpiring;

        internal static bool TryExpireRemoteAudio(Guid deviceGuid, long observed, long now)
        {
            if (now - observed <= 2000) return false;
            lock (_remoteAudioGate)
            {
                if (((ICollection<KeyValuePair<Guid, long>>)_remoteAudioDemand)
                    .Remove(new KeyValuePair<Guid, long>(deviceGuid, observed)))
                {
                    RemoteAudioExpiring?.Invoke(deviceGuid);
                    _remoteRings.TryRemove(deviceGuid, out _);
                }
            }
            return true;
        }

        /// <summary>Owner-side: a paired peer sent a speaker PCM block (s16 48 kHz
        /// stereo, interleaved LE) for a shared pad. Feed it into the device's render
        /// ring and mark demand so the worker builds the real BT/USB transport and the
        /// sink renders the network audio in place of local loopback.</summary>
        public static void FeedRemoteAudio(Guid physicalDeviceGuid, byte[] s16StereoPcm)
        {
            if (s16StereoPcm == null || s16StereoPcm.Length < 4) return;
            bool isNew;
            lock (_remoteAudioGate)
            {
                var ring = _remoteRings.GetOrAdd(physicalDeviceGuid, _ => new RemoteAudioRing());
                ring.WriteS16(s16StereoPcm);
                isNew = !_remoteAudioDemand.ContainsKey(physicalDeviceGuid);
                _remoteAudioDemand[physicalDeviceGuid] = Environment.TickCount64;
            }
            if (isNew)
            {
                lock (_lock) EnsureThreads_NoLock();
                _workSignal.Set(); // build the transport for this newly-demanded pad
            }
        }

        // Consumer ship-block size (#138). 256 frames * 2 ch * 2 B = 1024 B per block;
        // sealed (+30 B header+tag) it stays under the 1500 B MTU so the audio datagram
        // is never IP-fragmented. The mix shipped is the per-pad Sink's full output
        // (test tone + slot macros + system passthrough), pulled by the stream thread's
        // peer lane in ShipPeerAudioTick — NOT a separate system-endpoint loopback.
        private const int RemoteAudioBlockBytes = 1024;

        /// <summary>Float ring fed by the network thread (WriteS16) and drained by the
        /// sink's render pull (ReadFloat). Holds ~0.5 s; on underrun it returns silence,
        /// and the owner's adaptive BT pacing rides out the jitter.</summary>
        internal sealed class RemoteAudioRing
        {
            private readonly float[] _ring = new float[Rate]; // 0.5 s of 48k stereo (Rate samples = Rate/2 frames *2)
            private long _write;
            private long _read = -1;
            private readonly object _g = new();

            public void WriteS16(byte[] pcm)
            {
                // Whole interleaved-stereo frames only (4 B = L+R s16): an odd
                // sample count would advance _write by an odd amount and swap
                // L/R permanently for everything after it (ReadFloat consumes
                // pairs), so a short tail byte or lone sample is dropped.
                int samples = (pcm.Length / 4) * 2;
                lock (_g)
                {
                    for (int i = 0; i < samples; i++)
                    {
                        short s = (short)(pcm[i * 2] | (pcm[i * 2 + 1] << 8));
                        _ring[_write % _ring.Length] = s / 32768f;
                        _write++;
                    }
                }
            }

            /// <summary>Appends already-converted interleaved stereo
            /// float frames (the resampled persona path). Same whole-pairs
            /// discipline as WriteS16.</summary>
            public void WriteFloatPairs(float[] interleaved, int frames)
            {
                int samples = frames * 2;
                if (samples > interleaved.Length) samples = interleaved.Length / 2 * 2;
                lock (_g)
                {
                    for (int i = 0; i < samples; i++)
                    {
                        _ring[_write % _ring.Length] = interleaved[i];
                        _write++;
                    }
                }
            }

            /// <summary>Persona-feed writer: extract one stereo pair per
            /// <paramref name="strideBytes"/>-sized frame of a wider
            /// interleave (the composite's 4-channel window), scale, and
            /// append. Same whole-pairs discipline as WriteS16.</summary>
            public void WriteS16PairsScaled(ReadOnlySpan<byte> src, int strideBytes, int offL, int offR, float gain)
            {
                lock (_g)
                {
                    for (int i = 0; i + strideBytes <= src.Length; i += strideBytes)
                    {
                        short l = (short)(src[i + offL] | (src[i + offL + 1] << 8));
                        short r = (short)(src[i + offR] | (src[i + offR + 1] << 8));
                        _ring[_write % _ring.Length] = l / 32768f * gain;
                        _ring[(_write + 1) % _ring.Length] = r / 32768f * gain;
                        _write += 2;
                    }
                }
            }

            /// <summary>Additive variant of <see cref="ReadFloat"/> for the
            /// persona speaker mix: sums into the caller's buffer instead
            /// of overwriting, and never zero-fills, so it composes with
            /// the macro and passthrough branches around it.</summary>
            public void ReadFloatAdd(float[] buffer, int offset, int count)
            {
                lock (_g)
                {
                    const int Cushion = 1920;
                    const int Catastrophe = 24000;
                    long avail = _write;
                    if (_read < 0 || _read > avail || avail - _read > Catastrophe)
                        _read = Math.Max(0, avail - Cushion);
                    int canRead = (int)Math.Min(count, avail - _read);
                    for (int i = 0; i < canRead; i++)
                        buffer[offset + i] += _ring[(_read + i) % _ring.Length];
                    _read += canRead;
                }
            }

            /// <summary>Fill `count` interleaved-stereo floats from the ring. Keeps a
            /// ~20 ms cushion behind the write edge; underruns emit silence.</summary>
            public void ReadFloat(float[] buffer, int offset, int count)
            {
                lock (_g)
                {
                    const int Cushion = 1920;    // 20 ms stereo samples (960 frames)
                    const int Catastrophe = 24000; // 250 ms
                    long avail = _write;
                    if (_read < 0 || _read > avail || avail - _read > Catastrophe)
                        _read = Math.Max(0, avail - Cushion);
                    int canRead = (int)Math.Min(count, avail - _read);
                    for (int i = 0; i < canRead; i++)
                        buffer[offset + i] = _ring[(_read + i) % _ring.Length];
                    for (int i = canRead; i < count; i++)
                        buffer[offset + i] = 0f;
                    _read += canRead;
                }
            }
        }

        // ─────────────────────────────────────────────
        //  Composite-persona feed (HM v1.4.0, HM#39 / #255)
        // ─────────────────────────────────────────────
        //
        // A slot whose VC is a composite USB persona has a REAL Windows
        // audio endpoint the game renders into. HM delivers that PCM as
        // 4-channel windows (ChannelRoles: speakerLeft/Right,
        // hapticLeft/Right) on its pacing thread. This feed routes it to
        // the slot's physical Sony pads:
        //   speaker ch  → additive mix into each pad Sink's render path
        //                 (SinkSource.Read), so it rides the existing BT
        //                 Opus / USB shared-mode transports beside macros
        //                 and system passthrough;
        //   haptic ch   → DS5 BT: report 0x32 alone (packets 0x11+0x12,
        //                 the SAxense/dualsense-bt-haptics proven shape) on
        //                 a tick with haptics and no speaker audio, and one
        //                 combined 0x35 with the speaker on a tick with both
        //                 (SendDs5BtFrame, BuildDs5BtCombinedReport, #300);
        //                 DS5 USB: channels 2/3 of the real pad's UAC
        //                 endpoint (UsbFrameProvider), which the shaper
        //                 zeroed until now;
        //   microphone  ← the source PickPersonaMics names: a USB pad's
        //                 own capture endpoint (container-matched), else a
        //                 Bluetooth DualSense's Opus stream (BtMicLoop) or a
        //                 Bluetooth DualShock 4's headset microphone
        //                 (Ds4BtMicLoop). HM feeds silence when none is
        //                 there;
        //   ControlChanged → per-feed speaker/mic gain. A UAC endpoint's
        //                 volume is hardware volume: Windows sends
        //                 SET_CUR and does NOT attenuate the stream, so
        //                 honoring the mixer slider is our job.
        // The feed's presence is itself sink demand (like the remote-audio
        // demand): a composite slot with passthrough off and no macros
        // still builds its pads' transports.

        /// <summary>One persona feed's PADFORGE_DIAG counts: its pump's
        /// windows and the authored-haptics sniffer (pacing thread), and its
        /// Bluetooth microphone reader's (that reader's thread). Each feed
        /// counts its own, so a line names one slot's sums. No audio
        /// decision reads them.</summary>
        internal sealed class PersonaDiag
        {
            public long CbCount, CbBytes, CbLastLog;
            public int SniffHapPeak, SniffSpkPeak, SniffDistinct;
            public bool SniffActive;
            public long SniffLastSignalTicks, SniffSummaryTicks;
            public int MicPeak;
            /// <summary>Last audio-status byte seen on a plain state report
            /// from the BT mic pad (duaLib input offset 53).</summary>
            public volatile byte MicPadStatus;
            public byte MicToc;
            public int MicTocFirst = 0xFFFF, MicTocVary;
            public long MicRmsAcc;
            public int MicRmsCount;
            public long SubRmsAcc;
            public int SubRmsCount, SubPeak;
            public long MicBlocksDropped;
        }

        internal sealed class PersonaFeed
        {
            public readonly PersonaDiag Diag = new();
            public HIDMaestro.HMUsbAudio Audio;
            public int Slot;   // #271 item 1: keys the actuator-sink submit
            public volatile Guid[] Targets = Array.Empty<Guid>();
            // Written by HID control callbacks, read by the audio pump and
            // the WASAPI capture callback, all different threads. Volatile
            // so a host mute or volume write cannot sit unobserved in a
            // register while audio keeps flowing at the old setting.
            public volatile float SpeakerGain = 1f, MicGain = 1f;
            public volatile bool SpeakerMuted, MicMuted;
            public double MicUnity = 48.0;   // set at attach, never mutated
            public int SpkL, SpkR, HapL, HapR;   // interleave indices from ChannelRoles
            public int SrcRate = Rate;           // persona OUT stream rate (DS5 48k, DS4 32k)
            // Persona haptics as rumble (discussion #522): the haptic
            // channels' loudness, which the slot's rumble readers and its
            // Bass Shakers merge. The follower's state is the pacing
            // thread's alone. The readers take the level and its time.
            public double HapticMeanSquareL, HapticMeanSquareR;
            public long HapticLevel, HapticLevelMs;
            // Speaker-out resampler state + scratch (pacing thread only).
            public double SpkPhase;
            public readonly float[] SpkCarry = new float[2];
            public float[] SpkFloatSrc = Array.Empty<float>();
            public float[] SpkFloatDst = Array.Empty<float>();
            // Mic-in resampler state + scratch (capture thread only).
            public double MicPhase;
            public float[] MicCarry = Array.Empty<float>();
            public float[] MicFloatSrc = Array.Empty<float>();
            public float[] MicFloatDst = Array.Empty<float>();
            public Action<HIDMaestro.HMAudioOutput, ReadOnlyMemory<byte>> FramesHandler;
            public EventHandler<HIDMaestro.HMAudioControlChangedEventArgs> ControlHandler;
            public IWaveIn Mic;
            public readonly object CallbackGate = new();
            public PersonaOwner Owner;
            public volatile bool Published;
            public bool RoutingPending = true;
            public volatile int RouteGeneration;
            public int NativeRouteGeneration = -1;
            public int CleanupQueued;
            public bool NativeCleanupComplete;
            public Action<HIDMaestro.HMMicrophoneInput, bool> StreamingHandler;
            public Guid MicPadGuid;
            public byte[] MicScratch = Array.Empty<byte>();
            // BT mic reader (DS5 only): parallel sync HID handle; Windows
            // HIDClass queues input reports per file object, so this never
            // steals reports from SDL's reader.
            public System.Threading.Thread BtMicThread;

            // USB jack-state reader (Follow Headphone Jack on USB): a
            // second synchronous HID handle on the pad, reading input
            // report 0x01 for the PluggedHeadphones bit. Same
            // multi-handle coexistence the BT mic reader proves: every
            // HID open gets its own input queue beside SDL's.
            public System.Threading.Thread UsbJackThread;
            public volatile bool UsbJackStop;
            public Guid UsbJackPadGuid;
            /// <summary>The pad whose USB jack reader last failed to open, and
            /// when the reconcile may start it again (<see cref="PersonaLaneRestarts"/>).
            /// Written under HidLaneLock.</summary>
            public Guid UsbJackRetryPad;
            public long UsbJackRetryAfterTick;
            public IntPtr UsbJackHandle;
            public PersonaReader UsbJackReader;
            public volatile bool BtMicStop;
            public IntPtr BtMicHandle;
            public PersonaReader BtMicReader;
            /// <summary>The pad whose Bluetooth mic this feed decodes
            /// (Guid.Empty when none). Held in an immutable box behind a
            /// volatile reference: the cross-feed helpers
            /// (IsBtMicLaneActive / TryGetSoleBtMicPad) read it without
            /// the feed's lock, and a bare 16-byte Guid field could be
            /// caught half-written there. Reference loads are atomic;
            /// writes swap the whole box.</summary>
            public Guid BtMicPadGuid
            {
                get => _btMicPad.Value;
                set => _btMicPad = new GuidBox(value);
            }
            private volatile GuidBox _btMicPad = GuidBox.Empty;

            private sealed class GuidBox
            {
                public static readonly GuidBox Empty = new(Guid.Empty);
                public readonly Guid Value;
                public GuidBox(Guid v) { Value = v; }
            }
            public long BtMicRxFrames;
            /// <summary>The pad whose Bluetooth microphone reader last failed
            /// to open, and when the reconcile may start it again
            /// (<see cref="PersonaLaneRestarts"/>). Written under
            /// HidLaneLock.</summary>
            public Guid BtMicRetryPad;
            public long BtMicRetryAfterTick;
            /// <summary>The Bluetooth microphone pad is a DualShock 4 (#528):
            /// <see cref="Ds4BtMicLoop"/> reads it, and stopping it sends no
            /// DualSense session report.</summary>
            public volatile bool BtMicIsDs4;

            // Per-lane reader GENERATION. The stop bools alone could not
            // retire a reader: RefreshPersonaTargets does Stop-then-Start
            // with no join, so an old loop blocked inside ReadFileSync
            // returns AFTER Start has reset the bool, never exits, and
            // then reads (and on exit closes) the NEW thread's handle. Two
            // synchronous readers on one HID handle split the report
            // stream. Each loop captures its generation at launch and
            // retires the moment the field moves past it.
            public volatile int UsbJackGen;
            public volatile int BtMicGen;
            // Interlocked.Increment cannot take a volatile field by ref, so
            // the counter and the published value are separate.
            public int UsbJackGenBox;
            public int BtMicGenBox;

            // Serializes lane starts, retirement, and handle publication.
            // Readers own handle closure. Blocking reads stay outside this lock.
            public readonly object HidLaneLock = new object();
            // Set by RetirePersonaFeed before its Stops: a reconcile pass
            // holding this feed from before the removal must not Start a new
            // reader on it (nobody would ever stop that orphan).
            public volatile bool Retired;
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, PersonaFeed> _personaFeeds = new();
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, RemoteAudioRing> _personaSpeakerRings = new();
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, PersonaHapticRing> _personaHapticRings = new();

        /// <summary>s16 stereo 48 kHz ring for the haptic lanes. Writer is
        /// HM's pacing thread; readers are the BT tick (which decimates
        /// 16:1 to the pad's 3 kHz voice-coil format) and the USB shaper
        /// (which passes 48 kHz through to UAC channels 2/3).</summary>
        internal sealed class PersonaHapticRing
        {
            private readonly short[] _ring = new short[Rate]; // 0.5 s stereo
            private long _write;
            private long _read = -1;
            private readonly object _g = new();

            public void WriteS16Pairs(ReadOnlySpan<byte> src, int strideBytes, int offL, int offR)
            {
                lock (_g)
                {
                    for (int i = 0; i + strideBytes <= src.Length; i += strideBytes)
                    {
                        _ring[_write % _ring.Length] = (short)(src[i + offL] | (src[i + offL + 1] << 8));
                        _ring[(_write + 1) % _ring.Length] = (short)(src[i + offR] | (src[i + offR + 1] << 8));
                        _write += 2;
                    }
                }
            }

            public int FramesAvailable { get { lock (_g) return (int)((_write - Math.Max(_read, 0)) / 2); } }

            /// <summary>When a transport last polled the ring
            /// (<see cref="RendersPersonaHaptics"/>), on the
            /// Environment.TickCount64 clock. 0 until the first poll.</summary>
            public long LastPolledMs => System.Threading.Volatile.Read(ref _lastPolledMs);
            private long _lastPolledMs;

            /// <summary>Marks the ring polled. The USB shaper polls through
            /// <see cref="ReadFrames"/> every period. The Bluetooth tick
            /// polls before it knows a whole tick is waiting, so its pad
            /// counts as playing the haptics from the stream's first frame,
            /// the way chiaki-ng counts a DualSense whose haptics output is
            /// open (discussion #522).</summary>
            public void NotePolled() => System.Threading.Volatile.Write(ref _lastPolledMs, Environment.TickCount64);

            /// <summary>Drain up to <paramref name="frames"/> stereo frames.
            /// Returns frames actually read; the rest of the caller's
            /// buffer is zero-filled. Same cushion/catastrophe policy as
            /// the speaker rings.</summary>
            public int ReadFrames(short[] dst, int frames)
            {
                NotePolled();
                lock (_g)
                {
                    const int Cushion = 1920;      // 20 ms stereo samples
                    const int Catastrophe = 24000; // 250 ms
                    long avail = _write;
                    if (_read < 0 || _read > avail || avail - _read > Catastrophe)
                        _read = Math.Max(0, avail - Cushion);
                    int canRead = (int)Math.Min(frames * 2, avail - _read);
                    canRead -= canRead & 1;
                    for (int i = 0; i < canRead; i++)
                        dst[i] = _ring[(_read + i) % _ring.Length];
                    for (int i = canRead; i < frames * 2; i++) dst[i] = 0;
                    _read += canRead;
                    return canRead / 2;
                }
            }
        }

        /// <summary>The dB at which a persona's mic feature unit sits at
        /// unity. It is the unit's own declared maximum (volumeMaxRaw / 256
        /// in the persona descriptor), because the reference emulation
        /// attenuates from the top and never amplifies. The DualSense family
        /// declares 12288 (+48 dB); the DualShock 4 declares 6144 (+24 dB),
        /// so a shared 48 left the DS4's virtual mic 24 dB down at its own
        /// maximum and inaudible at its default.</summary>
        internal static double MicUnityDb(string profileId)
            => profileId != null
               && profileId.StartsWith("dualshock-4", StringComparison.OrdinalIgnoreCase)
                ? 24.0 : 48.0;

        /// <summary>Registers a winning composite controller's audio owner.
        /// The caller requests native reconciliation after publication.</summary>
        internal static PersonaFeed RegisterPersonaFeed(PersonaOwner owner, int slot,
            HIDMaestro.HMUsbAudio audio, string profileId = null)
        {
            if (audio == null || owner.Closed) return null;

            var feed = new PersonaFeed { Owner = owner, Audio = audio, Slot = slot, MicUnity = MicUnityDb(profileId) };
            // The DS5 persona streams 48 kHz and matches the sink domain
            // 1:1; the DS4 persona streams 32 kHz (the real pad's UAC
            // rate), and pushing those samples into the 48 kHz sink
            // unresampled played everything 1.5x fast and a fifth sharp.
            feed.SrcRate = audio.Output.SampleRateHz > 0 ? audio.Output.SampleRateHz : Rate;
            var roles = audio.Output.ChannelRoles;
            feed.SpkL = IndexOfRole(roles, "speakerLeft", 0);
            feed.SpkR = IndexOfRole(roles, "speakerRight", 1);
            feed.HapL = IndexOfRole(roles, "hapticLeft", -1);
            feed.HapR = IndexOfRole(roles, "hapticRight", -1);

            feed.FramesHandler = (output, pcm) => OnPersonaFrames(feed, output, pcm);
            feed.ControlHandler = (_, e) =>
            {
                if (feed.Retired) return;
                Engine.SdlDiagLog.WriteLine(
                    $"PERSONA ctrl fn={e.Function} mute={e.IsMute}/{e.MuteValue} dB={e.VolumeDb:F1} raw={e.RawValue}");
                // UAC1 s16 dB → linear. Mute and volume are separate
                // controls on the same feature unit, both honored.
                //
                // The output unit's NAME follows the persona's real
                // hardware: the DualSense family declares "speaker"
                // (audioControls in dualsense-composite.json), the
                // DualShock 4 declares "headset" (its UAC out is the
                // headset path, dualshock-4-v2-composite.json). Matching
                // "speaker" alone dropped every Windows volume write on
                // the DS4 endpoint, so its device volume did nothing
                // while the DualSense's worked.
                if (IsOutputVolumeFunction(e.Function))
                {
                    if (e.IsMute) feed.SpeakerMuted = e.MuteValue;
                    else feed.SpeakerGain = (float)Math.Pow(10.0, e.VolumeDb / 20.0);
                }
                else if (e.Function == "microphone")
                {
                    if (e.IsMute) feed.MicMuted = e.MuteValue;
                    // The mic feature unit's range is the pad's hardware
                    // BOOST range with unity at the TOP: the reference
                    // emulation attenuates from max, never amplifies
                    // (hbashton audio_control.go, "attenuates the virtual
                    // microphone by exactly 48 dB"). A literal linear
                    // mapping made Windows' default a x251 multiplier and
                    // clipped every sample. The ceiling is per persona, not
                    // a constant: see MicUnityDb.
                    else feed.MicGain = (float)Math.Min(1.0,
                        Math.Pow(10.0, (e.VolumeDb - feed.MicUnity) / 20.0));
                }
            };
            // FramesReceived carries the same bytes once more at the end of
            // Windows' transfer, about 20 ms later. A pad plays them sooner.
            audio.Output.FramesSubmitted += feed.FramesHandler;
            audio.ControlChanged += feed.ControlHandler;
            feed.StreamingHandler = (_, on) =>
            {
                if (!feed.Retired)
                    Engine.SdlDiagLog.WriteLine("PERSONA mic host capture pin " + (on ? "OPEN" : "CLOSED"));
            };
            audio.Microphone.StreamingChanged += feed.StreamingHandler;

            lock (_personaFeedLock)
            {
                if (owner.Closed)
                {
                    RetirePersonaFeedNoLock(feed);
                    return null;
                }
                _personaFeeds.TryGetValue(slot, out var previous);
                _personaFeeds[slot] = feed;
                if (previous != null) RetirePersonaFeedNoLock(previous);
                NoteBtMicLaneChanged();
                lock (feed.CallbackGate) feed.Published = true;
            }
            return feed;
        }

        /// <summary>True for the persona feature-unit names that carry the
        /// OUTPUT volume/mute: "speaker" (DualSense family) and "headset"
        /// (DualShock 4). "microphone" is the input unit on every persona.
        /// An unmatched future name still logs through the PERSONA ctrl
        /// diag line, so it cannot go silently missing again.</summary>
        internal static bool IsOutputVolumeFunction(string fn) =>
            fn == "speaker" || fn == "headset";

        private static int IndexOfRole(System.Collections.Generic.IReadOnlyList<string> roles, string role, int fallback)
        {
            for (int i = 0; i < roles.Count; i++)
                if (string.Equals(roles[i], role, StringComparison.OrdinalIgnoreCase)) return i;
            return fallback;
        }

        /// <summary>Linear interleaved resampler with cross-call
        /// continuity: <paramref name="carry"/> holds the previous call's
        /// last frame (one float per channel) and <paramref name="phase"/>
        /// the fractional read position within [0,1) ahead of it, so a
        /// stream split across arbitrary callback windows resamples
        /// identically to one contiguous buffer. step = srcRate/dstRate.
        /// Returns frames written to <paramref name="dst"/> (interleaved,
        /// same channel count). Pure over its ref state; internal for the
        /// unit tests.</summary>
        internal static int LinearResampleInterleaved(
            ReadOnlySpan<float> src, int srcFrames, int channels,
            float[] dst, double step, ref double phase, float[] carry)
        {
            if (srcFrames <= 0 || channels <= 0 || step <= 0) return 0;
            int written = 0;
            // Positions run over a virtual stream [carry, src0, src1, ...]:
            // pos in [0,1) interpolates carry->src0, [1,2) src0->src1, etc.
            double pos = phase;
            double end = srcFrames;   // carry + srcFrames frames available
            while (pos < end)
            {
                int i = (int)pos;                 // 0 = carry->src0 segment
                float frac = (float)(pos - i);
                for (int c = 0; c < channels; c++)
                {
                    float a = i == 0 ? carry[c] : src[(i - 1) * channels + c];
                    float b = src[i * channels + c];
                    int o = written * channels + c;
                    if (o >= dst.Length) return written;
                    dst[o] = a + (b - a) * frac;
                }
                written++;
                pos += step;
            }
            phase = pos - end;
            for (int c = 0; c < channels; c++)
                carry[c] = src[(srcFrames - 1) * channels + c];
            return written;
        }

        /// <summary>HM's audio pump, as a transfer of the game's arrives: one
        /// interleaved s16 window for the grips that play samples, then for
        /// the per-pad speaker and haptic rings, whose cushion takes up the
        /// host's rhythm. No allocations in steady state.</summary>
        private static void OnPersonaFrames(PersonaFeed feed, HIDMaestro.HMAudioOutput output, ReadOnlyMemory<byte> pcm)
        {
            FeelInTheGrips(feed, output, pcm);
            lock (feed.CallbackGate)
            {
                if (feed.Retired || !feed.Published) return;
                RoutePersonaFrames(feed, output, pcm);
            }
        }

        /// <summary>The grips come first and outside the gate: the route waits
        /// for the sinks' lock at times, and the grips take none.</summary>
        private static void FeelInTheGrips(PersonaFeed feed, HIDMaestro.HMAudioOutput output, ReadOnlyMemory<byte> pcm)
        {
            if (feed.Retired || !feed.Published || feed.HapL < 0 || feed.HapR < 0) return;
            int ch = output.Channels;
            if (ch <= Math.Max(feed.HapL, feed.HapR)) return;
            HapticToneService.SubmitGripHaptics(feed.Slot, pcm.Span, ch * 2, feed.HapL * 2, feed.HapR * 2);
        }

        private static void RoutePersonaFrames(PersonaFeed feed, HIDMaestro.HMAudioOutput output, ReadOnlyMemory<byte> pcm)
        {
            // Reception-layer heartbeat: proves host PCM reaches us at all,
            // independent of any decode or routing beyond this point.
            feed.Diag.CbCount++;
            feed.Diag.CbBytes += pcm.Length;
            long now = Environment.TickCount64;
            if (now - feed.Diag.CbLastLog >= 2000)
            {
                feed.Diag.CbLastLog = now;
                Engine.SdlDiagLog.WriteLine(
                    $"PERSONA rx slot={feed.Slot} cb={feed.Diag.CbCount} bytes={feed.Diag.CbBytes} targets={feed.Targets.Length} streaming={output.IsStreaming} spkGain={(feed.SpeakerMuted ? 0f : feed.SpeakerGain):F4} spkSends={_personaSpkSends} audible={_personaLastAudible}");
            }
            int ch = output.Channels;
            if (ch < 2) return;
            int stride = ch * 2;
            var span = pcm.Span;

            // #381 (reworking #271 item 1's placement): the actuator-sink
            // submit runs BEFORE the Sony-target gate. A slot whose only
            // physical device is a Steam Controller or Switch pad has no
            // Sony audio targets, and the old order returned below before
            // the submit, so persona haptics never reached ANY actuator
            // sink on such a slot (the requester's routing find in
            // discussion #371). One volatile read when the feature is off.
            if (feed.HapL >= 0 && feed.HapR >= 0 && ch > Math.Max(feed.HapL, feed.HapR))
            {
                HapticToneService.SubmitPersonaHaptics(
                    feed.Slot, span, stride, feed.HapL * 2, feed.HapR * 2);
                FollowPersonaHaptics(feed, span, stride, now);
            }

            var targets = feed.Targets;
            if (targets.Length == 0) return;
            float spkGain = feed.SpeakerMuted ? 0f : feed.SpeakerGain;

            // ── Authored-haptics sniffer ──
            // Confirmed empirically 2026-07-31: Windows does NOT upmix
            // ordinary stereo into channels 3/4 (a full music-playback
            // window produced zero haptic signal), so ANY signal here is
            // a deliberate 4-channel render. `distinct` separates an
            // authored track from an app copying the speaker mix into
            // the rears: a copy differs by ~0 per sample.
            if (feed.HapL >= 0 && feed.HapR >= 0 && ch > Math.Max(feed.HapL, feed.HapR))
            {
                int hapPeak = 0, spkPeak = 0, distinct = 0;
                for (int i = 0; i + stride <= span.Length; i += stride)
                {
                    int sl = (short)(span[i + feed.SpkL * 2] | (span[i + feed.SpkL * 2 + 1] << 8));
                    int hl = (short)(span[i + feed.HapL * 2] | (span[i + feed.HapL * 2 + 1] << 8));
                    int hr = (short)(span[i + feed.HapR * 2] | (span[i + feed.HapR * 2 + 1] << 8));
                    int ah = Math.Max(Math.Abs(hl), Math.Abs(hr));
                    if (ah > hapPeak) hapPeak = ah;
                    int asp = Math.Abs(sl);
                    if (asp > spkPeak) spkPeak = asp;
                    int d = Math.Abs(hl - sl);
                    if (d > distinct) distinct = d;
                }
                if (hapPeak > feed.Diag.SniffHapPeak) feed.Diag.SniffHapPeak = hapPeak;
                if (spkPeak > feed.Diag.SniffSpkPeak) feed.Diag.SniffSpkPeak = spkPeak;
                if (distinct > feed.Diag.SniffDistinct) feed.Diag.SniffDistinct = distinct;

                long snow = Environment.TickCount64;
                bool signal = hapPeak > 256;   // ~0.8% FS: above ambient dither
                if (signal) feed.Diag.SniffLastSignalTicks = snow;
                if (signal && !feed.Diag.SniffActive)
                {
                    feed.Diag.SniffActive = true;
                    Engine.SdlDiagLog.WriteLine(
                        $"PERSONA haptics slot={feed.Slot} ONSET hapPeak={hapPeak} spkPeak={spkPeak} distinct={distinct}");
                }
                else if (feed.Diag.SniffActive && snow - feed.Diag.SniffLastSignalTicks > 2000)
                {
                    feed.Diag.SniffActive = false;
                    Engine.SdlDiagLog.WriteLine(
                        $"PERSONA haptics slot={feed.Slot} OFFSET maxHapPeak={feed.Diag.SniffHapPeak} maxSpkPeak={feed.Diag.SniffSpkPeak} maxDistinct={feed.Diag.SniffDistinct}");
                    feed.Diag.SniffHapPeak = feed.Diag.SniffSpkPeak = feed.Diag.SniffDistinct = 0;
                }
                else if (feed.Diag.SniffActive && snow - feed.Diag.SniffSummaryTicks >= 5000)
                {
                    feed.Diag.SniffSummaryTicks = snow;
                    Engine.SdlDiagLog.WriteLine(
                        $"PERSONA haptics slot={feed.Slot} LIVE maxHapPeak={feed.Diag.SniffHapPeak} maxSpkPeak={feed.Diag.SniffSpkPeak} maxDistinct={feed.Diag.SniffDistinct}");
                    feed.Diag.SniffHapPeak = feed.Diag.SniffSpkPeak = feed.Diag.SniffDistinct = 0;
                }
            }

            // Rate-convert the speaker pairs once per callback when the
            // persona's rate differs from the 48 kHz sink domain, then fan
            // the SAME resampled window out to every target ring.
            int rsFrames = -1;
            if (feed.SrcRate != Rate)
            {
                int srcFrames = span.Length / stride;
                if (feed.SpkFloatSrc.Length < srcFrames * 2)
                    feed.SpkFloatSrc = new float[srcFrames * 2];
                int lOff = feed.SpkL * 2, rOff = feed.SpkR * 2;
                for (int i = 0, f = 0; i + stride <= span.Length; i += stride, f++)
                {
                    short l = (short)(span[i + lOff] | (span[i + lOff + 1] << 8));
                    short r = (short)(span[i + rOff] | (span[i + rOff + 1] << 8));
                    feed.SpkFloatSrc[f * 2] = l / 32768f * spkGain;
                    feed.SpkFloatSrc[f * 2 + 1] = r / 32768f * spkGain;
                }
                int cap = (int)(srcFrames * (double)Rate / feed.SrcRate) + 4;
                if (feed.SpkFloatDst.Length < cap * 2)
                    feed.SpkFloatDst = new float[cap * 2];
                double step = feed.SrcRate / (double)Rate;
                double ph = feed.SpkPhase;
                rsFrames = LinearResampleInterleaved(
                    feed.SpkFloatSrc.AsSpan(0, srcFrames * 2), srcFrames, 2,
                    feed.SpkFloatDst, step, ref ph, feed.SpkCarry);
                feed.SpkPhase = ph;
            }

            foreach (var guid in targets)
            {
                // A pad on several slots' personas plays its owner slot's
                // stream alone, the rule the effects writer keeps for a pad
                // on several slots. Two pumps writing one ring would play
                // both streams' windows in turn.
                if (!WritesPersonaRings(feed, guid)) continue;
                var sring = _personaSpeakerRings.GetOrAdd(guid, _ => new RemoteAudioRing());
                if (rsFrames >= 0)
                    sring.WriteFloatPairs(feed.SpkFloatDst, rsFrames);
                else
                    sring.WriteS16PairsScaled(span, stride, feed.SpkL * 2, feed.SpkR * 2, spkGain);
                if (feed.HapL >= 0 && feed.HapR >= 0 && ch > Math.Max(feed.HapL, feed.HapR))
                {
                    var hring = _personaHapticRings.GetOrAdd(guid, _ => new PersonaHapticRing());
                    hring.WriteS16Pairs(span, stride, feed.HapL * 2, feed.HapR * 2);
                }
            }

            // #271 item 1's actuator submit moved above the Sony-target
            // gate (#381), where it runs for slots with no Sony pad too.
        }

        /// <summary>Follows the loudness of one window's haptic channels
        /// for the slot's rumble (discussion #522, <see cref="PersonaHapticRumble"/>).
        /// A game that plays the DualSense's haptics through this audio sends
        /// no rumble, so without it a pad with motors and the slot's Bass
        /// Shakers stay still while a real DualSense vibrates. Runs on the
        /// pacing thread under the feed's callback gate, before the
        /// Sony-target gate, so a slot with no Sony pad still follows. The
        /// level is published at most every
        /// <see cref="PersonaHapticRumble.PublishIntervalMs"/>, the time
        /// before the level, so a reader that sees a new level sees its
        /// time.</summary>
        internal static void FollowPersonaHaptics(PersonaFeed feed, ReadOnlySpan<byte> span, int stride, long nowMs)
        {
            // A window after a gap longer than the stale rule's starts from
            // silence: the host parked the stream, and what played before
            // the park is no level now (PersonaHapticRumble.Fresh covers the
            // gap itself, this the reopen).
            if (nowMs - feed.HapticLevelMs > PersonaHapticRumble.StaleMs)
            {
                feed.HapticMeanSquareL = 0;
                feed.HapticMeanSquareR = 0;
            }
            long level = PersonaHapticRumble.Follow(
                ref feed.HapticMeanSquareL, ref feed.HapticMeanSquareR,
                span, stride, feed.HapL * 2, feed.HapR * 2, feed.SrcRate);
            if (nowMs - feed.HapticLevelMs < PersonaHapticRumble.PublishIntervalMs) return;
            System.Threading.Volatile.Write(ref feed.HapticLevelMs, nowMs);
            System.Threading.Volatile.Write(ref feed.HapticLevel, level);
        }

        /// <summary>How long after its last poll a device's persona haptic
        /// ring still counts as played: well past the USB shaper's period
        /// and the Bluetooth tick, which poll it every few milliseconds while
        /// the transport runs.</summary>
        internal const long PersonaHapticReaderLiveMs = 500;

        /// <summary>Whether <paramref name="device"/> is playing a persona's
        /// haptic channels itself: its USB shaper (UAC channels 2/3) or its
        /// Bluetooth tick (report 0x32) polled the device's haptic ring
        /// within <see cref="PersonaHapticReaderLiveMs"/>. A DualShock 4 or a
        /// pad whose route is down has a ring nothing polls, so it takes the
        /// haptics as rumble instead (<see cref="PersonaHapticRumble"/>).
        /// Lock-free, any thread.</summary>
        internal static bool RendersPersonaHaptics(Guid device, long nowMs)
            => device != Guid.Empty
            && _personaHapticRings.TryGetValue(device, out var ring)
            && nowMs - ring.LastPolledMs <= PersonaHapticReaderLiveMs;

        /// <summary>The persona's microphone source, in preference order: a
        /// USB DualSense's real capture endpoint (WASAPI, container-matched),
        /// else a BT DualSense via the 0x31 HasMic Opus stream (TechAntohere
        /// protocol dump), else a USB DualShock 4's capture endpoint (a wired
        /// second model or a pad on Sony's adapter), else a BT DualShock 4's
        /// headset microphone (#528, SBC in its larger input reports, behind
        /// EnableDs4BtMic). A DualSense
        /// carries its own microphone and a DualShock 4 hears only a headset
        /// in its jack, so a DualSense on either link comes first. Mic is the
        /// WASAPI pick and BtMic the Bluetooth reader's, and at most one is
        /// set. A peer pad, marked Bluetooth and DualShock 4, takes no mic
        /// role.</summary>
        internal static (Guid Mic, string MicPath, Guid BtMic, string BtMicPath, bool BtMicIsDs4) PickPersonaMics(
            List<(Guid Guid, string Path, bool IsBt, bool IsDs4)> pads, bool btDualSenseMic, bool btDs4Mic)
        {
            foreach (var p in pads)
                if (!p.IsBt && !p.IsDs4) return (p.Guid, p.Path, Guid.Empty, null, false);
            if (btDualSenseMic)
                foreach (var p in pads)
                    if (p.IsBt && !p.IsDs4) return (Guid.Empty, null, p.Guid, p.Path, false);
            foreach (var p in pads)
                if (!p.IsBt && p.IsDs4) return (p.Guid, p.Path, Guid.Empty, null, false);
            if (btDs4Mic)
                foreach (var p in pads)
                    if (p.IsBt && p.IsDs4 && !(p.Path ?? "").StartsWith("peer://", StringComparison.Ordinal))
                        return (Guid.Empty, null, p.Guid, p.Path, true);
            return (Guid.Empty, null, Guid.Empty, null, false);
        }

        /// <summary>Called from the reconcile's desired-state pass with
        /// the slot's current Sony pad GUIDs, so the pacing-thread
        /// callback never walks settings. Also starts or moves the mic
        /// capture to the source <see cref="PickPersonaMics"/> names.</summary>
        internal static void RefreshPersonaTargets(PersonaFeed feed, int slot, int generation,
            List<(Guid Guid, string Path, bool IsBt, bool IsDs4)> pads, Thread audioWorker = null)
        {
            lock (_personaIoGate)
            {
                if (audioWorker != null && !IsCurrentAudioWorker(audioWorker)) return;
                DrainRetiredPersonaFeeds();
                if (!IsCurrentPersonaFeed(feed, slot, generation)) return;
                if (feed.NativeRouteGeneration != generation)
                {
                    StopPersonaMic(feed);
                    StopBtMic(feed);
                    StopUsbJack(feed);
                    feed.NativeRouteGeneration = generation;
                }
                RefreshPersonaTargetsOnWorker(feed, slot, generation, pads);
            }
        }

        private static void RefreshPersonaTargetsOnWorker(PersonaFeed feed, int slot, int generation,
            List<(Guid Guid, string Path, bool IsBt, bool IsDs4)> pads)
        {
            var guids = new Guid[pads.Count];
            for (int i = 0; i < pads.Count; i++) guids[i] = pads[i].Guid;
            Guid[] prior;
            lock (_personaFeedLock)
            {
                if (!IsCurrentPersonaFeedNoLock(feed, slot, generation)) return;
                lock (feed.CallbackGate)
                {
                    prior = feed.Targets;
                    feed.Targets = guids;
                    feed.RoutingPending = false;
                }
                ClearUnusedPersonaRingsNoLock(prior);
            }
            if (prior.Length != guids.Length)
                Engine.SdlDiagLog.WriteLine(
                    $"PERSONA targets slot={slot} count={guids.Length}"
                    + (guids.Length > 0 ? $" first={guids[0].ToString("N").Substring(0, 8)}" : ""));

            var (micPad, micPath, btMicPad, btMicPath, btMicIsDs4) =
                PickPersonaMics(pads, EnableBtMic, EnableDs4BtMic);
            // A capture Windows ended, by another format or an audio service
            // restart, is opened again.
            if (micPad != feed.MicPadGuid || feed.Mic is EndpointCapture { Lost: true })
            {
                StopPersonaMic(feed);
                if (micPad != Guid.Empty) StartPersonaMic(feed, micPad, micPath, slot, generation);
            }

            // USB jack reader for Follow Headphone Jack: the status byte
            // never reaches us through SDL, so read it ourselves from the
            // first USB DS5 pad. Runs whenever the persona feed does,
            // symmetric with the BT reader.
            Guid usbJackPad = Guid.Empty; string usbJackPath = null;
            foreach (var p in pads)
                if (!p.IsBt && !p.IsDs4
                    && !(p.Path ?? "").StartsWith("peer://", StringComparison.Ordinal))
                { usbJackPad = p.Guid; usbJackPath = p.Path; break; }
            // Compare, stop and start as ONE transaction per lane. Two
            // reconcile passes overlapping could otherwise both read the old
            // pad guid, both stop, and both start: whichever published its
            // handle first would have it overwritten by the other, and its
            // reader would then decline to close (the generation moved on)
            // and run forever with nothing able to stop it, because no
            // later pass can see a feed's superseded thread. Monitor is
            // re-entrant, so the Stop/Start pair below re-taking this same
            // lock is free.
            lock (feed.HidLaneLock)
            {
                if (PersonaLaneRestarts(usbJackPad, feed.UsbJackPadGuid, feed.UsbJackRetryPad,
                                        feed.UsbJackRetryAfterTick, Environment.TickCount64))
                {
                    StopUsbJack(feed);
                    if (usbJackPad != Guid.Empty) StartUsbJack(feed, usbJackPad, usbJackPath, generation);
                }

                if (PersonaLaneRestarts(btMicPad, feed.BtMicPadGuid, feed.BtMicRetryPad,
                                      feed.BtMicRetryAfterTick, Environment.TickCount64))
                {
                    // A Bluetooth DualSense that stays in this pass keeps its
                    // sink, whose next tick closes the session on the
                    // stream's own counters (ManageDs5MicOpen: the feed no
                    // longer names the pad). The stop path's close carries a
                    // counter of 0, which would jump the session's counter
                    // while that sink streams (#300).
                    StopBtMic(feed, closeSession: !SinkClosesBtMicSession(feed.BtMicPadGuid, pads));
                    if (btMicPad != Guid.Empty) StartBtMic(feed, btMicPad, btMicPath, generation, btMicIsDs4);
                }
            }
        }

        internal sealed class PersonaReader
        {
            public readonly object Gate = new();
            public System.Threading.Thread Thread;
            public IntPtr Handle;
            public System.Threading.Tasks.Task Cancellation = System.Threading.Tasks.Task.CompletedTask;
        }

        private static void CancelPersonaReader(PersonaReader reader)
        {
            if (reader == null) return;
            lock (reader.Gate)
                if (reader.Handle != IntPtr.Zero) NativeMethods.CancelIoEx(reader.Handle, IntPtr.Zero);
            reader.Cancellation = System.Threading.Tasks.Task.Run(() =>
            {
                // Also cancel a read admitted just after the first request.
                // This gate is separate from the lane's stop/write gate.
                while (reader.Thread.IsAlive)
                {
                    lock (reader.Gate)
                    {
                        if (reader.Handle == IntPtr.Zero) return;
                        NativeMethods.CancelIoEx(reader.Handle, IntPtr.Zero);
                    }
                    if (reader.Thread.Join(25)) return;
                }
            });
        }

        private static void ClosePersonaReader(PersonaFeed feed, PersonaReader reader, bool bluetooth)
        {
            lock (feed.HidLaneLock)
            {
                if (bluetooth && ReferenceEquals(feed.BtMicReader, reader))
                {
                    feed.BtMicReader = null;
                    feed.BtMicHandle = IntPtr.Zero;
                }
                else if (!bluetooth && ReferenceEquals(feed.UsbJackReader, reader))
                {
                    feed.UsbJackReader = null;
                    feed.UsbJackHandle = IntPtr.Zero;
                }
                lock (reader.Gate)
                {
                    var handle = reader.Handle;
                    reader.Handle = IntPtr.Zero;
                    if (handle != IntPtr.Zero) NativeMethods.CloseHandle(handle);
                }
            }
        }

        // A persona reader takes the lane's lock first and the callback gate
        // inside it, at every site. The stop path writes its close under the
        // lane's lock with a blocking write, and a reader that held the gate
        // while it waited for the lane's lock held HIDMaestro's pump, whose
        // FramesSubmitted handler takes the gate (OnPersonaFrames), for the
        // whole write. No holder of the gate waits on the lane's lock.
        internal static Action<PersonaFeed, bool> PersonaReaderOpening;
        internal static Action<PersonaFeed, bool, bool, byte[], int> PersonaReadBoundary;

        /// <summary>Whether the reconcile restarts a feed's Bluetooth
        /// microphone lane or USB jack lane: the wanted pad differs from the
        /// one the lane reads, unless the lane gave that pad up after a failed
        /// open and its retry deadline has not passed. The jack watch's rule
        /// (<see cref="EnsureJackWatch"/>), so a reconcile every five seconds
        /// cannot spin up a reader per pass.</summary>
        internal static bool PersonaLaneRestarts(Guid wanted, Guid current, Guid failedPad,
                                               long retryAfterTick, long now)
            => wanted != current
               && !(wanted != Guid.Empty && wanted == failedPad && now < retryAfterTick);

        /// <summary>A Bluetooth microphone reader whose open failed gives the
        /// lane up until <see cref="JackWatchRetryMs"/> has passed. With
        /// BtMicPadGuid clear, the sink's jack watch and the voice lane may
        /// take the pad meanwhile (<see cref="PersonaCoversJack"/>,
        /// <see cref="IsBtMicLaneActive"/>), and the first reconcile after the
        /// deadline starts a fresh reader. Only the first failure for a pad
        /// is logged, as the jack watch does.</summary>
        private static void NoteBtMicOpenFailed(PersonaFeed feed, int gen, int generation, string what)
        {
            bool first;
            lock (feed.HidLaneLock)
            {
                if (feed.Retired || feed.RouteGeneration != generation || feed.BtMicGen != gen) return;
                Guid pad = feed.BtMicPadGuid;
                first = feed.BtMicRetryPad != pad;
                feed.BtMicRetryPad = pad;
                feed.BtMicRetryAfterTick = Environment.TickCount64 + JackWatchRetryMs;
                feed.BtMicPadGuid = Guid.Empty;
                NoteBtMicLaneChanged();
            }
            if (first) Engine.SdlDiagLog.WriteLine("PERSONA " + what + " bt-reader open FAILED, retrying every "
                                                   + JackWatchRetryMs / 1000 + " s");
        }

        /// <summary>A Bluetooth microphone reader whose pad left its node:
        /// the lane gives the pad up with no retry deadline, so the next
        /// reconcile starts a reader that opens the pad again (and takes the
        /// open's deadline if the pad is still away).</summary>
        private static void NoteBtMicLost(PersonaFeed feed, int gen, int generation, string what, int error)
        {
            lock (feed.HidLaneLock)
            {
                if (feed.Retired || feed.RouteGeneration != generation || feed.BtMicGen != gen) return;
                feed.BtMicPadGuid = Guid.Empty;
                NoteBtMicLaneChanged();
            }
            Engine.SdlDiagLog.WriteLine("PERSONA " + what + " bt-reader read ended error=" + error + ", reopening at the next pass");
        }

        /// <summary>The USB jack reader's twin of
        /// <see cref="NoteBtMicLost"/>.</summary>
        private static void NoteUsbJackLost(PersonaFeed feed, int gen, int generation, int error)
        {
            lock (feed.HidLaneLock)
            {
                if (feed.Retired || feed.RouteGeneration != generation || feed.UsbJackGen != gen) return;
                feed.UsbJackPadGuid = Guid.Empty;
            }
            Engine.SdlDiagLog.WriteLine("PERSONA jack usb-reader read ended error=" + error + ", reopening at the next pass");
        }

        /// <summary>The USB jack reader's twin of
        /// <see cref="NoteBtMicOpenFailed"/>: with UsbJackPadGuid clear, the
        /// sink's jack watch reads the pad until the reconcile retries.</summary>
        private static void NoteUsbJackOpenFailed(PersonaFeed feed, int gen, int generation)
        {
            bool first;
            lock (feed.HidLaneLock)
            {
                if (feed.Retired || feed.RouteGeneration != generation || feed.UsbJackGen != gen) return;
                Guid pad = feed.UsbJackPadGuid;
                first = feed.UsbJackRetryPad != pad;
                feed.UsbJackRetryPad = pad;
                feed.UsbJackRetryAfterTick = Environment.TickCount64 + JackWatchRetryMs;
                feed.UsbJackPadGuid = Guid.Empty;
            }
            if (first) Engine.SdlDiagLog.WriteLine("PERSONA jack usb-reader open FAILED, retrying every "
                                                   + JackWatchRetryMs / 1000 + " s");
        }

        /// <summary>Start a synchronous reader for microphone input reports.
        /// The BT tick sends the open command through the sink's writer.</summary>
        private static void StartBtMic(PersonaFeed feed, Guid padGuid, string hidPath, int generation, bool isDs4 = false)
        {
          lock (feed.HidLaneLock)
          {
            if (feed.Retired || feed.RouteGeneration != generation) return;
            feed.BtMicStop = false;
            feed.BtMicRxFrames = 0;
            feed.BtMicPadGuid = padGuid;
            NoteBtMicLaneChanged();
            feed.BtMicIsDs4 = isDs4;
            int gen = System.Threading.Interlocked.Increment(ref feed.BtMicGenBox);
            feed.BtMicGen = gen;
            var th = new System.Threading.Thread(() =>
            {
                if (isDs4) Ds4BtMicLoop(feed, hidPath, gen, generation);
                else BtMicLoop(feed, hidPath, gen, generation);
            })
            {
                IsBackground = true,
                Name = "PersonaBtMic",
                Priority = System.Threading.ThreadPriority.AboveNormal,
            };
            feed.BtMicThread = th;
            th.Start();
          }
            Engine.SdlDiagLog.WriteLine("PERSONA mic bt-reader start pad=" + padGuid.ToString("N").Substring(0, 8));
        }

        private static void StartUsbJack(PersonaFeed feed, Guid padGuid, string hidPath, int generation)
        {
            lock (feed.HidLaneLock)
            {
                if (feed.Retired || feed.RouteGeneration != generation) return;
                feed.UsbJackStop = false;
                feed.UsbJackPadGuid = padGuid;
                int gen = System.Threading.Interlocked.Increment(ref feed.UsbJackGenBox);
                feed.UsbJackGen = gen;
                var th = new System.Threading.Thread(() => UsbJackLoop(feed, hidPath, gen, generation))
                { IsBackground = true, Name = "PadForge.PersonaUsbJack" };
                feed.UsbJackThread = th;
                th.Start();
            }
            Engine.SdlDiagLog.WriteLine("PERSONA jack usb-reader start pad=" + padGuid.ToString("N").Substring(0, 8));
        }

        private static void StopUsbJack(PersonaFeed feed)
        {
            lock (feed.HidLaneLock)
            {
                // Retire the generation FIRST: a Start racing this Stop resets
                // UsbJackStop, and only the generation can still tell the old
                // loop that it no longer owns the lane.
                feed.UsbJackGen = 0;
                feed.UsbJackStop = true;
                var reader = feed.UsbJackReader;
                feed.UsbJackReader = null;
                feed.UsbJackHandle = IntPtr.Zero;
                feed.UsbJackThread = null;
                feed.UsbJackPadGuid = Guid.Empty;
                CancelPersonaReader(reader);
            }
        }

        /// <summary>Reads the USB DS5 input report 0x01 and notes the
        /// PluggedHeadphones bit (struct offset 53 bit 0, raw byte 54)
        /// for the Follow Headphone Jack route. Read-only: this handle
        /// never writes, so it cannot collide with the effect writer's
        /// single-writer contract.</summary>
        private static void UsbJackLoop(PersonaFeed feed, string hidPath, int gen, int generation)
        {
            PersonaReaderOpening?.Invoke(feed, false);
            IntPtr h = NativeMethods.OpenHidSync(hidPath);
            if (h == IntPtr.Zero || h == new IntPtr(-1))
            {
                NoteUsbJackOpenFailed(feed, gen, generation);
                return;
            }
            // A slow open can complete after this lane was retired (or
            // restarted). Publishing the handle then would hand it to a
            // newer reader; close our own and leave instead. Check-then-
            // publish is atomic under the lane lock, so a Stop can no longer
            // slip between the check and the publish and miss this handle.
            var reader = new PersonaReader { Thread = System.Threading.Thread.CurrentThread, Handle = h };
            Guid padGuid;
            lock (feed.HidLaneLock)
            {
                if (feed.Retired || feed.RouteGeneration != generation || feed.UsbJackGen != gen) { NativeMethods.CloseHandle(h); return; }
                feed.UsbJackHandle = h;
                feed.UsbJackReader = reader;
                feed.UsbJackRetryPad = Guid.Empty;
                padGuid = feed.UsbJackPadGuid;
            }
            try
            {
                var report = new byte[64];
                bool haveLast = false; bool last = false;
                // Read through the LOCAL handle throughout: the shared field
                // belongs to whichever generation currently owns the lane.
                while (!feed.Retired && feed.RouteGeneration == generation && !feed.UsbJackStop && feed.UsbJackGen == gen)
                {
                    PersonaReadBoundary?.Invoke(feed, false, true, report, 0);
                    bool read = NativeMethods.ReadFileSync(h, report, report.Length, out int got, out int error);
                    read = ReadOrFault(padGuid, read, ref error);
                    PersonaReadBoundary?.Invoke(feed, false, false, report, got);
                    if (!read || got < 55)
                    {
                        if (feed.UsbJackStop || feed.UsbJackGen != gen) break;
                        if (!read && ReadEndsReader(error)) { NoteUsbJackLost(feed, gen, generation, error); break; }
                        System.Threading.Thread.Sleep(50);
                        continue;
                    }
                    lock (feed.HidLaneLock)
                    lock (feed.CallbackGate)
                    {
                        if (feed.Retired || feed.RouteGeneration != generation || feed.UsbJackGen != gen) break;
                        if (report[0] != 0x01) continue;
                        bool plugged = (report[54] & 0x01) != 0;
                        if (!haveLast || plugged != last)
                        {
                            haveLast = true; last = plugged;
                            NoteHeadphoneJack(padGuid, plugged);
                            Engine.SdlDiagLog.WriteLine("PERSONA jack usb plugged=" + plugged);
                        }
                    }
                }
            }
            finally
            {
                ClosePersonaReader(feed, reader, false);
            }
        }

        /// <summary>Whether a Bluetooth DualSense whose microphone lane stops
        /// stays among the pads a persona feeds, so its sink stays and closes
        /// the session through its own stream.</summary>
        internal static bool SinkClosesBtMicSession(Guid pad, List<(Guid Guid, string Path, bool IsBt, bool IsDs4)> pads)
        {
            if (pad == Guid.Empty || pads == null) return false;
            foreach (var p in pads)
                if (p.Guid == pad && p.IsBt && !p.IsDs4) return true;
            return false;
        }

        /// <summary>Stops a feed's Bluetooth microphone lane. The close goes
        /// on the reader's handle unless <paramref name="closeSession"/> is
        /// false: the lane-restart path passes false while the pad's sink
        /// stays to close the session itself.</summary>
        private static void StopBtMic(PersonaFeed feed, bool closeSession = true)
        {
          lock (feed.HidLaneLock)
          {
            // Retire the generation first (see StopUsbJack).
            feed.BtMicGen = 0;
            feed.BtMicStop = true;
            var h = feed.BtMicHandle;
            var reader = feed.BtMicReader;
            feed.BtMicReader = null;
            feed.BtMicHandle = IntPtr.Zero;
            // Send the mic CLOSE on the reader's own handle. The BT tick's
            // close path needs a live sink, and a slot switched to a
            // non-composite profile tears the sink down before a tick can
            // run, leaving the pad's mic session latched open (observed
            // 2026-07-31: a slot switch orphaned the session and wedged the
            // pad until power-cycle). The handle is still valid here, and
            // stays valid: as in StopUsbJack, this method CANCELS the
            // pending read rather than closing, and the reader thread that
            // opened the handle is the one that closes it. A DualShock 4 has
            // no session to close: its reader withdraws its want on the way
            // out, and the effects writer's next report carries 0xA0.
            if (closeSession && h != IntPtr.Zero && !feed.BtMicIsDs4)
            {
                try
                {
                    // Through the single-source builder, resolved for the
                    // MIC pad (Targets[0] could be a different device's
                    // configured buffer length). This path runs at
                    // retirement and at a route generation change, where the
                    // session's rolling counter died with the sink this path
                    // outlives, so the close carries 0, the value the session
                    // ends on. A pad whose sink stays gets no close here.
                    var close = new byte[Ds5HapticBtReportSize];
                    FillDs5MicToggle(close, false, feed.Slot, feed.BtMicPadGuid, 0);
                    NativeMethods.WriteFileSyncBestEffort(h, close, Ds5HapticBtReportSize);
                    Engine.SdlDiagLog.WriteLine("PERSONA mic CLOSE sent (reader handle, stop path)");
                }
                catch { }
            }
            // Cancel only once the close is on the wire. CancelPersonaReader
            // arms a loop that repeats its cancel until the reader thread
            // exits, and that thread cannot exit while this method holds the
            // lane lock, so canceling first aborted the very close write this
            // block exists to deliver and left the pad's mic session latched.
            CancelPersonaReader(reader);
            feed.BtMicThread = null;
            feed.BtMicPadGuid = Guid.Empty;
            NoteBtMicLaneChanged();
          }
        }

        private static void BtMicLoop(PersonaFeed feed, string hidPath, int gen, int generation)
        {
            PersonaReaderOpening?.Invoke(feed, true);
            IntPtr h = NativeMethods.OpenHidSync(hidPath);
            if (h == IntPtr.Zero || h == new IntPtr(-1))
            {
                NoteBtMicOpenFailed(feed, gen, generation, "mic");
                return;
            }
            // Retired (or restarted) while our open was in flight: close
            // our own handle rather than publishing it over the live
            // reader's. See UsbJackLoop; atomic under the lane lock there
            // and here for the same reason.
            var reader = new PersonaReader { Thread = System.Threading.Thread.CurrentThread, Handle = h };
            Guid padGuid;
            lock (feed.HidLaneLock)
            {
                if (feed.Retired || feed.RouteGeneration != generation || feed.BtMicGen != gen) { NativeMethods.CloseHandle(h); return; }
                feed.BtMicHandle = h;
                feed.BtMicReader = reader;
                feed.BtMicRetryPad = Guid.Empty;
                padGuid = feed.BtMicPadGuid;
            }
            try
            {
                // Channel count is BtMicChannels, whose own doc block below
                // records the wire evidence. The decoder is built from that
                // constant so the two can never disagree.
                var dec = OpusCodecFactory.CreateDecoder(Rate, BtMicChannels);
                bool decoderStale = false;
                var report = new byte[547]; // the largest Sony BT report. The DS5's 0x31 input is 78 bytes.
                var pcm = new short[BtMicFrameSamples * BtMicChannels];
                var outBuf = new byte[BtMicFrameSamples * 4];
                var rateFix = new MicRateState();
                long lastLog = 0;
                int lastBuffered = 0;
                // Local handle + generation, exactly as UsbJackLoop documents.
                while (!feed.Retired && feed.RouteGeneration == generation && !feed.BtMicStop && feed.BtMicGen == gen)
                {
                    PersonaReadBoundary?.Invoke(feed, true, true, report, 0);
                    bool read = NativeMethods.ReadFileSync(h, report, report.Length, out int got, out int error);
                    read = ReadOrFault(padGuid, read, ref error);
                    PersonaReadBoundary?.Invoke(feed, true, false, report, got);
                    lock (feed.HidLaneLock)
                    lock (feed.CallbackGate)
                        if (feed.Retired || feed.RouteGeneration != generation || feed.BtMicGen != gen) break;
                    if (!read || got < 78)
                    {
                        if (feed.BtMicStop || feed.BtMicGen != gen) break;
                        if (!read && ReadEndsReader(error)) { NoteBtMicLost(feed, gen, generation, "mic", error); break; }
                        System.Threading.Thread.Sleep(50);
                        continue;
                    }
                    if (report[0] != 0x31) continue;
                    if ((report[1] & 0x02) == 0)
                    {
                        // A plain state report (no mic payload). Sample the
                        // pad's audio status byte while we have it: duaLib
                        // dataStructures.h /*53.0*/ PluggedHeadphones,
                        // /*53.1*/ PluggedMic, /*53.2*/ MicMuted ("muted by
                        // powersave/mute command"). Packet starts at data[2]
                        // on BT, so packet 53 is report[55].
                        if (got >= 56)
                        {
                            lock (feed.HidLaneLock)
                            lock (feed.CallbackGate)
                            {
                                if (feed.Retired || feed.RouteGeneration != generation || feed.BtMicGen != gen) break;
                                feed.Diag.MicPadStatus = report[55];
                                NoteHeadphoneJack(padGuid, (report[55] & 0x01) != 0);
                            }
                        }
                        continue;
                    }
                    // Idle skip. With no consumer draining the capture
                    // endpoint the HM ring fills, and every frame we decode
                    // is then thrown away by the whole-block guard further
                    // down. Measured idling on hardware:
                    // blocksDropped=13846 of ~15000 received, so ~92% of
                    // the decodes plus their gain, interleave and RMS
                    // passes were pure waste at 100 frames/s. That is free
                    // on a desktop and is not free on the Atom x5-Z8350
                    // floor this app supports.
                    //
                    // While no host stream is open the ring counts as full
                    // once it holds one block (MicTakesBlock), so a consumer
                    // that opens the endpoint finds one block at once and no
                    // lead of older audio. While one is open the skip
                    // follows the ring's own drain (MicSkipsDecode): a frame
                    // is decoded whenever the ring has room or drained since
                    // the last frame, so the skip never silences a host that
                    // reads, whatever the stream's state says.
                    //
                    // The reader loop itself keeps running either way: the
                    // session stays open and the pad's audio status byte
                    // above stays fresh. Only the decode is skipped.
                    var mic = feed.Audio.Microphone;
                    int outCh = Math.Max(1, mic.Channels);
                    if (!_micGuardDisabled
                        && MicSkipsDecode(MicRingBytes(mic), mic.BufferedBytes, MicBlockBytes(mic), mic.IsStreaming, ref lastBuffered)
                        && !PadForge.Services.VoiceMacroService.PadMicWanted(padGuid))
                    {
                        // Count the frame anyway. It arrived, we simply chose
                        // not to decode it, and rxFrames is how a reader tells
                        // a live lane from a dead one.
                        feed.BtMicRxFrames++;
                        feed.Diag.MicBlocksDropped++;
                        decoderStale = true;
                        // The periodic report below sits after the decode, so
                        // skipping it would take the whole mic lane dark in the
                        // log for as long as no consumer is listening. Emit the
                        // idle heartbeat on the same cadence instead.
                        long nowIdle = Environment.TickCount64;
                        if (nowIdle - lastLog >= 2000)
                        {
                            lastLog = nowIdle;
                            Engine.SdlDiagLog.WriteLine("PERSONA mic slot=" + feed.Slot + " IDLE decode skipped (no consumer)"
                                + " rxFrames=" + feed.BtMicRxFrames
                                + " blocksDropped=" + feed.Diag.MicBlocksDropped
                                + " buffered=" + mic.BufferedBytes + "/" + MicRingBytes(mic)
                                + " padMuted=" + ((feed.Diag.MicPadStatus & 0x04) != 0));
                        }
                        continue;
                    }

                    // The decoder carries state across packets, so resuming after a
                    // skipped run must not feed the decoder a stream with a
                    // hole in it. Reset once on resume and start clean.
                    if (decoderStale) { dec.ResetState(); decoderStale = false; }

                    int n;
                    try { n = dec.Decode(report.AsSpan(3, BtMicPayloadBytes), pcm.AsSpan(), BtMicFrameSamples, false); }
                    catch { continue; }
                    if (n <= 0) continue;
                    feed.BtMicRxFrames++;
                    // Voice macros (issue #317): the pad's phrases ride the pad,
                    // and this tee is how its Bluetooth microphone reaches that
                    // pad's own recognition session. Pre-gain, because MicGain
                    // shapes what Windows hears, not what recognition should.
                    // Voice sessions own their retirement. Their lock must stay
                    // outside the persona gates. Keep the reader's captured pad.
                    if (!feed.Retired && feed.RouteGeneration == generation && feed.BtMicGen == gen
                        && PadForge.Services.VoiceMacroService.PadMicWanted(padGuid))
                        PadForge.Services.VoiceMacroService.SubmitPadMic48k(padGuid, pcm.AsSpan(0, n * BtMicChannels), BtMicChannels);
                    int samples = n * BtMicChannels;
                    int peak = 0; long sumSq = 0;
                    for (int i = 0; i < samples; i++) { int a = pcm[i]; if (a < 0) a = -a; if (a > peak) peak = a; sumSq += (long)pcm[i] * pcm[i]; }
                    if (peak > feed.Diag.MicPeak) feed.Diag.MicPeak = peak;
                    // Decode-correctness probe: the codec TOC (first payload
                    // byte) encodes config/stereo/frame-count and is near
                    // constant for a fixed-format stream. A stable TOC means
                    // the 71-byte frame is being read at the right offset; a
                    // scattered TOC means we are feeding the decoder bytes
                    // that are not the start of an encoded packet, which decodes
                    // as noise while silence frames still decode to zeros.
                    feed.Diag.MicToc = report[3];
                    if (report[3] != feed.Diag.MicTocFirst) { if (feed.Diag.MicTocFirst == 0xFFFF) feed.Diag.MicTocFirst = report[3]; else feed.Diag.MicTocVary++; }
                    feed.Diag.MicRmsAcc += sumSq / Math.Max(1, samples);
                    feed.Diag.MicRmsCount++;
                    float gain = feed.MicMuted ? 0f : feed.MicGain;
                    // The composite's capture endpoint is 2 ch / 48 kHz, the
                    // same shape the pad encodes, so stereo passes straight
                    // through. A mono endpoint gets the channel average.
                    for (int i = 0; i < n; i++)
                    {
                        if (outCh >= BtMicChannels)
                        {
                            for (int c = 0; c < outCh; c++)
                            {
                                int src = i * BtMicChannels + Math.Min(c, BtMicChannels - 1);
                                short s16 = (short)Math.Clamp(pcm[src] * gain, short.MinValue, short.MaxValue);
                                int o = (i * outCh + c) * 2;
                                outBuf[o] = (byte)s16;
                                outBuf[o + 1] = (byte)(s16 >> 8);
                            }
                        }
                        else
                        {
                            int mix = (pcm[i * BtMicChannels] + pcm[i * BtMicChannels + 1]) / 2;
                            short s16 = (short)Math.Clamp(mix * gain, short.MinValue, short.MaxValue);
                            outBuf[i * 2] = (byte)s16;
                            outBuf[i * 2 + 1] = (byte)(s16 >> 8);
                        }
                    }
                    // Bisect probe (PADFORGE_MICTONE=1): replace the decoded
                    // capture with a known 440 Hz half-scale sine. If Windows
                    // then receives a clean tone, our submit path and HM are
                    // sound and the fault is upstream in the decode. If it
                    // still receives noise, the corruption is below Submit.
                    if (_micToneProbe)
                    {
                        for (int i = 0; i < n; i++)
                        {
                            short s16 = (short)(Math.Sin(_micTonePhase) * _micToneAmp);
                            _micTonePhase += 2 * Math.PI * 440.0 / Rate;
                            if (_micTonePhase > 2 * Math.PI) _micTonePhase -= 2 * Math.PI;
                            for (int c = 0; c < outCh; c++)
                            {
                                int o = (i * outCh + c) * 2;
                                outBuf[o] = (byte)s16;
                                outBuf[o + 1] = (byte)(s16 >> 8);
                            }
                        }
                    }
                    // A virtual DualShock 4 declares a 16 kHz mono microphone,
                    // and this lane submitted 48 kHz blocks to it, which played
                    // three times too slow (#528). The USB lane already converts
                    // to the endpoint's rate, and now this one does too.
                    int subFrames = mic.SampleRateHz > 0 && mic.SampleRateHz != Rate
                        ? ConvertMicBlockRate(outBuf, n, outCh, mic.SampleRateHz, rateFix)
                        : n;
                    // Measure EXACTLY what leaves us, post-gain and post-
                    // interleave, so the submitted bytes can be compared with
                    // a consumer-side capture without inference.
                    int subBytes = subFrames * outCh * 2;
                    long subSq = 0; int subPeak = 0;
                    for (int i = 0; i + 1 < subBytes; i += 2)
                    {
                        short v = (short)(outBuf[i] | (outBuf[i + 1] << 8));
                        int a = v < 0 ? -v : v;
                        if (a > subPeak) subPeak = a;
                        subSq += (long)v * v;
                    }
                    feed.Diag.SubRmsAcc += subSq / Math.Max(1, subBytes / 2);
                    feed.Diag.SubRmsCount++;
                    if (subPeak > feed.Diag.SubPeak) feed.Diag.SubPeak = subPeak;
                    // Submit WHOLE blocks only. HM's mic ring truncates a submit
                    // to its free byte count, and that count is computed as
                    // (capacity - 1 - buffered), so it can be ODD. A partial
                    // copy ending mid-frame misaligns the ring permanently:
                    // every later sample is then read one byte off, the low
                    // byte becomes the high byte, and quiet audio arrives as a
                    // full-scale sawtooth. Diagnosed 2026-07-31 by submitting a
                    // known 440 Hz sine at amplitude 1000 and reading the
                    // captured samples back: a ramp stepping +0.445 per sample
                    // and wrapping at +/-1, which is exactly our per-sample
                    // delta (57 units) promoted by 256. Dropping a whole block
                    // costs 10 ms of capture and keeps the stream aligned;
                    // letting it truncate costs every sample thereafter.
                    // HM v1.4.1 (HM#41) fixed the ring-side truncation, so this
                    // guard is redundant against that build and later. Kept as
                    // defense in depth: it costs one comparison per 10 ms block
                    // and it protects against an older SDK being dropped in.
                    // PADFORGE_MICNOGUARD=1 disables it, which is how HM's fix
                    // was verified here rather than merely assumed.
                    if (_micGuardDisabled || MicTakesBlock(mic, subBytes))
                    {
                        lock (feed.HidLaneLock)
                        lock (feed.CallbackGate)
                        {
                            if (feed.Retired || feed.RouteGeneration != generation || feed.BtMicGen != gen) break;
                            mic.Submit(outBuf.AsSpan(0, subBytes));
                        }
                    }
                    else
                    {
                        feed.Diag.MicBlocksDropped++;
                    }
                    long now2 = Environment.TickCount64;
                    if (now2 - lastLog >= 2000)
                    {
                        lastLog = now2;
                        int subRms = feed.Diag.SubRmsCount > 0 ? (int)Math.Sqrt(feed.Diag.SubRmsAcc / feed.Diag.SubRmsCount) : 0;
                        Engine.SdlDiagLog.WriteLine("PERSONA mic slot=" + feed.Slot + " blocksDropped=" + feed.Diag.MicBlocksDropped
                            + " buffered=" + mic.BufferedBytes + "/" + MicRingBytes(mic));
                        Engine.SdlDiagLog.WriteLine("PERSONA mic slot=" + feed.Slot + " SUBMITTED rms=" + subRms
                            + " peak=" + feed.Diag.SubPeak + "  (normalized rms=" + (subRms / 32768.0).ToString("F4") + ")");
                        feed.Diag.SubRmsAcc = 0; feed.Diag.SubRmsCount = 0; feed.Diag.SubPeak = 0;
                        int rms = feed.Diag.MicRmsCount > 0 ? (int)Math.Sqrt(feed.Diag.MicRmsAcc / feed.Diag.MicRmsCount) : 0;
                        feed.Diag.MicRmsAcc = 0; feed.Diag.MicRmsCount = 0;
                        Engine.SdlDiagLog.WriteLine("PERSONA mic slot=" + feed.Slot + " rms=" + rms + " peak=" + feed.Diag.MicPeak
                            + " toc=0x" + feed.Diag.MicToc.ToString("X2")
                            + " tocFirst=0x" + (feed.Diag.MicTocFirst == 0xFFFF ? 0 : feed.Diag.MicTocFirst).ToString("X2")
                            + " tocVary=" + feed.Diag.MicTocVary);
                        byte st = feed.Diag.MicPadStatus;
                        Engine.SdlDiagLog.WriteLine("PERSONA mic slot=" + feed.Slot + " padMuted=" + ((st & 0x04) != 0)
                            + " padMicPlugged=" + ((st & 0x02) != 0)
                            + " padHeadphones=" + ((st & 0x01) != 0)
                            + " statusByte=0x" + st.ToString("X2"));
                        Engine.SdlDiagLog.WriteLine("PERSONA mic slot=" + feed.Slot + " rxFrames=" + feed.BtMicRxFrames
                            + " buffered=" + mic.BufferedBytes
                            + " hostStreaming=" + mic.IsStreaming
                            + " peak=" + feed.Diag.MicPeak
                            + " gain=" + (feed.MicMuted ? 0f : feed.MicGain).ToString("F2"));
                        feed.Diag.MicPeak = 0;
                    }
                }
            }
            finally
            {
                ClosePersonaReader(feed, reader, true);
            }
        }

        /// <summary>BT DualSense mic: ON. Opening the mic makes the pad
        /// interleave 0x31 reports whose payload is a 71-byte Opus packet
        /// in place of controller state (header bit0 = HasHID, bit1 =
        /// HasMic). The SDL fork skips HasMic reports in state parsing
        /// (hifihedgehog/SDL#20, fork 3b05bea261), so the mic session does
        /// not corrupt input. The full-scale noise seen on 2026-07-31 came
        /// from decoding the stream as stereo, not from HIDMaestro's ISO IN
        /// reply: 0f01755f went back to the mono decode (see BtMicChannels)
        /// and re-enabled the mic. The close scrub stays as hygiene for pads
        /// left open by older builds. Setting this false turns the mic lane
        /// off (RefreshPersonaTargetsOnWorker and ManageDs5MicOpen both read
        /// it).</summary>
        private const bool EnableBtMic = true;

        /// <summary>DualSense BT mic frame shape: one 71-byte Opus packet
        /// per input report, CELT 10 ms.
        ///
        /// MONO, and do not "fix" this to stereo. The Opus TOC on every
        /// frame is 0xD4, whose stereo bit IS set, and reading that byte
        /// as authority is exactly the mistake made on 2026-07-31: the
        /// decoder was switched to stereo and Windows received full-scale
        /// noise. A mono decoder decoding a stereo-flagged packet is legal
        /// and yields a correct downmix, which is what this stream needs.
        /// Measured at the consumer (WASAPI probe on the composite's
        /// capture endpoint), same pad, same session:
        ///   stereo -> peak 1.0000, rms 0.5118, 6.5% near full scale
        ///   mono   -> peak 0.2207, rms 0.0208, 0% near full scale
        /// Change this constant only with a consumer-side measurement in
        /// hand, never from the TOC.</summary>
        internal const int BtMicChannels = 1;
        private const int BtMicFrameSamples = 480;   // 10 ms at 48 kHz
        private const int BtMicPayloadBytes = 71;

        private static readonly bool _micToneProbe =
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PADFORGE_MICTONE"));
        private static double _micTonePhase;
        /// <summary>PADFORGE_MICTONE carries the amplitude, so transparency
        /// can be probed at the LEVEL real speech actually arrives at, not
        /// only at a loud one.</summary>
        private static readonly int _micToneAmp =
            int.TryParse(Environment.GetEnvironmentVariable("PADFORGE_MICTONE"), out var a) && a > 1 ? a : 16000;

        private static readonly bool _micGuardDisabled =
            Environment.GetEnvironmentVariable("PADFORGE_MICNOGUARD") == "1";
        /// <summary>Finds the feed whose Bluetooth mic source is this pad.
        /// Sinks are few and this runs once per 10.667 ms tick, so a scan is
        /// fine.</summary>
        private static PersonaFeed FindFeedForBtMicPad(Guid padGuid)
        {
            foreach (var kv in SnapshotPersonaFeedEntries())
                if (kv.Value.BtMicPadGuid == padGuid) return kv.Value;
            return null;
        }

        /// <summary>The single pad whose Bluetooth mic currently feeds a
        /// persona capture endpoint, when unambiguous (issue #317): an
        /// endpoint recognition through the persona's headset mic also
        /// lights the pad's own Voice Macros preview through this bridge.
        /// With several persona mics live, attribution is ambiguous and
        /// the bridge stays quiet.</summary>
        internal static bool TryGetSoleBtMicPad(out Guid padGuid)
        {
            padGuid = Guid.Empty;
            foreach (var kv in SnapshotPersonaFeedEntries())
            {
                if (kv.Value.BtMicPadGuid == Guid.Empty) continue;
                if (padGuid != Guid.Empty) { padGuid = Guid.Empty; return false; }
                padGuid = kv.Value.BtMicPadGuid;
            }
            return padGuid != Guid.Empty;
        }

        /// <summary>Raised when a pad's Bluetooth microphone lane starts or
        /// stops, or a persona feed that carries one is published or
        /// retired, which is what <see cref="IsBtMicLaneActive"/> reads. Any
        /// thread, under the feed's locks. Handlers must not block.</summary>
        internal static event Action BtMicLaneChanged;

        private static void NoteBtMicLaneChanged()
        {
            try { BtMicLaneChanged?.Invoke(); } catch { }
        }

        /// <summary>True while a pad's Bluetooth mic decode lane is up
        /// (issue #317). A pad recognition session exists only while its
        /// embedded microphone is actually reachable through this lane.</summary>
        internal static bool IsBtMicLaneActive(Guid padGuid)
        {
            if (padGuid == Guid.Empty) return false;
            foreach (var kv in SnapshotPersonaFeedEntries())
                if (kv.Value.BtMicPadGuid == padGuid) return true;
            return false;
        }

        private static void StartPersonaMic(PersonaFeed feed, Guid padGuid, string hidPath,
            int slot, int generation)
        {
            if (!IsCurrentPersonaFeed(feed, slot, generation)) return;
            IWaveIn candidate = null;
            try
            {
                var cap = candidate = PersonaMicCaptureFactory(hidPath);
                if (cap == null) return;
                if (!CapturePcmFormat.TryCreate(cap.WaveFormat, out var format)) return;
                cap.DataAvailable += (_, a) =>
                {
                    if (feed.Retired || feed.RouteGeneration != generation) return;
                    var mic = feed.Audio.Microphone;
                    float gain = feed.MicMuted ? 0f : feed.MicGain;
                    int inCh = format.Channels, outCh = mic.Channels;
                    int inStride = format.BlockAlign;
                    int frames = a.BytesRecorded / inStride;
                    if (frames <= 0) return;

                    // Endpoint frames → float at the persona's channel
                    // count, gain applied here so the resampler below is
                    // pure signal.
                    if (feed.MicFloatSrc.Length < frames * outCh)
                        feed.MicFloatSrc = new float[frames * outCh];
                    float Sample(int f, int c)
                        => format.Read(a.Buffer, f * inStride + c * format.BytesPerSample);
                    for (int f = 0; f < frames; f++)
                    {
                        if (outCh == 1 && inCh > 1)
                        {
                            // Downmix, don't truncate. Taking channel 0 alone
                            // loses everything the endpoint put on the right,
                            // and a headset whose capture sits on one side
                            // came through silent. The Bluetooth mic path has
                            // averaged since it shipped; this is its twin.
                            float sum = 0f;
                            for (int c = 0; c < inCh; c++) sum += Sample(f, c);
                            feed.MicFloatSrc[f] = sum / inCh * gain;
                            continue;
                        }
                        for (int c = 0; c < outCh; c++)
                            feed.MicFloatSrc[f * outCh + c] = Sample(f, Math.Min(c, inCh - 1)) * gain;
                    }

                    // Rate-convert to the persona's declared mic rate. The
                    // DualSense matches the endpoint (48 kHz both sides,
                    // 1:1); the DS4 persona declares 16 kHz mono, and the
                    // old equality bail simply dropped every frame there,
                    // which is a silently dead virtual mic.
                    float[] outFloat = feed.MicFloatSrc;
                    int outFrames = frames;
                    if (format.SampleRate != mic.SampleRateHz)
                    {
                        if (feed.MicCarry.Length != outCh)
                        {
                            feed.MicCarry = new float[outCh];
                            feed.MicPhase = 0;
                        }
                        int capOut = (int)(frames * (double)mic.SampleRateHz / format.SampleRate) + 4;
                        if (feed.MicFloatDst.Length < capOut * outCh)
                            feed.MicFloatDst = new float[capOut * outCh];
                        double step = format.SampleRate / (double)mic.SampleRateHz;
                        double ph = feed.MicPhase;
                        outFrames = LinearResampleInterleaved(
                            feed.MicFloatSrc.AsSpan(0, frames * outCh), frames, outCh,
                            feed.MicFloatDst, step, ref ph, feed.MicCarry);
                        feed.MicPhase = ph;
                        outFloat = feed.MicFloatDst;
                        if (outFrames <= 0) return;
                    }

                    int need = outFrames * outCh * 2;
                    if (feed.MicScratch.Length < need) feed.MicScratch = new byte[need];
                    for (int i = 0; i < outFrames * outCh; i++)
                    {
                        short sVal = (short)Math.Clamp(outFloat[i] * 32767f, short.MinValue, short.MaxValue);
                        feed.MicScratch[i * 2] = (byte)sVal;
                        feed.MicScratch[i * 2 + 1] = (byte)(sVal >> 8);
                    }
                    lock (feed.CallbackGate)
                    {
                        if (feed.Retired || feed.RouteGeneration != generation) return;
                        // Whole blocks, and one block of lead while no host
                        // stream is open (MicTakesBlock), as the Bluetooth
                        // lanes submit.
                        if (MicTakesBlock(mic, need)) mic.Submit(feed.MicScratch.AsSpan(0, need));
                    }
                };
                cap.StartRecording();
                lock (_personaFeedLock)
                {
                    if (IsCurrentPersonaFeedNoLock(feed, slot, generation))
                    {
                        feed.Mic = cap;
                        feed.MicPadGuid = padGuid;
                        candidate = null;
                    }
                }
            }
            catch { }
            finally { DisposePersonaCapture(candidate); }
        }

        private static void StopPersonaMic(PersonaFeed feed)
        {
            var cap = feed.Mic;
            feed.Mic = null;
            feed.MicPadGuid = Guid.Empty;
            DisposePersonaCapture(cap);
        }

        /// <summary>Requests a sink reconcile and returns immediately. Call
        /// on device assignment changes and passthrough toggle changes.
        /// Safe from the UI thread: the worker does all device I/O. The
        /// worker also self-wakes every 5 s (DSY-v2's Validate cadence) to
        /// ride out hot-plugs and default-device changes.</summary>
        public static void Reconcile()
        {
            lock (_lock) EnsureThreads_NoLock();
            _workSignal.Set();
        }

        /// <summary>Refreshes routing on the existing worker after a profile
        /// transition. A stopped engine stays stopped.</summary>
        public static void RequestReconcile() => _workSignal.Set();

        /// <summary>Engine shutdown. Detaches all state under the lock, then
        /// disposes the transports outside it; the streaming threads observe
        /// <see cref="_running"/> and exit. Restartable: the next
        /// Reconcile / GetSlotSinkMixers call brings the threads back.</summary>
        public static void Shutdown()
        {
            List<Sink> drop;
            List<CaptureEntry> caps;
            lock (_lock)
            {
                _running = false;
                drop = _sinks.Values.ToList();
                _sinks.Clear();
                foreach (var s in drop)
                    if (SinkHasTransport(s) && !s.IsPeer) _speakerPathCleared.Add(s.DeviceGuid);
                caps = _captures.Values.ToList();
                _captures.Clear();
                lock (_remoteAudioGate)
                {
                    _remoteRings.Clear();
                    _remoteAudioDemand.Clear();
                    _remotePeerPath.Clear();
                }
                Array.Clear(_lastRouted, 0, _lastRouted.Length);
                lock (_jackLock)
                    foreach (var pad in _jackWatch.Keys.ToArray()) StopJackWatch_NoLock(pad);
            }
            _workSignal.Set();
            foreach (var s in drop) DisposeTransport(s);
            foreach (var c in caps) StopCaptureEntry(c);
            RequestRetiredPersonaDrain();
        }

        // ─────────────────────────────────────────────
        //  Sink lifecycle
        // ─────────────────────────────────────────────

        // A peer sink has no local transport; it's "alive" by virtue of being a
        // network shipper (its mix is pulled by the stream thread's peer lane).
        private static bool SinkHasTransport(Sink s) => s.Player != null || s.BtHandle != new IntPtr(-1);
        private static bool SinkAlive(Sink s) => !s.TransportFailed
            && (s.Player?.PlaybackState == PlaybackState.Playing || s.BtHandle != new IntPtr(-1) || s.IsPeer);

        /// <summary>Whether a slot's CURRENT macro configuration contains
        /// any PlaySound action. Wired by InputService to read the
        /// engine's MacroSnapshots (atomically swapped, safe from this
        /// worker). Demand is derived from this on every reconcile pass
        /// instead of latched at play time: the old HashSet latch was
        /// add-only, so one macro sound put the slot's transport into a
        /// keep-alive set for the rest of the process, surviving the
        /// macro's deletion and the device's unassignment. Config-derived
        /// demand keeps the property the latch was protecting (sinks
        /// persist across reconnects while a sound macro EXISTS) and adds
        /// the teardown it was missing, plus pre-building the transport so
        /// the first trigger doesn't fall into the pendingActivation drop.</summary>
        internal static Func<int, bool> SlotWantsMacroAudioProvider;

        /// <summary>Worker-only reconcile pass. The phases keep all device
        /// I/O outside <see cref="_lock"/> — a BT CreateFile on a sleeping
        /// pad can block for seconds, and with the old in-lock layout that
        /// froze the UI (Reconcile ran on the UI thread), the engine (macro
        /// placement) and the effects dispatcher (per-report
        /// WantsSpeakerPath) all at once.</summary>
        private static void ReconcileOnWorker(Thread worker)
        {
            if (!IsCurrentAudioWorker(worker)) return;
            // Phase 1 — desired state, no locks (SettingsManager and the
            // config provider take their own locks; never nest them under
            // ours).
            var desired = new List<(int Slot, Guid Guid, string Path, bool IsBt, bool IsDs4, bool PtOn, string MirrorSrc, bool RemoteFed, bool IsPeer, bool UsbDs4)>();
            for (int slot = 0; slot < MaxPads; slot++)
            {
                // Demand for macro audio is config-derived, never latched:
                // read outside _lock (the provider walks the engine's own
                // snapshot and takes no locks of ours).
                bool demand = SlotWantsMacroAudioProvider?.Invoke(slot) ?? false;
                if (!IsCurrentAudioWorker(worker)) return;
                // Persona demand: a composite VC on the slot builds its
                // pads' transports even with passthrough off and no
                // macros, exactly like the remote-audio demand. The same
                // walk refreshes the feed's target list so the pacing-
                // thread callback never touches settings.
                var personaFeed = SnapshotPersonaFeed(slot, out int personaGeneration);
                bool personaDemand = personaFeed != null;
                var personaPads = personaDemand ? new List<(Guid Guid, string Path, bool IsBt, bool IsDs4)>() : null;
                foreach (var (guid, ud) in EnumerateAssignedSonyPads(slot))
                {
                    var (ptOn, mirrorSrc) = ReadPassthroughConfig(slot, guid);
                    if (!IsCurrentAudioWorker(worker)) return;
                    // Remote output relay (#138): a "peer://" pad lives on another PC, so
                    // it has NO local transport. Build the SAME per-pad sink a local Sony
                    // pad gets — MacroMixer (test tone + slot macros) + passthrough Capture
                    // + SinkSource — but mark it IsPeer so its "transport" is the network
                    // shipper (the stream thread's peer lane pulls SinkSource.Read and ships
                    // the mix to the owner, who re-renders to the real speaker). Gate
                    // identically to a local pad: passthrough on OR the slot's macros demand.
                    if ((ud.DevicePath ?? "").StartsWith("peer://", StringComparison.Ordinal))
                    {
                        if (!ptOn && !demand && !personaDemand) continue;
                        if (PeerDs4HasNoAudio(ud)) continue;
                        // A peer pad on a composite slot still receives the
                        // persona speaker mix (SinkSource reads the ring),
                        // shipped over the peer lane. Marked BT-shaped so
                        // the mic capture never binds to it.
                        // Peer pads are excluded from every mic role.
                        personaPads?.Add((guid, ud.DevicePath, true, true));
                        desired.Add((slot, guid, ud.DevicePath, false, Ds4Pids.Contains((ushort)ud.ProdId),
                            ptOn, mirrorSrc, false, true, false));
                        continue;
                    }
                    bool isBt = (ud.DevicePath ?? "").IndexOf("{00001124", StringComparison.OrdinalIgnoreCase) >= 0;
                    // #387: a Bluetooth-pathed record re-arms the dual-link
                    // drop, so an unplug, Bluetooth session, and replug gets
                    // a fresh drop on the next wired sink build.
                    if (isBt)
                        lock (_lock)
                        {
                            if (!IsCurrentAudioWorker(worker)) return;
                            lock (_dualDropLock) _dualDropDoneForPath.Remove(guid);
                        }
                    bool isDs4 = Ds4Pids.Contains((ushort)ud.ProdId);
                    // A Bluetooth DS4 streams SBC over report 0x17. On USB the
                    // second model and Sony's wireless adapter present USB
                    // audio and take the USB container path, and the first
                    // model has no audio (Ds4HasAudio).
                    if (isDs4 && !Ds4HasAudio((ushort)ud.ProdId, isBt)) continue;
                    // A sink exists while the device's mirror toggle is on,
                    // the slot's macros have asked for controller routing,
                    // or the slot's VC is a composite persona feeding audio.
                    // Pads using none get no transport and no firmware
                    // speaker-path assertion.
                    if (!ptOn && !demand && !personaDemand) continue;
                    personaPads?.Add((guid, ud.DevicePath, isBt, isDs4));
                    desired.Add((slot, guid, ud.DevicePath, isBt, isDs4, ptOn, mirrorSrc, false, false,
                        isDs4 && !isBt));
                }
                if (personaDemand) RefreshPersonaTargets(personaFeed, slot, personaGeneration, personaPads, worker);
            }

            // Owner: a paired peer is streaming speaker audio for one of OUR physical
            // pads. Build a sink whose PCM source is the network ring; the real device's
            // BT/USB transport renders it. Demand expires ~2 s after the audio stops.
            long nowDemand = Environment.TickCount64;
            foreach (var kv in _remoteAudioDemand)
            {
                if (TryExpireRemoteAudio(kv.Key, kv.Value, nowDemand)) continue;
                var ud = SettingsManager.FindDeviceByInstanceGuid(kv.Key);
                if (ud == null || !ud.IsOnline || string.IsNullOrEmpty(ud.DevicePath)) continue;
                if ((ud.DevicePath ?? "").StartsWith("peer://", StringComparison.Ordinal)) continue;
                bool isBt = ud.DevicePath.IndexOf("{00001124", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isDs4 = Ds4Pids.Contains((ushort)ud.ProdId);
                if (isDs4 && !Ds4HasAudio((ushort)ud.ProdId, isBt)) continue;
                desired.Add((RemoteFedSlot, kv.Key, ud.DevicePath, isBt, isDs4, false, "", true, false,
                    isDs4 && !isBt));
            }

            // Phase 2 — state sync under the lock; no I/O.
            var toDispose = new List<Sink>();
            var toBuild = new List<Sink>();
            var remoteRoutesEnded = new List<(Guid Device, string Path)>();
            var outputsGone = new List<MixingSampleProvider>();
            lock (_lock)
            {
                if (!IsCurrentAudioWorker(worker)) return;
                var wanted = new HashSet<Guid>();
                foreach (var d in desired)
                {
                    wanted.Add(d.Guid);
                    if (!_sinks.TryGetValue(d.Guid, out var sink))
                    {
                        sink = new Sink
                        {
                            DeviceGuid = d.Guid,
                            IsBt = d.IsBt,
                            IsDs4 = d.IsDs4,
                            UsbDs4 = d.UsbDs4,
                            MacroMixer = new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2)) { ReadFully = true },
                        };
                        sink.Source = new SinkSource(sink);
                        _sinks[d.Guid] = sink;
                    }
                    // Transport-shape change (BT <-> USB reconnect of the SAME
                    // device identity, or a new HID path after re-pair). IsBt
                    // was only ever set at CREATION, so a pad that moved from
                    // Bluetooth to USB kept IsBt=true and the rebuild opened a
                    // BT write lane against a USB HID path: 0x35 reports at an
                    // interface that wants WASAPI, no audio until an app
                    // restart cleared the static sink map. Same latch family
                    // as the slot-reassign identity bug (9abc1467): state
                    // scoped "for the sink's life" with no answer for the
                    // device's transport changing under it. Owner-reported
                    // 2026-08-01 ("had to close and reopen PadForge for the
                    // DualSense to work over USB after Bluetooth").
                    bool transportShapeChanged = !d.IsPeer
                        && (sink.IsBt != d.IsBt
                            || !string.Equals(sink.HidPath, d.Path, StringComparison.OrdinalIgnoreCase));
                    // A pad on a slot with a peer's sound on it has two entries,
                    // the slot's first. The route ends when no entry is the peer's.
                    if (sink.RemoteRoute >= 0 && !desired.Any(e => e.RemoteFed && e.Guid == d.Guid))
                    {
                        remoteRoutesEnded.Add((d.Guid, sink.HidPath));
                        sink.RemoteRoute = -1;
                    }
                    sink.Slot = d.Slot;
                    sink.HidPath = d.Path;
                    sink.IsBt = d.IsBt;
                    sink.IsDs4 = d.IsDs4;
                    sink.UsbDs4 = d.UsbDs4;
                    sink.PassthroughOn = d.PtOn;
                    sink.MirrorSourceId = d.MirrorSrc ?? "";
                    sink.RemoteFed = d.RemoteFed;
                    if (d.RemoteFed)
                        lock (_remoteAudioGate)
                            sink.Remote = _remoteRings.TryGetValue(d.Guid, out var rr) ? rr : null;
                    // Set before the SinkAlive check below: a peer sink is "alive" with no
                    // transport, so it's never queued for a BT/USB build (toBuild).
                    sink.IsPeer = d.IsPeer;
                    bool playerStopped = sink.Player != null && sink.Player.PlaybackState != PlaybackState.Playing;
                    if (sink.TransportFailed || playerStopped || (transportShapeChanged && SinkAlive(sink) && !sink.IsPeer))
                    {
                        Engine.SdlDiagLog.WriteLine("SINK detach guid=" + d.Guid.ToString("N").Substring(0, 8)
                            + (sink.TransportFailed || playerStopped ? " reason=failed" : " reason=shape")
                            + " nowBt=" + d.IsBt);
                        // Detach clears the transport, so the SinkAlive check
                        // below queues the rebuild on the NEW shape this pass.
                        toDispose.Add(DetachTransport_NoLock(sink));
                        sink.TransportFailed = false;
                    }
                    if (!SinkAlive(sink)) toBuild.Add(sink);
                }
                foreach (var kv in _sinks.ToList())
                {
                    // (dispose tracing added below at the decision sites)
                    if (wanted.Contains(kv.Key)) continue;
                    if (kv.Value.RemoteRoute >= 0) remoteRoutesEnded.Add((kv.Key, kv.Value.HidPath));
                    toDispose.Add(DetachTransport_NoLock(kv.Value));
                    outputsGone.Add(kv.Value.MacroMixer);
                    _sinks.Remove(kv.Key);
                }
            }

            // Phase 3 — device I/O, unlocked.
            foreach (var s in toDispose) DisposeTransport(s);
            foreach (var mixer in outputsGone) SoundMacroService.DropMixer(mixer);
            foreach (var s in toBuild)
            {
                // The stream discontinuity IMirrorStage.Reset exists for
                // (#347). A rebuilt transport is a new stream on a sink that
                // survived, so without this the filters ring the old
                // transport's tail into the new one's first frames. Nothing
                // called Reset at all before, which made the whole contract
                // documentation rather than behavior.
                //
                // HERE and not in DetachTransport_NoLock, which is where it
                // reads more naturally: the EQ reset rebuilds its filter
                // array, and this file's rule is that filter arrays are never
                // built under _lock. Phase 3 is the unlocked half.
                s.Dsp.Reset();
                if (!IsCurrentAudioWorker(worker)) return;
                BuildTransportOnWorker(s, worker);
            }

            // A peer's sound over on a DualShock 4 on USB gives the headset back.
            foreach (var (device, path) in remoteRoutesEnded)
                if (IsCurrentAudioWorker(worker))
                    UserEffectsDispatcher.WriteRemoteFedRoute(device, path, Ds4UsbAudio.RouteStereoHeadset);
            // A sink gone from a pad no slot holds was the last thing holding
            // its route (UserEffectsDispatcher.SweepOrphanedRoutes).
            if (toDispose.Count > 0 && IsCurrentAudioWorker(worker))
                UserEffectsDispatcher.SweepOrphanedRoutes();

            // Phase 3a: a peer's sound on a DualShock 4 on USB. The owner's own
            // Output Path picks the route and the render thread's channel map
            // alike, Automatic being the speaker, so the two agree. A dispatcher
            // writes no route while the peer holds the lease, and a pad on no
            // slot has no dispatcher at all, so the worker writes it. A write
            // that fails goes again on the next pass.
            List<Sink> remoteRouted = null;
            lock (_lock)
            {
                if (!IsCurrentAudioWorker(worker)) return;
                foreach (var s in _sinks.Values)
                    if (s.RemoteFed && s.UsbDs4) (remoteRouted ??= new()).Add(s);
            }
            if (remoteRouted != null)
                foreach (var s in remoteRouted)
                {
                    byte route = Ds4UsbAudio.RouteFor(ResolvedPathOf(s.Slot, s.DeviceGuid));
                    if (route != s.RemoteRoute && IsCurrentAudioWorker(worker)
                        && UserEffectsDispatcher.WriteRemoteFedRoute(s.DeviceGuid, s.HidPath, route))
                        s.RemoteRoute = route;
                }

            // Phase 3b: headphone-jack watches follow the sink set. The jack
            // only matters while a sink exists, and observing it no longer
            // requires a persona lane, which is what tied Follow Headphone
            // Jack to owning a virtual DualSense. The DualSense on either
            // transport, and the DualShock 4 on Bluetooth (#528), each with its
            // own status-byte shape. A DualShock 4 on USB, a wired second model
            // or a pad on Sony's adapter (0x0BA0), is watched too, because Follow
            // Headphone Jack and its headphone-only routes read the jack (#546),
            // and a wired first model builds no sink.
            var jackWanted = new HashSet<Guid>();
            lock (_lock)
            {
                if (!IsCurrentAudioWorker(worker)) return;
                foreach (var d in desired)
                {
                    if (d.IsPeer) continue;
                    jackWanted.Add(d.Guid);
                    EnsureJackWatch(d.Guid, d.Path, d.IsBt, d.IsDs4);
                }
                List<Guid> jackStale;
                lock (_jackLock)
                    jackStale = _jackWatch.Keys.Where(g => !jackWanted.Contains(g)).ToList();
                foreach (var g in jackStale) StopJackWatch(g);
            }

            // Phase 3c: push the DSP settings into each sink's chain (#347).
            // Sinks are resolved under the lock and configured OUTSIDE it,
            // because Configure builds filter arrays and must not hold this
            // service's lock while it allocates.
            var dspProvider = DspConfigProvider;
            if (dspProvider != null)
            {
                var pending = new List<(Sink S, Guid G, int Slot)>();
                lock (_lock)
                {
                    if (!IsCurrentAudioWorker(worker)) return;
                    foreach (var d in desired)
                        if (_sinks.TryGetValue(d.Guid, out var sk)) pending.Add((sk, d.Guid, d.Slot));
                }

                foreach (var (sk, guid, slot) in pending)
                {
                    var cfg = dspProvider(slot, guid);
                    if (cfg == null)
                    {
                        sk.ResolvedPath = 0;
                        sk.Dsp.Configure(0, true, null, 0, false, 1f, Rate);
                        continue;
                    }
                    var c = cfg.Value;
                    // Crossfeed belongs on a genuine stereo route only, and
                    // IsStereoHeadphoneRoute is where that rule and its
                    // duaLib citations live. A DualShock 4 is stereo on
                    // Headphones (Stereo) alone, on either link: its Default
                    // is the mono speaker (#528 on Bluetooth, #546 on USB,
                    // Ds4BtAudio.IsStereoRoute).
                    int resolved = ResolveOutputPath(c.OutputPath, guid);
                    sk.ResolvedPath = resolved;
                    bool stereoHeadphones = sk.IsDs4
                        ? Ds4BtAudio.IsStereoRoute(resolved)
                        : IsStereoHeadphoneRoute(resolved);
                    sk.Dsp.Configure(
                        c.Crossfeed, !stereoHeadphones,
                        c.EqOn ? EqBandCodec.Decode(c.Bands) : null,
                        c.EqOn ? (float)c.PreampDb : 0f,
                        c.LimOn, c.Ceiling / 100f, Rate,
                        c.CutHz, (float)c.FeedDb);
                }
            }

            // Phase 4 — loopback captures (own brief locks).
            ReconcileCapturesOnWorker(worker);

            // Phase 5 — macro-routing notify, outside _lock: it takes
            // SoundMacroService's lock and can tear down a WasapiOut.
            var routed = new bool[MaxPads];
            var expiredTestSlots = new List<int>();
            lock (_lock)
            {
                if (!IsCurrentAudioWorker(worker)) return;
                foreach (var s in _sinks.Values)
                    if (SinkAlive(s) && TakesMacroSounds(s) && (uint)s.Slot < MaxPads) routed[s.Slot] = true;

                // Vendor-audio-test expiry sweep: an abandoned test (tab
                // closed mid-tone) leaves the pad's mirror routing in the
                // restored headphone state with nothing re-dispatching the
                // assert — WantsSpeakerPath flips back silently but the
                // effects dispatcher only writes on events. Drop expired
                // entries here and nudge their slots below, outside the
                // lock.
                long now = Environment.TickCount64;
                foreach (var kv in _vendorAudioTests.ToList())
                {
                    if (now < kv.Value) continue;
                    _vendorAudioTests.Remove(kv.Key);
                    if (_sinks.TryGetValue(kv.Key, out var sink) && (uint)sink.Slot < MaxPads)
                        expiredTestSlots.Add(sink.Slot);
                }
                for (int slot = 0; slot < MaxPads; slot++)
                {
                    if (routed[slot] != _lastRouted[slot]) expiredTestSlots.Add(slot);
                    _lastRouted[slot] = routed[slot];
                }
            }
            Func<bool> current = () => IsCurrentAudioWorker(worker);
            for (int slot = 0; slot < MaxPads; slot++)
                SoundMacroService.SetSlotControllerRouted(slot, routed[slot], current);

            foreach (int slot in expiredTestSlots.Distinct())
                if (IsCurrentAudioWorker(worker))
                {
                    UserEffectsDispatcher.NotifySoundRoutingChanged(slot);
                    AudioRoutingNotified?.Invoke(slot);
                }
        }

        /// <summary>Move a sink's transport onto a carrier so it can be
        /// disposed outside the lock; flags the headphone-path restore.</summary>
        private static Sink DetachTransport_NoLock(Sink s)
        {
            // A peer sink has no local firmware speaker path to restore — its guid is
            // a remote device the local DS5 effects dispatcher never touches.
            if (SinkHasTransport(s) && !s.IsPeer) _speakerPathCleared.Add(s.DeviceGuid);
            var carrier = new Sink
            {
                DeviceGuid = s.DeviceGuid,
                Player = s.Player,
                PlayerStopped = s.PlayerStopped,
                BtHandle = s.BtHandle,
                Tx = s.Tx,
            };
            s.Player = null;
            s.PlayerStopped = null;
            s.BtHandle = new IntPtr(-1);
            s.Tx = null;
            s.RemoteRoute = -1;
            s.Ds5OpusEncoder = null;   // rebuilt sinks start with a fresh encoder
            s.Ds4Sbc = null;
            s.Ds4Frames = null;
            s.Ds4FreeFrames = null;
            s.Ds4PendingCount = 0;
            s.Ds4ResamplePhase = 0;
            // The rebuilt transport opens the session again, or scrubs one
            // latched on the pad, with a fresh count of tries.
            s.Ds5Mic = new Ds5MicSession();
            return carrier;
        }

        private static void DisposeTransport(Sink s)
        {
            var player = s.Player;
            var stopped = s.PlayerStopped;
            s.Player = null;
            s.PlayerStopped = null;
            try { if (player != null && stopped != null) player.PlaybackStopped -= stopped; } catch { }
            try { player?.Stop(); } catch { }
            try { player?.Dispose(); } catch { }
            if (s.BtHandle != new IntPtr(-1))
            {
                // In-flight overlapped writes must be canceled and their
                // pool drained before the handle and buffers go away.
                s.Tx?.Dispose();
                s.Tx = null;
                NativeMethods.CloseHandle(s.BtHandle);
                s.BtHandle = new IntPtr(-1);
            }
        }

        // ── #387: the dual-link drop's once-per-wired-path memory ──
        private static readonly object _dualDropLock = new();
        private static readonly Dictionary<Guid, string> _dualDropDoneForPath = new();

        /// <summary>The dual-link drop's edge decision (#387), pure for the
        /// tests: true exactly once per (device, wired path). The map entry
        /// is re-armed by the reconcile whenever the record is
        /// Bluetooth-pathed, so each Bluetooth-then-wired transition earns
        /// one drop and a deliberate re-link while plugged is never
        /// fought.</summary>
        internal static bool DualDropWanted(Guid guid, string usbPath, Dictionary<Guid, string> map)
        {
            if (map.TryGetValue(guid, out string done) && done == usbPath) return false;
            map[guid] = usbPath;
            return true;
        }

        /// <summary>Drops the stale Bluetooth radio link behind a wired
        /// audio sink (#387), addressed by the record's own MAC serial
        /// through the hardware-proven #162 lane. Gates: the serial must
        /// parse as a nonzero address (an all-zero MAC parses, the #372
        /// lesson), and the drop runs once per wired path.</summary>
        private static void TryDropStaleBtLinkOnce(Sink s)
        {
            try
            {
                var ud = SettingsManager.FindDeviceByInstanceGuid(s.DeviceGuid);
                string serial = ud?.SerialNumber;
                if (!BluetoothLinkHelper.TryParseAddress(serial, out long addr) || addr == 0) return;
                lock (_dualDropLock)
                {
                    if (!DualDropWanted(s.DeviceGuid, s.HidPath, _dualDropDoneForPath)) return;
                }
                Engine.SdlDiagLog.WriteLine("SINK dual-link guid=" + s.DeviceGuid.ToString("N").Substring(0, 8)
                    + " dropping stale radio serial=" + serial
                    + " (the pad mutes USB audio while both links are up)");
                System.Threading.Tasks.Task.Run(() => BluetoothLinkHelper.TryDisconnect(serial));
            }
            catch
            {
                // The drop is best-effort: a failed radio query must never
                // block the sink build.
            }
        }

        /// <summary>Worker-only: open the transport with no locks held, then
        /// commit under the lock only if the sink is still the wanted one.
        /// A losing build (device unassigned mid-open) is disposed as an
        /// orphan.</summary>
        private static void BuildTransportOnWorker(Sink s, Thread worker)
        {
            Engine.SdlDiagLog.WriteLine("SINK build guid=" + s.DeviceGuid.ToString("N").Substring(0, 8)
                + " isBt=" + s.IsBt + " isPeer=" + s.IsPeer
                + " path=" + (s.HidPath != null && s.HidPath.Length > 30 ? s.HidPath.Substring(0, 30) : s.HidPath));
            if (s.IsBt)
            {
                // Persistent raw HID handle for the ~100 Hz audio frame stream.
                IntPtr h = NativeMethods.OpenHid(s.HidPath);
                if (h == new IntPtr(-1))
                {
                    Engine.SdlDiagLog.WriteLine("SINK build BT open FAILED guid=" + s.DeviceGuid.ToString("N").Substring(0, 8));
                    return;
                }
                var tx = new BtWritePool(s.IsDs4 ? Ds4BtReportSize : Ds5BtReportSize);

                // DS4: arm the firmware audio path before streaming with one
                // report 0x11 carrying the mode byte and ONLY the volume
                // enables (0x10 headphone L, 0x20 headphone R, 0x80 speaker,
                // plus 0x40 microphone while it is armed). Rumble and lightbar
                // enables stay clear so the effects writer's state isn't
                // clobbered. Layout per DS4AudioStreamer
                // SendControllerDataReport and DS4Windows DS4Device.cs. The
                // volumes are the route's (#528): the jack routes mute the
                // speaker, Speaker Only mutes the jack, and the headphone
                // level is the device's Headphone Volume, so arming never
                // undoes the slider.
                if (s.IsDs4)
                {
                    bool mic = IsDs4MicArmed(s.DeviceGuid);
                    int armPath = ResolvedPathOf(s.Slot, s.DeviceGuid);
                    var (hpVol, spkVol) = Ds4BtAudio.VolumesFor(armPath, ResolveHeadphoneVolume(s.Slot, s.DeviceGuid));
                    var vol = Ds4BtAudio.BuildControlReport(
                        mic ? Ds4BtAudio.ModeMicrophone : Ds4BtAudio.ModeSpeaker,
                        hpVol, spkVol, mic);
                    WriteOneShot(h, vol);
                }

                lock (_lock)
                {
                    if (IsCurrentAudioWorker(worker) && _sinks.TryGetValue(s.DeviceGuid, out var cur)
                        && ReferenceEquals(cur, s) && !SinkAlive(s))
                    {
                        s.BtHandle = h;
                        s.Tx = tx;
                        if (s.IsDs4)
                        {
                            s.Ds4Sbc ??= new Ds4SbcEncoder();
                            s.Ds4Pending ??= new short[Ds4SbcEncoder.PcmSamplesPerFrame * 4];
                            s.Ds4Frames ??= new System.Collections.Generic.Queue<byte[]>(Ds4FrameQueueCap);
                        }
                        else
                        {
                            // Pre-create the encoder so the stream's first frame
                            // doesn't pay ~15 ms of Concentus construction.
                            s.Ds5OpusEncoder ??= CreateDs5OpusEncoder();
                        }
                        return;
                    }
                }
                tx.Dispose();
                NativeMethods.CloseHandle(h);
                return;
            }

            // USB: find the UAC endpoint with the same Container ID as the HID.
            // #387 first: while a Sony pad holds BOTH links, its firmware
            // mutes the USB audio interface in both directions (bench-measured
            // on a dual-connected DualSense: a tone played straight into the
            // pad's endpoint with PadForge bypassed stays silent, and the
            // capture side delivers zero buffers, while USB-only plays both).
            // SDL's de-dup already moved input to USB but leaves the radio
            // link up. Audio was routed at this pad, so finish the transport
            // switch: drop the stale radio link by the record's own MAC, once
            // per wired path. A pad that was never on Bluetooth makes this a
            // radio query that finds nothing, and a deliberate re-link after
            // the drop is left alone (the #372 promise: no repeat until the
            // record passes through a Bluetooth path again).
            TryDropStaleBtLinkOnce(s);
            try
            {
                Guid container = NativeMethods.GetContainerIdForDevicePath(s.HidPath);
                if (container == Guid.Empty)
                {
                    return;
                }
                using var en = new MMDeviceEnumerator();
                MMDevice match = FindActiveEndpointByContainer(en, container);
                if (match == null)
                {
                    // The pad's endpoint often exists but sits disabled in
                    // Windows sound settings (a common DualSense setup, done
                    // to keep games off the pad's audio device). Audio was
                    // explicitly routed at this pad, so enable the endpoint
                    // (IPolicyConfig::SetEndpointVisibility — one-way, never
                    // auto-disabled back) and retry.
                    string disabledId = null;
                    foreach (var dev in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Disabled))
                    {
                        using (dev)
                        {
                            if (GetEndpointContainerId(dev) == container) { disabledId = dev.ID; break; }
                        }
                    }
                    string prevDefault = null;
                    try { using var dd = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); prevDefault = dd.ID; } catch { }
                    if (disabledId != null && NativeMethods.TryEnableEndpoint(disabledId))
                    {
                        Thread.Sleep(250); // endpoint activation isn't instant
                        // Windows can promote a newly enabled endpoint to the
                        // default output; the user's default shouldn't move
                        // because PadForge needed the pad's endpoint.
                        try
                        {
                            using var dd = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                            if (prevDefault != null && prevDefault != disabledId && dd.ID == disabledId)
                            {
                                NativeMethods.TrySetDefaultEndpoint(prevDefault);
                            }
                        }
                        catch { }
                        match = FindActiveEndpointByContainer(en, container);
                    }
                }
                if (match == null)
                {
                    Engine.SdlDiagLog.WriteLine("SINK build USB endpoint MISS guid="
                        + s.DeviceGuid.ToString("N").Substring(0, 8)
                        + " container=" + container.ToString("N").Substring(0, 8)
                        + " (worker retries on its 5 s cadence)");
                    return;
                }
                using (match)
                {
                    s.Container = container;
                    // Endpoint-native format when it's already 48 kHz float
                    // (the DS5 is extensible float 48k 4ch — WASAPI needs the
                    // extensible form with its channel mask beyond stereo);
                    // otherwise plain stereo float and the engine converts.
                    WaveFormat mix = null;
                    try { mix = match.AudioClient.MixFormat; } catch { }
                    bool nativeOk = mix != null && mix.Channels >= 2
                        && mix.SampleRate == Rate && mix.BitsPerSample == 32
                        && (mix.Encoding == WaveFormatEncoding.IeeeFloat
                            || (mix is WaveFormatExtensible wfe
                                && wfe.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71"))); // KSDATAFORMAT_SUBTYPE_IEEE_FLOAT
                    var feedFormat = nativeOk ? mix : WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);
                    int channels = feedFormat.Channels;
                    Engine.SdlDiagLog.WriteLine("SINK build USB endpoint OK guid=" + s.DeviceGuid.ToString("N").Substring(0, 8)
                        + " ch=" + channels);
                    var feed = new UsbFrameProvider(s.Source, feedFormat, s);
                    // 30 ms event-driven buffer — on USB this buffer sits in
                    // BOTH the macro and mirror paths, so halving it from 60
                    // tightens everything the pad plays.
                    // The test host opens no stream on an endpoint of the PC.
                    if (AudioEndpointAccess.Refuses) return;
                    var player = new WasapiOut(match, AudioClientShareMode.Shared, true, 30);
                    if (!TryStartUsbPlayer(s, player, feed, worker)) return;
                }
            }
            catch
            {
                // Best-effort: a failed USB sink build retries on the
                // worker's next 5 s pass.
            }
        }

        private static bool TryStartUsbPlayer(Sink sink, IWavePlayer player, IWaveProvider feed, Thread worker)
        {
            bool committed = false;
            bool stopped = false;
            EventHandler<StoppedEventArgs> onStopped = (_, args) =>
            {
                bool wake;
                lock (_lock)
                {
                    stopped = true;
                    wake = ReferenceEquals(sink.Player, player)
                        && _sinks.TryGetValue(sink.DeviceGuid, out var current) && ReferenceEquals(current, sink);
                    if (wake) sink.TransportFailed = true;
                }
                if (wake)
                {
                    Engine.SdlDiagLog.WriteLine("SINK playback stopped guid=" + sink.DeviceGuid.ToString("N").Substring(0, 8)
                        + (args.Exception == null ? "" : " " + args.Exception.GetType().Name + ": " + args.Exception.Message));
                    _workSignal.Set();
                }
            };
            try
            {
                player.PlaybackStopped += onStopped;
                player.Init(feed);
                player.Play();
                lock (_lock)
                {
                    if (!stopped && player.PlaybackState == PlaybackState.Playing
                        && IsCurrentAudioWorker(worker) && _sinks.TryGetValue(sink.DeviceGuid, out var current)
                        && ReferenceEquals(current, sink) && !SinkAlive(sink))
                    {
                        sink.Player = player;
                        sink.PlayerStopped = onStopped;
                        committed = true;
                    }
                }
                return committed;
            }
            catch (Exception ex)
            {
                Engine.SdlDiagLog.WriteLine("SINK USB startup FAILED " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }
            finally
            {
                if (!committed)
                {
                    try { player.PlaybackStopped -= onStopped; } catch { }
                    try { player.Stop(); } catch { }
                    try { player.Dispose(); } catch { }
                }
            }
        }

        // ─────────────────────────────────────────────
        //  Device / config lookups
        // ─────────────────────────────────────────────

        private static IEnumerable<(Guid Guid, Engine.Data.UserDevice Device)> EnumerateAssignedSonyPads(int slot)
        {
            var settings = SettingsManager.UserSettings;
            if (settings == null) yield break;
            List<Guid> guids = new();
            lock (settings.SyncRoot)
            {
                foreach (var us in settings.Items)
                    if (us != null && us.MapTo == slot) guids.Add(us.InstanceGuid);
            }
            foreach (var g in guids)
            {
                var ud = FindOnlineSonyDevice(g);
                if (ud != null) yield return (g, ud);
            }
        }

        private static Engine.Data.UserDevice FindOnlineSonyDevice(Guid guid)
        {
            var ud = SettingsManager.FindDeviceByInstanceGuid(guid);
            if (ud == null || !ud.IsOnline || string.IsNullOrEmpty(ud.DevicePath)) return null;
            if (ud.VendorId != SonyVid) return null;
            ushort pid = (ushort)ud.ProdId;
            if (!Ds5Pids.Contains(pid) && !Ds4Pids.Contains(pid)) return null;
            return ud;
        }

        private static (bool On, string MirrorSource) ReadPassthroughConfig(int slot, Guid device)
        {
            try
            {
                var provider = PassthroughConfigProvider;
                if (provider == null) return (false, "");
                foreach (var (dev, on, src) in provider(slot) ?? Enumerable.Empty<(Guid, bool, string)>())
                    if (dev == device) return (on, src ?? "");
            }
            catch { }
            return (false, "");
        }

        private static MMDevice FindActiveEndpointByContainer(MMDeviceEnumerator en, Guid container)
        {
            MMDevice match = null;
            foreach (var dev in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                try
                {
                    if (GetEndpointContainerId(dev) == container) { match = dev; break; }
                }
                finally { if (!ReferenceEquals(match, dev)) dev.Dispose(); }
            }
            return match;
        }

        /// <summary>Public face of the endpoint-to-container resolver for the
        /// voice lane (issue #317), which must know whether a pad's mic
        /// surfaces as an endpoint.</summary>
        internal static Guid EndpointContainerId(MMDevice dev) => GetEndpointContainerId(dev);

        /// <summary>Container of a HID device path, for the same voice-lane
        /// question from the pad's side.</summary>
        internal static Guid DevicePathContainerId(string devicePath)
            => NativeMethods.GetContainerIdForDevicePath(devicePath);

        private static Guid GetEndpointContainerId(MMDevice dev)
        {
            // PKEY_Device_ContainerId = {8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C}, 2
            try
            {
                var key = new NAudio.CoreAudioApi.PropertyKey(
                    new Guid("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"), 2);
                var props = dev.Properties;
                for (int i = 0; i < props.Count; i++)
                {
                    var p = props[i];
                    if (p.Key.formatId == key.formatId && p.Key.propertyId == key.propertyId)
                    {
                        var v = p.Value;
                        if (v is Guid g) return g;
                        if (v is byte[] b && b.Length == 16) return new Guid(b);
                    }
                }
            }
            catch { }
            return Guid.Empty;
        }

        // ─────────────────────────────────────────────
        //  BT audio frame streams — one shared 10.667 ms tick drives two
        //  per-device lanes: DualSense (Opus over report 0x35) and
        //  DualShock 4 (SBC over reports 0x17/0x14). Constants are
        //  prefixed by lane; plain Bt* names are shared infrastructure.
        // ─────────────────────────────────────────────

        // Shared tick: input frames consumed per ~10.667 ms (512 × 93.75 = 48 kHz).
        private const int BtPullFrames = 512;
        // Ring-cushion steering, shared by the BT lanes and the peer ship lane:
        // the loopback cursor is held at a steady cushion. While the stream is
        // silent the cursor recenters outright (free and exact); while audible
        // the BT lanes trim consumption by at most BtMaxTrimFrames per tick
        // (a pitch bend, kept at the inaudible 0.2%), and the peer lane paces
        // its shipped data by BtPeerTrimFrames.
        private const int BtTargetLag = 960;   // 20 ms ring cushion FLOOR @ 48 kHz
        private const int LagDeadband = 240;   // ±5 ms before trimming
        // The adaptive ceiling and steps (#325): a machine whose audio
        // driver delivers loopback data in bursts collapses a fixed 20 ms
        // cushion (a reporter's log: 3,272 down to 28 frames in a ~4 s
        // sawtooth, and a bottomed ring zero-fills, which is the crack).
        // Each audible-phase underrun buys 10 ms more cushion up to
        // 100 ms; SILENT seconds decay it slowly back (inside Read, so
        // every lane decays). The learned headroom deliberately persists
        // through continuous playback and short pauses: walking it back
        // mid-tone would re-engage the trim, and shedding it at every gap
        // would re-crack a bursty machine after each one.
        private const int BtLagTargetCeiling = 4800;   // 100 ms
        private const int BtLagEscalateStep = 480;     // +10 ms per underrun
        private const int BtLagDecayStepPerSecond = 48;    // -1 ms per SILENT second (decay runs in Read's silent branch)

        /// <summary>The audible-phase trim clamp: 1 frame per 512-frame tick
        /// (0.2%, ~3.5 cents), under the pitch JND for steady tones. The
        /// trim varies the 16:15 compressor's input count, so it IS a pitch
        /// bend re-chosen every ~10.7 ms tick; 12 frames (2.3%) was a plain
        /// warble and 4 (0.8%) a faint one whenever the adaptive target
        /// walked the error across the deadband (bench, 2026-08-18). The
        /// trim's only remaining job is nulling clock drift between the
        /// capture device and the tick pacer (tens of ppm, a few frames a
        /// second, far under this clamp's 93 frames/s): bursts are absorbed
        /// by the adaptive TARGET, and cushion placement is corrected
        /// exactly and freely while the stream is silent
        /// (RecenterLoopbackCursor).</summary>
        internal const int BtMaxTrimFrames = 1;

        /// <summary>The peer ship lane's fixed trim. It changes how much
        /// DATA ships per tick, which the owner's ring absorbs only within
        /// its cushion: the owner applies no rate adaptation to remote-fed
        /// audio (RemoteAudioRing copies, zero-fills, or hard-jumps), so a
        /// SUSTAINED trim walks the owner's ring to a zero-fill or a
        /// catastrophe jump. In steady state the trim toggles briefly to
        /// null clock drift and the owner never notices; the lane predates
        /// #325 and rate control on the owner side is recorded future
        /// Remote Link work (2026-08-18 audit).</summary>
        internal const int BtPeerTrimFrames = 4;

        /// <summary>Tick buffer headroom in frames: every buffer a tick
        /// reads into MUST hold BtPullFrames plus the largest trim any lane
        /// applies (the #325 regression: the clamp grew past the buffer's
        /// headroom, the read overran, the tick's catch flagged the sink
        /// TransportFailed, and the 5 s rebuild loop replayed the crash as
        /// a silent mirror and a dead test tone). Derived from the trim
        /// constants so the coupling cannot silently diverge again, and
        /// test-locked besides.</summary>
        internal const int BtBufferHeadroomFrames =
            BtMaxTrimFrames > BtPeerTrimFrames ? BtMaxTrimFrames : BtPeerTrimFrames;

        /// <summary>Floats one tick can read at the maximum positive trim:
        /// the minimum length for the pull buffer.</summary>
        internal static int MaxTickReadFloats => (BtPullFrames + BtBufferHeadroomFrames) * 2;

        /// <summary>Audible-phase drift trim (#325): the per-tick frame
        /// adjustment toward the cushion target. Inside the deadband it
        /// holds at zero; outside it is ±BtMaxTrimFrames, the inaudible
        /// clamp. Pure, so the rule is test-locked.</summary>
        internal static int ComputeLagTrim(int lag, int target, int deadband)
        {
            int err = lag - target;
            if (err > -deadband && err < deadband) return 0;
            return err > 0 ? BtMaxTrimFrames : -BtMaxTrimFrames;
        }

        /// <summary>Whether a silent tick should recenter the loopback
        /// cursor: only when the cushion sits outside the deadband, so a
        /// steady silence leaves the cursor alone and a sound onset starts
        /// from wherever the last recenter put it. Pure.</summary>
        internal static bool ShouldRecenterInSilence(int lag, int target, int deadband)
            => lag < target - deadband || lag > target + deadband;

        /// <summary>One underrun's escalation of the cushion target,
        /// clamped at the ceiling. Pure.</summary>
        internal static int EscalateLagTarget(int current)
        {
            int next = current + BtLagEscalateStep;
            return next > BtLagTargetCeiling ? BtLagTargetCeiling : next;
        }

        /// <summary>One clean second's decay of the cushion target,
        /// clamped at the floor. Pure.</summary>
        internal static int DecayLagTarget(int current)
        {
            int next = current - BtLagDecayStepPerSecond;
            return next < BtTargetLag ? BtTargetLag : next;
        }

        // DualSense: one Opus frame per tick in a report 0x35, hard CBR so
        // every frame fills the 0x13 speaker-lane slot exactly.
        private const int Ds5OpusFrameSamples = 480;   // Opus frame samples per channel
        private const int Ds5OpusBytes = 200;          // hard-CBR frame size (160 kbps)
        private const int Ds5BtReportSize = 334;       // report 0x35 wire size

        // DualShock 4 BT audio: SBC frames over output report 0x17
        // (462 bytes, 4 frames). Layout per DS4AudioStreamer
        // HidAudioRouterWorker._worker and ds4mac's audio documentation:
        // [0]=0x17 [1]=0x40 [2]=mode [3..4]=u16 LE frame counter
        // [5]=audio target (0x02 speaker / 0x24 headset) [6..]=SBC frames
        // [458..461]=CRC32 (0xA2-seeded, same as every Sony BT report).
        // The mode is 0xA0, or 0xA1 with the headset microphone armed, per
        // the hbashton DS4Windows fork's hardware sweeps (#528, Ds4BtAudio).
        // DS4AudioStreamer's 0xA2 stops a genuine CUH-ZCT2's input.
        private const int Ds4BtReportSize = 462;       // report 0x17, 4 SBC frames
        private const int Ds4SmallReportSize = 270;    // report 0x14, 2 SBC frames
        private const int Ds4FramesPerReport = 4;
        private const int Ds4MinBufferedFrames = 4;    // wake threshold (ds4mac §12.6)
        private const int Ds4FrameQueueCap = 12;       // 48 ms of audio
        private const double Ds4ResampleStep = 1.5;    // 48 kHz → 32 kHz

        private static void EnsureThreads_NoLock()
        {
            if (_running) return;
            _running = true;
            _btThread = new Thread(BtThreadMain) { IsBackground = true, Name = "PadForge.BtAudio", Priority = ThreadPriority.Highest };
            _btThread.Start();
            _workerThread = new Thread(WorkerThreadMain) { IsBackground = true, Name = "PadForge.AudioWorker" };
            _workerThread.Start();
        }

        /// <summary>The single owner of all sink / capture device I/O. Wakes
        /// on <see cref="_workSignal"/> (Reconcile requests) and every 5 s
        /// regardless (DSY-v2's Validate cadence) to ride out hot-plugs and
        /// default-device changes. The thread-identity check lets a
        /// Shutdown → restart cycle replace the thread without two workers
        /// ever running at once.</summary>
        private static void WorkerThreadMain()
        {
            var me = Thread.CurrentThread;
            while (_running && ReferenceEquals(_workerThread, me))
            {
                try { ReconcileOnWorker(me); } catch { }
                AudioWorkerPassCompleted?.Invoke(me);
                if (!IsCurrentAudioWorker(me)) break;
                _workSignal.WaitOne(5000);
            }
        }

        private static void BtThreadMain()
        {
            NativeMethods.timeBeginPeriod(1);
            IntPtr hrTimer = NativeMethods.CreateHighResTimer();
            try
            {
                // The DUALSENSE firmware contract, established by A/B/C music
                // experiment on hardware (issue #83): exactly ONE report per
                // ~10.667 ms tick, never bursts — faster delivery or
                // back-to-back catch-up frames overflow the pad's shallow
                // receive buffer and it drops audio (the cutouts/garble).
                // Each frame is a 480-sample Opus frame, but real time
                // advances 512 samples per tick, so every tick consumes 512
                // input frames and time-compresses them 512→480 (16:15): the
                // source is consumed at exactly 48 kHz and the pitch is
                // exact. (Plain 480-per-tick — the awalol baseline —
                // underfeeds 6 % and plays audibly flat; strict 10.000 ms
                // delivery cuts out.)
                //
                // The DUALSHOCK 4 lane shares only the tick: its cadence is
                // availability-driven with bursts allowed (see Ds4BtTick) —
                // the DS5 one-report-per-tick rule is NOT a DS4 fact.
                // Sized for the maximum positive trim (#325 regression): the tick reads
                // BtPullFrames + ComputeLagTrim's clamp, never more.
                var pull = new float[MaxTickReadFloats];
                var frame = new float[Ds5OpusFrameSamples * 2];
                var opus = new byte[Ds5OpusBytes + 16];
                var report = new byte[Ds5BtReportSize];
                var hapticPcm = new short[Ds5HapticFramesPerTick * 2];
                var hapticReport = new byte[Ds5HapticBtReportSize];
                const double CadenceMs = 10.0 + 2.0 / 3.0;
                var clock = AudioPacingClock;
                // The mirror cushion starts at 20 ms (BtTargetLag), enough to
                // absorb WASAPI loopback's ~10 ms bursty delivery and keep the
                // mirror within ~15 ms of the macro path (owner request
                // 2026-06-12). Since #325 that is the floor: each audible
                // underrun raises the sink's MirrorLagTarget 10 ms, up to
                // 100 ms, and silent seconds decay it back. The original
                // fixed 45 ms was chosen mid-dropout-war, before the async
                // write pool, high-res timer and skip-not-burst fixes removed
                // the sender-side jitter it was also covering for.
                double ticksPerMillisecond = clock.TimestampFrequency / 1000d;
                long cadTicks = Math.Max(1, (long)(CadenceMs * ticksPerMillisecond));
                long next = clock.GetTimestamp() + cadTicks;
                var me = Thread.CurrentThread;

                // Reused scratch: the LINQ Where().ToList() pair allocated
                // an enumerator + list ~94 times a second on this
                // Highest-priority thread even with a stable sink set.
                var btSinks = new List<Sink>();
                var peerSinks = new List<Sink>();
                var minusOne = new IntPtr(-1);
                while (_running && ReferenceEquals(_btThread, me))
                {
                    AudioPacingBoundary?.Invoke(true);
                    btSinks.Clear();
                    lock (_lock)
                        foreach (var s in _sinks.Values)
                            if (s.IsBt && !s.TransportFailed && s.BtHandle != minusOne
                                && !VendorAudioTestActive_NoLock(s.DeviceGuid))
                                btSinks.Add(s);

                    foreach (var s in btSinks)
                    {
                        // Last-resort guard (same role as the DS5 passthrough
                        // dispatcher's DispatchLoopAsync catch): the sink list
                        // is a lock-free snapshot, so the worker can detach a
                        // sink (nulling Tx / Ds4Frames / encoders under _lock)
                        // mid-tick. Without this catch, that race throws on
                        // the BT thread and kills ALL BT audio until restart.
                        // One sink's bad tick now just flags it for rebuild.
                        try
                        {
                            // Mirror cushion steering (#325, wobble-fixed).
                            // Consuming more or fewer frames per tick changes
                            // the 16:15 compressor's input count, so any trim
                            // IS a pitch bend. The rule: pitch-bending
                            // correction may only happen when it cannot be
                            // heard.
                            //   Silent stream (the idle gate's own 2 s
                            //   window, judged BEFORE this tick's pull):
                            //   steering is free and exact, so the cursor
                            //   recenters to the target outright, the target
                            //   decays, and short reads neither count nor
                            //   escalate.
                            //   Audible stream: the trim clamps at ±1 frame
                            //   (0.2%, ~3.5 cents, under the pitch JND for
                            //   steady tones) and only ever nulls genuine
                            //   clock drift, because bursts are the adaptive
                            //   TARGET's job and playback starts from a
                            //   pre-centered cushion.
                            // The earlier clamps re-chose a bend every tick
                            // (12 = ±2.3%, plainly audible; 4 = ±0.8%, a
                            // faint wobble whenever escalation-then-decay
                            // walked the error across the deadband), which is
                            // why the fix is the audibility gate, not a
                            // smaller number.
                            int inFrames = BtPullFrames;
                            int lag = s.Source.LoopbackLagFrames;
                            bool wasAudible = Environment.TickCount64 - s.LastAudibleTicks <= 2000;
                            if (lag >= 0)
                            {
                                if (!wasAudible)
                                {
                                    // Steering only; the underrun gate and
                                    // the target decay live inside Read
                                    // itself so every lane shares them
                                    // (#325 audit).
                                    if (ShouldRecenterInSilence(lag, s.MirrorLagTarget, LagDeadband))
                                        s.Source.RecenterLoopbackCursor(s.MirrorLagTarget);
                                }
                                else
                                {
                                    inFrames += ComputeLagTrim(lag, s.MirrorLagTarget, LagDeadband);
                                }
                            }

                            s.Source.Read(pull, 0, inFrames * 2);

                            // Authored haptics (HM#39): taken ahead of the
                            // speaker idle gate, since a game can drive the
                            // actuators while the speaker mix is silent. A
                            // no-op when the slot has no composite persona
                            // or the ring lacks a whole tick.
                            // Computed before the mic manager: a tick that
                            // ships an audio report (speaker or haptics)
                            // carries the mic session byte in its own packet
                            // 0x11 header, and the manager must know that to
                            // hold the one-report-per-tick contract.
                            bool audible = Environment.TickCount64 - s.LastAudibleTicks <= 2000;
                            bool haveHaptics = false;
                            if (!s.IsDs4)
                            {
                                haveHaptics = TryTakeDs5HapticTick(s, hapticPcm, out _);
                                ManageDs5MicOpen(s, hapticReport, carriedByStream: audible || haveHaptics);
                            }

                            // Idle gate (DualSense): after 2 s of silence stop
                            // sending so the pad's radio and our CPU rest. The
                            // read above keeps the ring cursor live and the
                            // activity stamp fresh.
                            _personaLastAudible = audible;

                            // Heartbeat BEFORE the gate, so a tick that sends
                            // nothing still reports why (#300 field diagnosis).
                            if (!s.IsDs4) Ds5BtHeartbeat(s, pull, inFrames, audible);

                            // The DualShock 4 skips the idle gate (#528): its
                            // stream keeps going while the sink lives, and a
                            // silent pull encodes to silence frames. The
                            // hbashton DS4Windows fork streams silence the same
                            // way to keep the controller's audio clock and FIFO
                            // running, and DS4-Sound-Link's notes say a stop
                            // pops the controller and switches its headphone
                            // amplifier off. So the pad receives a report of
                            // silence about every 16 ms for the life of its
                            // sink, by design. A sink exists while the mirror,
                            // controller-routed sound macros or an audio persona
                            // want this pad, and a pad none of them want gets no
                            // audio reports at all.
                            if (s.IsDs4)
                            {
                                Ds4BtTick(s, pull, inFrames);
                                continue;
                            }

                            if (!audible)
                            {
                                // No speaker this tick. Haptics, if any, go on
                                // their own as report 0x32.
                                if (haveHaptics) SendDs5BtHapticOnly(s, hapticPcm, hapticReport);
                                continue;
                            }

                            // 512→480 linear time-compression (pitch-exact).
                            double step = inFrames / (double)Ds5OpusFrameSamples;
                            for (int o = 0; o < Ds5OpusFrameSamples; o++)
                            {
                                double pos = o * step;
                                int i0 = (int)pos;
                                double t = pos - i0;
                                int i1 = Math.Min(i0 + 1, inFrames - 1);
                                frame[o * 2] = (float)(pull[i0 * 2] * (1 - t) + pull[i1 * 2] * t);
                                frame[o * 2 + 1] = (float)(pull[i0 * 2 + 1] * (1 - t) + pull[i1 * 2 + 1] * t);
                            }
                            // One report per tick for the one audio session:
                            // when this tick also has actuator data, it rides
                            // the SAME 0x35 as a chained 0x12 packet (#300).
                            SendDs5BtFrame(s, frame, opus, report, haveHaptics ? hapticPcm : null);
                            _personaSpkSends++;
                        }
                        catch (Exception ex)
                        {
                            // Name the fault (#325 regression): the 9983bffd buffer
                            // overrun sat in this catch invisibly, so the
                            // reporter's log showed a 5 s detach/rebuild
                            // loop with no cause. Rare by definition (a
                            // failed sink stops ticking), so the line
                            // cannot flood.
                            Engine.SdlDiagLog.WriteLine("BTAUDIO tick fault guid="
                                + s.DeviceGuid.ToString("N").Substring(0, 8)
                                + " " + ex.GetType().Name + ": " + ex.Message);
                            s.TransportFailed = true;
                        }
                    }

                    // Consumer network lane (#138): peer:// pads have no local
                    // transport, so the same per-pad mix (test tone + slot macros +
                    // system passthrough) is pulled here and shipped to the owner,
                    // who re-renders it to the real pad speaker. Ships continuously —
                    // silence included — at the same 48 kHz pull as the BT lanes, so
                    // the owner's ring stays primed and the next sound starts gapless;
                    // the owner's own idle gate rests the radio when the audio is silent.
                    peerSinks.Clear();
                    if (_running)
                        lock (_lock)
                            foreach (var s in _sinks.Values)
                                if (s.IsPeer) peerSinks.Add(s);
                    foreach (var s in peerSinks)
                    {
                        try { ShipPeerAudioTick(s, pull); }
                        catch { /* one bad tick never kills the lane */ }
                    }

                    // One tick per cadence on an absolute schedule. Lateness
                    // is never repaid: a missed slot is skipped (schedule
                    // re-snaps), because catch-up frames are back-to-back
                    // deliveries — the exact burst the firmware drops — and
                    // each one also drains 512 ring frames with no real time
                    // passing. The pad conceals a missing frame gracefully.
                    AudioPacingBoundary?.Invoke(false);
                    long nowTicks = clock.GetTimestamp();
                    if (next <= nowTicks) next = nowTicks + cadTicks;
                    double waitMs = (next - nowTicks) / ticksPerMillisecond;
                    if (hrTimer != IntPtr.Zero) NativeMethods.HighResWait(hrTimer, waitMs);
                    else Thread.Sleep((int)Math.Max(1, waitMs));
                    next += cadTicks;
                }
            }
            finally
            {
                if (hrTimer != IntPtr.Zero) NativeMethods.CloseHandle(hrTimer);
                NativeMethods.timeEndPeriod(1);
            }
        }

        /// <summary>Consumer (#138): pull one tick of a peer pad's per-pad mix (test
        /// tone + slot macros + system passthrough) and ship it as s16 48 kHz stereo
        /// in sub-MTU 1024 B blocks to the owner, at the level a local pad of its kind
        /// would play. A DualSense's speaker volume is a firmware byte in the effect
        /// body the owner replays, and a DualShock 4's macro sounds carry the master
        /// volume in their samples (<see cref="GetSlotSinkMixers"/>).</summary>
        private static void ShipPeerAudioTick(Sink s, float[] pull)
        {
            // Same drift trim as the BT lanes: steer the consumer's loopback cursor to
            // a steady cushion by consuming a few frames more/fewer, never by skipping.
            int inFrames = BtPullFrames;
            int lag = s.Source.LoopbackLagFrames;          // -1 when passthrough is off
            if (lag >= 0)
            {
                // Steer to the LIVE target (#325 audit): Read's stall resync
                // lands the cursor at MirrorLagTarget, and steering to the
                // fixed floor while the target sat escalated kept the trim
                // engaged against a cushion the resync would immediately
                // rebuild.
                if (lag > s.MirrorLagTarget + LagDeadband) inFrames += BtPeerTrimFrames;
                else if (lag < s.MirrorLagTarget - LagDeadband) inFrames -= BtPeerTrimFrames;
            }

            s.Source.Read(pull, 0, inFrames * 2);          // macros + test tone + passthrough

            // float -> s16 LE into a per-sink carry, flushed in exact 1024 B blocks.
            s.ShipBuf ??= new byte[MaxTickReadFloats * 2 + RemoteAudioBlockBytes];
            int n = inFrames * 2;
            for (int i = 0; i < n; i++)
            {
                short v = (short)Math.Clamp((int)(pull[i] * 32767f), short.MinValue, short.MaxValue);
                s.ShipBuf[s.ShipCount++] = (byte)v;
                s.ShipBuf[s.ShipCount++] = (byte)(v >> 8);
            }

            int off = 0;
            while (s.ShipCount - off >= RemoteAudioBlockBytes) // 1024 B = 256 frames; +30 B seal < MTU
            {
                var block = new byte[RemoteAudioBlockBytes];
                Buffer.BlockCopy(s.ShipBuf, off, block, 0, RemoteAudioBlockBytes);
                RemoteLinkOutputRouter.ShipAudio(s.HidPath, block);
                off += RemoteAudioBlockBytes;
            }
            if (off > 0)
            {
                Buffer.BlockCopy(s.ShipBuf, off, s.ShipBuf, 0, s.ShipCount - off);
                s.ShipCount -= off;
            }
        }

        /// <summary>The BT audio lane a path plays through. Over Bluetooth
        /// the sink is addressed by PACKET ID, not by OutputPathSelect:
        /// 0x13 is the internal speaker, 0x16 the headset jack
        /// (dualsense-bt-haptics HeadsetPlayMusic Program.cs:55, "Speaker:
        /// 0x13 Headset: 0x16"; that reference sends no path register at
        /// all, so the pid alone routes). PadForge hardcoded 0x13, which is
        /// why every headphone path was speaker-only over BT.
        /// Owner-reported 2026-08-01.
        ///
        /// <para>Headset + Speaker rides the headset lane alone, plus the
        /// OutputPathSelect register (path 2, L_L_R) the dispatcher writes.
        /// One report id carries one stream. The first cut sent the same
        /// frame on both lanes, two 0x35 reports per tick sharing one seq
        /// counter, so each lane's stream saw +2 sequence jumps every tick.
        /// That is the warble signature of the 2026-07-31 bring-up ("the
        /// firmware drops/garbles on seq jumps, and a discontinuous Opus
        /// stream decodes as WARBLE"), and the owner heard it as "garbled
        /// with headphone+speaker".</para></summary>
        internal static byte Ds5BtAudioLanePid(int outputPath) => outputPath switch
        {
            1 => 0x16,   // StereoHeadset
            2 => 0x16,   // MonoHeadset
            3 => 0x16,   // HeadsetAndSpeaker: the headset lane alone
            _ => 0x13,   // Default / SpeakerOnly
        };

        /// <summary>Whether the BT frame must be folded to mono before
        /// encoding. Every path except Headphones (Stereo) ends at a mono
        /// sink: paths 2/3 by their own firmware register semantics, and
        /// the 0x13 speaker lane (Automatic / SpeakerOnly) because the
        /// pad's MONO speaker taps ONE channel of the stereo stream
        /// rather than downmixing it. Hardware-observed 2026-08-07: an
        /// unfolded stereo stream on 0x13 played only the RIGHT channel
        /// through the speaker, and left-only content was inaudible. The
        /// USB shaper has always encoded the same convention (DSY-v2:
        /// the mono program mix goes INTO the tap channel).</summary>
        internal static bool Ds5BtFrameNeedsMonoFold(int outputPath) => outputPath != 1;

        /// <summary>Folds a stereo frame to mono in place, for the mono
        /// paths (both ears the same, and the split path's speaker copy).</summary>
        internal static void FoldFrameToMono(float[] frame)
        {
            for (int i = 0; i + 1 < frame.Length; i += 2)
            {
                float m = Math.Clamp((frame[i] + frame[i + 1]) * 0.5f, -1f, 1f);
                frame[i] = m;
                frame[i + 1] = m;
            }
        }

        /// <summary>Encode one 10 ms frame from <paramref name="pull"/> and
        /// send it as a 0x35 report on the lane the device's output path
        /// selects (speaker or headset).</summary>
        /// <param name="hapticPcm">This tick's actuator block when the game is
        /// driving the speaker AND the haptics together, else null. Non-null
        /// makes this one combined report instead of two (#300).</param>
        private static void SendDs5BtFrame(Sink s, float[] pull, byte[] opus, byte[] report,
                                           short[] hapticPcm = null)
        {
            int outPath = ResolvedPathOf(s.Slot, s.DeviceGuid);
            // Mono sinks get a mono frame (see Ds5BtFrameNeedsMonoFold):
            // the split/mono headset paths by register semantics, and the
            // 0x13 speaker lane because the mono speaker taps one channel.
            if (Ds5BtFrameNeedsMonoFold(outPath)) FoldFrameToMono(pull);

            s.Ds5OpusEncoder ??= CreateDs5OpusEncoder();
            int n;
            try { n = s.Ds5OpusEncoder.Encode(pull.AsSpan(), Ds5OpusFrameSamples, opus.AsSpan(), Ds5OpusBytes); }
            catch
            {
                s.Ds5OpusEncoder = null;
                // The caller already drained this tick's haptic ring for the
                // combined report; dropping it here would eat the tick
                // (pre-combined, the haptics shipped regardless of the
                // speaker encoder).
                if (hapticPcm != null) SendDs5BtHapticOnly(s, hapticPcm, report);
                return;
            }

            if (hapticPcm != null)
            {
                // Speaker + haptics in one tick: ONE report, one session
                // header, one counter (#300). Two reports made the device's
                // single audio session see a counter that jumped back and
                // forth, and it stalled for about a second and then resumed
                // only one of the two.
                BuildDs5BtCombinedReport(ResolveAudioBufferLength(s.Slot, s.DeviceGuid),
                                         report, s.Ds5Seq, s.Ds5PktCounter, MicOpenFor(s),
                                         hapticPcm, opus, n, Ds5BtAudioLanePid(outPath));
                s.Ds5Seq = (s.Ds5Seq + 1) & 0x0F;
                s.Ds5PktCounter++;
                bool combinedFail = true;
                bool combinedSent = s.Tx != null && s.Tx.TrySend(s.BtHandle, report, out combinedFail);
                if (!combinedSent && combinedFail) s.TransportFailed = true;
                Ds5BtNoteSend(s, combinedSent, combinedFail, combined: true, hapticOnly: false);
                _personaHapticSends++;
                return;
            }

            Array.Clear(report, 0, report.Length);
            report[0] = 0x35;
            report[1] = (byte)((s.Ds5Seq & 0x0F) << 4);
            s.Ds5Seq = (s.Ds5Seq + 1) & 0x0F;
            // packet 0x11: session header (SAxense default, no handshake).
            // Byte 4 is the mic session command: 0xFE closes, 0xFF opens.
            // It MUST track the live mic session, because every audio
            // report carries this header and a steady 0xFE re-closes a mic
            // the persona just opened. Proven by PersonaVerify on
            // 2026-07-31: rendering audio silenced the capture endpoint
            // (rms 0.0556 -> 0.0000) until this followed Ds5MicOpen. The
            // TechAntohere dump left this as an open question and the
            // answer is that open is NOT latched.
            report[2] = 0x11 | 0x80;
            report[3] = 7;
            report[4] = Ds5MicSessionByte(MicOpenFor(s));
            report[9] = ResolveAudioBufferLength(s.Slot, s.DeviceGuid);
            report[10] = s.Ds5PktCounter++;
            // Audio lane packet: 0x13 speaker / 0x16 headset, one Opus
            // frame filling the slot.
            report[11] = (byte)(Ds5BtAudioLanePid(outPath) | 0x80);
            report[12] = (byte)Ds5OpusBytes;
            Array.Copy(opus, 0, report, 13, Math.Min(n, Ds5OpusBytes));
            uint crc = Crc32(report, Ds5BtReportSize - 4);
            report[Ds5BtReportSize - 4] = (byte)(crc & 0xFF);
            report[Ds5BtReportSize - 3] = (byte)((crc >> 8) & 0xFF);
            report[Ds5BtReportSize - 2] = (byte)((crc >> 16) & 0xFF);
            report[Ds5BtReportSize - 1] = (byte)(crc >> 24);

            bool hardFail = true; // no pool == hard failure
            bool sent = s.Tx != null && s.Tx.TrySend(s.BtHandle, report, out hardFail);
            Ds5BtNoteSend(s, sent, hardFail, combined: false, hapticOnly: false);
            if (!sent)
            {
                if (hardFail)
                {
                    // I/O error — mark and let the worker detach/rebuild on
                    // its 5 s cadence.
                    s.TransportFailed = true;
                }
                // else: pool saturated (link backpressure) — drop this frame;
                // the pad conceals one missing frame far better than it
                // handles a catch-up burst.
                return;
            }

        }

        private const int Ds5HapticFramesPerTick = 512;  // 48 kHz frames per 10.667 ms tick
        internal const int Ds5HapticBtReportSize = 142;   // report 0x32 wire size (Sony BT: 0x31=78, +64 per ID)

        /// <summary>Mic session command carried in every audio report's
        /// packet 0x11 header (payload byte 0). 0xFF opens, 0xFE closes.
        /// It MUST follow the live session: mic-open is NOT latched, so a
        /// steady 0xFE in the speaker/haptic streams re-closes a mic the
        /// persona just opened. Found by PersonaVerify 2026-07-31, capture
        /// rms fell 0.0556 to 0.0000 the moment rendering started.</summary>
        internal static byte Ds5MicSessionByte(bool micOpen) => micOpen ? (byte)0xFF : (byte)0xFE;

        /// <summary>Pure builder for the report 0x32 haptics frame
        /// (packets 0x11 + 0x12), CRC included. Returns true when the
        /// decimated block carries signal. Extracted as a test seam so the
        /// wire format is pinned by PadForge.Tests: the per-stream
        /// sequence, the mic-session byte, the 16-block-mean s8
        /// decimation, and the CRC placement have each regressed once.
        /// Deterministic: no clock, no I/O, no shared state.</summary>
        internal static bool BuildDs5BtHapticReport(byte[] report, int seq, byte pktCounter,
            byte audioBufferLength,
                                                    bool micOpen, ReadOnlySpan<short> pcm)
        {
            Array.Clear(report, 0, Ds5HapticBtReportSize);
            report[0] = 0x32;
            report[1] = (byte)((seq & 0x0F) << 4);
            // packet 0x11: session header (SAxense default, no handshake).
            // The counter is the SHARED session counter (see Ds5PktCounter's
            // field comment): the pad tracks one session across 0x32 and
            // 0x35, and a private counter here was discussion #300's stall.
            report[2] = 0x11 | 0x80;
            report[3] = 7;
            report[4] = Ds5MicSessionByte(micOpen);
            report[9] = audioBufferLength;
            report[10] = pktCounter;
            // packet 0x12: 64 bytes of s8 stereo 3 kHz actuator PCM,
            // decimated 16:1 from the 48 kHz tick by block mean.
            bool signal = WriteDs5HapticPacket(report, 11, pcm);
            uint c = Crc32(report, Ds5HapticBtReportSize - 4);
            report[Ds5HapticBtReportSize - 4] = (byte)(c & 0xFF);
            report[Ds5HapticBtReportSize - 3] = (byte)((c >> 8) & 0xFF);
            report[Ds5HapticBtReportSize - 2] = (byte)((c >> 16) & 0xFF);
            report[Ds5HapticBtReportSize - 1] = (byte)(c >> 24);
            return signal;
        }

        /// <summary>Writes the packet 0x12 actuator block at
        /// <paramref name="at"/> and returns whether it carries signal.
        /// 48 kHz stereo s16 to 3 kHz stereo s8 by 16-sample block mean then
        /// high byte, the references' resample-then-high-byte pipeline
        /// (dualsense-bt-haptics Program.cs:198-208, DualSenseY-v2
        /// audioPassthrough.cpp:392). Shared by the haptics-only report and
        /// the combined report so one decimation serves both.</summary>
        private static bool WriteDs5HapticPacket(byte[] report, int at, ReadOnlySpan<short> pcm)
        {
            report[at] = 0x12 | 0x80;
            report[at + 1] = 64;
            bool signal = false;
            for (int o = 0; o < 32; o++)
            {
                int accL = 0, accR = 0;
                int b = o * 16 * 2;
                for (int k = 0; k < 16; k++) { accL += pcm[b + k * 2]; accR += pcm[b + k * 2 + 1]; }
                byte l = unchecked((byte)Math.Clamp((accL / 16) >> 8, -128, 127));
                byte r = unchecked((byte)Math.Clamp((accR / 16) >> 8, -128, 127));
                report[at + 2 + o * 2] = l;
                report[at + 3 + o * 2] = r;
                if (l != 0 || r != 0) signal = true;
            }
            return signal;
        }

        /// <summary>Offset of the audio packet in a COMBINED report: the
        /// 0x11 header (2 + 7) then the 0x12 actuator packet (2 + 64).</summary>
        internal const int Ds5BtCombinedAudioPacketAt = 11 + 2 + 64;   // 77

        /// <summary>Builds ONE report 0x35 carrying the 0x11 session header,
        /// the 0x12 actuator packet AND the audio-lane packet, for a tick
        /// where the game drives the speaker and the haptics together.
        ///
        /// <para>WHY this exists (discussion #300, reported by vlue-c and
        /// reproduced with his PersonaVerify phases). Speaker-only worked and
        /// haptics-only worked, but starting one while the other ran stalled
        /// the pad for about a second and then resumed only ONE of them. The
        /// cause is that both reports carry the packet 0x11 audio SESSION
        /// header, and PadForge ran a separate rolling packet counter and
        /// sequence nibble for each report id. The device tracks one session,
        /// so it saw a counter that jumped back and forth, which is the same
        /// sequence-discontinuity failure this file already documents one
        /// level down (two 0x35 lanes sharing a counter garbled the audio).
        /// The reference is explicit that the report id is not what
        /// identifies the stream: dualsense-bt-haptics Program.cs:172 notes
        /// that it depends on the PACKET id, not the report id, and that 0x32
        /// and 0x35 are interchangeable carriers. Packets are a sized TLV
        /// chain (DualSenseY-v2 audioPassthrough.cpp:343-400 models exactly
        /// that and appends packets by offset), so one report can carry
        /// both payloads. The same reference sketches a third chained packet
        /// at byte 77, which is precisely where the audio packet lands
        /// here.</para></summary>
        internal static bool BuildDs5BtCombinedReport(
            byte audioBufferLength,
            byte[] report, int seq, byte pktCounter, bool micOpen,
            ReadOnlySpan<short> hapticPcm, ReadOnlySpan<byte> opus, int opusBytes, byte lanePid)
        {
            Array.Clear(report, 0, Ds5BtReportSize);
            report[0] = 0x35;
            report[1] = (byte)((seq & 0x0F) << 4);
            report[2] = 0x11 | 0x80;
            report[3] = 7;
            report[4] = Ds5MicSessionByte(micOpen);
            report[9] = audioBufferLength;
            report[10] = pktCounter;
            bool signal = WriteDs5HapticPacket(report, 11, hapticPcm);
            int at = Ds5BtCombinedAudioPacketAt;
            report[at] = (byte)(lanePid | 0x80);
            report[at + 1] = (byte)Ds5OpusBytes;
            opus.Slice(0, Math.Min(opusBytes, Ds5OpusBytes)).CopyTo(report.AsSpan(at + 2));
            uint c = Crc32(report, Ds5BtReportSize - 4);
            report[Ds5BtReportSize - 4] = (byte)(c & 0xFF);
            report[Ds5BtReportSize - 3] = (byte)((c >> 8) & 0xFF);
            report[Ds5BtReportSize - 2] = (byte)((c >> 16) & 0xFF);
            report[Ds5BtReportSize - 1] = (byte)(c >> 24);
            return signal;
        }

        /// <summary>Pulls this tick's actuator block, if there is a whole one,
        /// and reports whether it should go on the wire. Split out of the send
        /// so the tick can decide between a haptics-only 0x32 and a COMBINED
        /// 0x35 before anything is built (#300): the two must never both go
        /// out in one tick, because they feed one audio session.</summary>
        private static bool TryTakeDs5HapticTick(Sink s, short[] pcm, out bool signal)
        {
            signal = false;
            if (!_personaHapticRings.TryGetValue(s.DeviceGuid, out var ring)) return false;
            ring.NotePolled();
            if (ring.FramesAvailable < Ds5HapticFramesPerTick) return false; // whole ticks only
            ring.ReadFrames(pcm, Ds5HapticFramesPerTick);

            // Signal detection mirrors the decimation the builders perform, so
            // the silence gate agrees with what would actually be sent.
            for (int o = 0; o < 32 && !signal; o++)
            {
                int accL = 0, accR = 0;
                int b = o * 16 * 2;
                for (int k = 0; k < 16; k++) { accL += pcm[b + k * 2]; accR += pcm[b + k * 2 + 1]; }
                if (unchecked((byte)Math.Clamp((accL / 16) >> 8, -128, 127)) != 0
                    || unchecked((byte)Math.Clamp((accR / 16) >> 8, -128, 127)) != 0)
                    signal = true;
            }

            // Silence gate, mirror of the speaker lane's: keep a 2 s hangover
            // so short gaps stay continuous, then stop sending entirely. The
            // ring was drained above either way, so silence costs no radio.
            long nowTicks = Environment.TickCount64;
            if (signal) s.Ds5HapticAudibleTicks = nowTicks;
            else if (nowTicks - s.Ds5HapticAudibleTicks > 2000) return false;
            return true;
        }

        /// <summary>Ships the actuator block on its own, for a tick with no
        /// speaker audio. Rides the shared session counters.</summary>
        private static void SendDs5BtHapticOnly(Sink s, short[] pcm, byte[] report)
        {
            BuildDs5BtHapticReport(report, s.Ds5Seq, s.Ds5PktCounter,
                                   ResolveAudioBufferLength(s.Slot, s.DeviceGuid),
                                   MicOpenFor(s), pcm);
            s.Ds5Seq = (s.Ds5Seq + 1) & 0x0F;
            s.Ds5PktCounter++;

            bool hardFail = false;
            bool sent = s.Tx != null && s.Tx.TrySend(s.BtHandle, report, out hardFail);
            if (!sent && hardFail) s.TransportFailed = true;
            Ds5BtNoteSend(s, sent, hardFail, combined: false, hapticOnly: true);
            _personaHapticSends++;
            long hnow = Environment.TickCount64;
            if (hnow - _personaHapticLastLog >= 2000)
            {
                _personaHapticLastLog = hnow;
                Engine.SdlDiagLog.WriteLine($"PERSONA bt-haptic sends={_personaHapticSends} lastSent={sent}");
            }
        }

        private static long _personaHapticSends, _personaHapticLastLog, _personaSpkSends;
        private static volatile bool _personaLastAudible;

        // ── DS5 BT audio heartbeat (discussion #300 field diagnosis) ──
        //
        // One line per second per sink, printed UNCONDITIONALLY while the
        // stream thread is alive, so its absence means the thread stopped
        // rather than "the audio went quiet". That positive control is the
        // point: a silent lane and dead instrumentation look identical
        // otherwise, which is how a "silent sink" gets mis-diagnosed.
        //
        // It separates the three causes a user cannot tell apart by ear:
        //   capW == 0        Windows stopped handing us the render stream
        //                    (another app took the endpoint exclusively, or
        //                    the default endpoint moved). Nothing to send.
        //   capW > 0, peak 0 we are being handed silence: the game is not
        //                    rendering to this endpoint.
        //   peak > 0, sent 0 we have audio and are not putting it on the
        //                    wire: the idle gate, the pool, or the transport.
        //   sent > 0         it left this machine, so anything still wrong is
        //                    on the pad side of the link.
        private sealed class BtHeartbeat
        {
            public long LastLog, LastCapWrite;
            public int Sent, Saturated, Failed, Combined, HapticOnly, Ticks;
            public float Peak;
        }
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, BtHeartbeat>
            _btHeartbeats = new();

        private static void Ds5BtHeartbeat(Sink s, float[] pull, int frames, bool audible)
        {
            // Bench sessions only (PADFORGE_DIAG armed). The crash ring holds
            // 4,000 lines, and a line per second per pad would evict the context
            // a crash report actually needs.
            if (!Engine.SdlDiagLog.IsMirroring) return;
            var hb = _btHeartbeats.GetOrAdd(s.DeviceGuid, _ => new BtHeartbeat());
            hb.Ticks++;
            int n = Math.Min(frames * 2, pull.Length);
            for (int i = 0; i < n; i++)
            {
                float a = pull[i] < 0 ? -pull[i] : pull[i];
                if (a > hb.Peak) hb.Peak = a;
            }

            long now = Environment.TickCount64;
            if (hb.LastLog == 0) { hb.LastLog = now; return; }
            if (now - hb.LastLog < 1000) return;

            long capW = 0;
            var cap = s.Capture;
            if (cap != null) { lock (cap.Ring) capW = cap.Write; }
            long capDelta = hb.LastCapWrite == 0 ? 0 : capW - hb.LastCapWrite;
            int hapAvail = _personaHapticRings.TryGetValue(s.DeviceGuid, out var hr) ? hr.FramesAvailable : -1;

            Engine.SdlDiagLog.WriteLine(
                "BTAUDIO guid=" + s.DeviceGuid.ToString("N").Substring(0, 8)
                + " ticks=" + hb.Ticks
                + " peak=" + hb.Peak.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture)
                + " audible=" + (audible ? 1 : 0)
                + " capW=" + capDelta
                + " pass=" + (s.PassthroughOn ? 1 : 0)
                + " lag=" + s.Source?.LoopbackLagFrames
                + " hapAvail=" + hapAvail
                + " under=" + s.MirrorUnderruns + " zf=" + s.MirrorZeroFillFrames
                + " tgt=" + s.MirrorLagTarget
                + " sent=" + hb.Sent + " sat=" + hb.Saturated + " fail=" + hb.Failed
                + " combined=" + hb.Combined + " hapOnly=" + hb.HapticOnly
                + " txFailed=" + (s.TransportFailed ? 1 : 0));

            hb.LastLog = now;
            hb.LastCapWrite = capW;
            hb.Sent = hb.Saturated = hb.Failed = hb.Combined = hb.HapticOnly = hb.Ticks = 0;
            hb.Peak = 0f;
            s.MirrorUnderruns = 0;
            s.MirrorZeroFillFrames = 0;
        }

        /// <summary>Last successful audio send per pad, stamped so the
        /// voice lane can tell a live persona stream is carrying the mic
        /// session byte and stand down its own 0x32 toggles (one session,
        /// one counter stream, the #300 rule).</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, long> _sinkAudioTicks = new();

        internal static bool SinkAudioLiveFor(Guid padGuid)
            => _sinkAudioTicks.TryGetValue(padGuid, out long t)
               && Environment.TickCount64 - t < 500;

        private static void Ds5BtNoteSend(Sink s, bool sent, bool hardFail, bool combined, bool hapticOnly)
        {
            if (sent) _sinkAudioTicks[s.DeviceGuid] = Environment.TickCount64;
            if (!_btHeartbeats.TryGetValue(s.DeviceGuid, out var hb)) return;
            if (sent) hb.Sent++;
            else if (hardFail) hb.Failed++;
            else hb.Saturated++;
            if (combined) hb.Combined++;
            if (hapticOnly) hb.HapticOnly++;
        }

        /// <summary>BT mic session state machine, one pass per tick
        /// (<see cref="Ds5MicSession"/>). Sends the mic OPEN toggle when this
        /// pad is the persona feed's BT mic source, and CLOSE when the role
        /// goes away. Report layout from the TechAntohere protocol dump: our
        /// 0x32 stream with the 0x11 packet's first payload byte 0xFF (open)
        /// / 0xFE (close), a zero 0x12 haptic packet, CRC32. Mic-open is not
        /// latched, so the session byte in every audio report must follow
        /// the session (<see cref="Ds5MicSessionByte"/>, proven by
        /// PersonaVerify on 2026-07-31): a tick whose audio report carries
        /// the byte sends no toggle of its own.</summary>
        private static void ManageDs5MicOpen(Sink s, byte[] report, bool carriedByStream)
        {
            var feed = FindFeedForBtMicPad(s.DeviceGuid);
            bool want = EnableBtMic && feed != null;
            // carriedByStream: this tick ships an audio report whose own
            // packet 0x11 header carries the session byte, so a standalone
            // toggle would make TWO reports in one tick, the cadence the
            // firmware contract forbids. State flips ride the stream then.
            // Scrub: a mic session outlives PadForge on the pad, across app
            // restarts, and an open mic corrupts SDL's input parsing (see
            // EnableBtMic). One unconditional CLOSE per transport restores
            // the pure-HID 0x31 stream, harmless when the mic was never
            // opened.
            var (toggle, what) = s.Ds5Mic.Step(want, feed?.BtMicRxFrames ?? 0, carriedByStream, Environment.TickCount64);
            if (toggle != Ds5MicSession.Toggle.None && !carriedByStream)
                SendDs5BtMicToggle(s, report, open: toggle == Ds5MicSession.Toggle.Open);
            if (what != null)
                Engine.SdlDiagLog.WriteLine("PERSONA mic " + what
                    + (toggle == Ds5MicSession.Toggle.None ? "" : carriedByStream ? " carried by stream" : " sent"));
        }

        /// <summary>
        /// A DualSense's Bluetooth microphone session as its sink keeps it,
        /// one step per BT tick (<see cref="ManageDs5MicOpen"/>): opened when
        /// the pad is the persona feed's Bluetooth microphone, the open sent
        /// again every 2 s while no frame came (5 tries), sent again when
        /// frames that came stop for 3 s, and a fresh burst of tries 30 s
        /// after one ran out, the voice lane's own recovery
        /// (<see cref="VoiceBtMicLoop"/>). While the stream carries the
        /// session byte, every report is the resend, and the toggles stand
        /// down. Closed when the role goes, with one close per transport
        /// that scrubs a session left open from before. Pure over its fields
        /// and the clock it is given.
        /// </summary>
        internal sealed class Ds5MicSession
        {
            /// <summary>0 closed, 1 open-requested.</summary>
            public int Open;
            public long SentTicks;
            public int Tries;
            public bool CloseScrubbed;
            /// <summary>The reader's frame count at the last change, and
            /// when it changed.</summary>
            public long SeenFrames, FrameTicks;

            internal enum Toggle { None, Open, Close }

            /// <summary>One tick: the toggle to send, and what happened in
            /// words for the log, or null.</summary>
            internal (Toggle Toggle, string What) Step(bool want, long rxFrames, bool carriedByStream, long now)
            {
                if (!want && Open == 0 && !CloseScrubbed)
                {
                    CloseScrubbed = true;
                    return (Toggle.Close, "CLOSE scrub");
                }
                if (want && Open == 0)
                {
                    Open = 1;
                    SentTicks = now;
                    Tries = 1;
                    SeenFrames = rxFrames;
                    FrameTicks = now;
                    return (Toggle.Open, "OPEN");
                }
                if (want)
                {
                    if (rxFrames != SeenFrames)
                    {
                        SeenFrames = rxFrames;
                        FrameTicks = now;
                    }
                    if (carriedByStream) return (Toggle.None, null);
                    if (rxFrames == 0 && Tries < 5 && now - SentTicks >= 2000)
                    {
                        // Frames are the ack, and a lost toggle needs a resend.
                        SentTicks = now;
                        Tries++;
                        return (Toggle.Open, "OPEN retry " + Tries);
                    }
                    if (rxFrames > 0 && now - FrameTicks > 3000)
                    {
                        // Frames flowed and then stopped while the session is
                        // held: another writer closed it. Take it back.
                        SentTicks = now;
                        FrameTicks = now;
                        return (Toggle.Open, "re-OPEN (frames stalled)");
                    }
                    if (rxFrames == 0 && Tries >= 5 && now - SentTicks >= 30_000)
                    {
                        // The burst ran out with no ack. The next tick starts
                        // a fresh one, so a pad that recovers comes back.
                        Open = 0;
                        return (Toggle.None, "open burst re-armed");
                    }
                    return (Toggle.None, null);
                }
                if (Open == 1)
                {
                    Open = 0;
                    return (Toggle.Close, "CLOSE");
                }
                return (Toggle.None, null);
            }
        }

        private static void SendDs5BtMicToggle(Sink s, byte[] report, bool open)
        {
            FillDs5MicToggle(report, open, s.Slot, s.DeviceGuid, s.Ds5PktCounter++);
            if (s.Tx != null) s.Tx.TrySend(s.BtHandle, report, out _);
        }

        /// <summary>The mic open/close report, one wire shape for every
        /// sender: the persona tick, the reader-handle stop path, and the
        /// voice-only lane. Report 0x32 carrying packet 0x11 (byte 4 = 0xFF
        /// open / 0xFE close) plus an empty 0x12 haptic packet, CRC32 at
        /// the tail.</summary>
        private static void FillDs5MicToggle(byte[] report, bool open, int slot, Guid deviceGuid, byte pktCounter)
        {
            Array.Clear(report, 0, Ds5HapticBtReportSize);
            report[0] = 0x32;
            report[1] = 0x00;                       // per the dump, not a seq nibble
            report[2] = 0x11 | 0x80;
            report[3] = 7;
            report[4] = open ? (byte)0xFF : (byte)0xFE;
            report[9] = ResolveAudioBufferLength(slot, deviceGuid);
            report[10] = pktCounter;
            report[11] = 0x12 | 0x80;
            report[12] = 64;                        // 64 zero haptic bytes follow
            uint crc = Crc32(report, Ds5HapticBtReportSize - 4);
            report[Ds5HapticBtReportSize - 4] = (byte)(crc & 0xFF);
            report[Ds5HapticBtReportSize - 3] = (byte)((crc >> 8) & 0xFF);
            report[Ds5HapticBtReportSize - 2] = (byte)((crc >> 16) & 0xFF);
            report[Ds5HapticBtReportSize - 1] = (byte)(crc >> 24);
        }

        // ── Voice-only Bluetooth mic session (issue #317) ──

        private static int ResolveVoiceMicSlot(Guid deviceGuid)
        {
            int sinkSlot = SlotOfDevice(deviceGuid);
            if (sinkSlot >= 0) return sinkSlot;
            var settings = SettingsManager.UserSettings;
            if (settings == null) return -1;
            int owner = -1;
            lock (settings.SyncRoot)
                foreach (var setting in settings.Items)
                    if (setting != null && setting.InstanceGuid == deviceGuid
                        && (uint)setting.MapTo < MaxPads && (owner < 0 || setting.MapTo < owner))
                        owner = setting.MapTo;
            return owner;
        }
        //
        // A DualSense on a NON-full profile has no persona feed, so nothing
        // opens its microphone session and its embedded mic surfaces
        // nowhere. This lane is that session's owner: the same open/close
        // wire shape, the same 0x31 HasMic reader and Opus decode as the
        // persona lane, feeding ONLY the voice tee. Push-to-talk gates the
        // SESSION itself, not just the decode, so idle listening costs no
        // Bluetooth bandwidth and no battery.

        private sealed class VoiceMicLane
        {
            public Guid Pad;
            public string Path;
            public volatile bool Stop;
            /// <summary>Set when the pad's mic session was HANDED OFF to the
            /// persona lane rather than ended: the exit path must then leave
            /// the session open, because one session per pad exists and the
            /// last command wins. A field capture showed this lane's
            /// exit-close killing the persona's session 1.4 s after it
            /// opened, silencing the endpoint for the whole launch.</summary>
            public volatile bool SkipClose;
            public IntPtr Handle;
            public System.Threading.Thread Thread;
            public byte Counter;
            public long RxFrames;
            /// <summary>A Bluetooth DualShock 4 headset microphone (#528),
            /// read by <see cref="Ds4VoiceBtMicLoop"/>.</summary>
            public bool IsDs4;
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, VoiceMicLane>
            _voiceMicLanes = new();

        /// <summary>True when the voice lane wants this pad's mic session
        /// open RIGHT NOW (lane registered and the listen gate open). The
        /// audio reports' session byte consults this, so a persona sink
        /// streaming to the pad carries the voice lane's session instead
        /// of closing it 94 times a second.</summary>
        internal static bool VoiceBtMicWantsOpen(Guid padGuid)
            => _voiceMicLanes.ContainsKey(padGuid)
               && PadForge.Services.VoiceMacroService.ListenGateOpen;

        /// <summary>Sink-side mic byte: the persona's own session OR the
        /// voice lane's want, one answer for every audio report.</summary>
        private static bool MicOpenFor(Sink s)
            => s.Ds5Mic.Open == 1 || VoiceBtMicWantsOpen(s.DeviceGuid);

        internal static bool StartVoiceBtMic(Guid padGuid, string hidPath)
        {
            if (padGuid == Guid.Empty || string.IsNullOrEmpty(hidPath)) return false;
            var ud = SettingsManager.FindDeviceByInstanceGuid(padGuid);
            bool isDs4 = ud != null && IsBluetoothDs4((ushort)ud.VendorId, (ushort)ud.ProdId, hidPath);
            if (isDs4 && !EnableDs4BtMic) return false;
            var lane = new VoiceMicLane { Pad = padGuid, Path = hidPath, IsDs4 = isDs4 };
            if (!_voiceMicLanes.TryAdd(padGuid, lane)) return true; // already running
            lane.Thread = new System.Threading.Thread(() =>
            {
                if (lane.IsDs4) Ds4VoiceBtMicLoop(lane);
                else VoiceBtMicLoop(lane);
            })
            {
                IsBackground = true,
                Name = "VoiceBtMic",
                Priority = System.Threading.ThreadPriority.AboveNormal,
            };
            lane.Thread.Start();
            Engine.SdlDiagLog.WriteLine("VOICE bt-mic lane start pad=" + padGuid.ToString("N").Substring(0, 8));
            return true;
        }

        internal static void StopVoiceBtMic(Guid padGuid)
        {
            if (!_voiceMicLanes.TryRemove(padGuid, out var lane)) return;
            // If the persona's mic lane now owns this pad's session, the
            // exit must not close it: ownership transferred, the session
            // lives on under the new owner.
            lane.SkipClose = IsBtMicLaneActive(padGuid);
            lane.Stop = true;
            var h = lane.Handle;
            if (h != IntPtr.Zero) NativeMethods.CancelIoEx(h, IntPtr.Zero);
        }

        /// <summary>How long a voice lane whose pad left waits between its
        /// tries to open the pad again.</summary>
        internal const int VoiceReopenMs = 1000;

        /// <summary>A voice lane whose read said the pad left its node
        /// (<see cref="ReadEndsReader"/>): its handle goes, and the lane opens
        /// the pad's path again every <see cref="VoiceReopenMs"/> until it
        /// opens or the lane stops. The voice session keeps its lane all the
        /// while, as it would with no failure, and the lane's microphone comes
        /// back with the pad. False when the lane stopped first.</summary>
        private static bool ReopenVoiceLane(VoiceMicLane lane, ref IntPtr h, string what, int error)
        {
            Engine.SdlDiagLog.WriteLine("VOICE " + what + " read ended error=" + error + ", reopening pad=" + lane.Pad.ToString("N").Substring(0, 8));
            lane.Handle = IntPtr.Zero;
            NativeMethods.CloseHandle(h);
            h = IntPtr.Zero;
            while (!lane.Stop)
            {
                for (int waited = 0; waited < VoiceReopenMs && !lane.Stop; waited += 50) System.Threading.Thread.Sleep(50);
                if (lane.Stop) break;
                IntPtr again = NativeMethods.OpenHidSync(lane.Path);
                if (again == IntPtr.Zero || again == new IntPtr(-1)) continue;
                h = again;
                lane.Handle = again;
                // A stop that came during the open canceled nothing: it
                // finds this handle next.
                if (lane.Stop) NativeMethods.CancelIoEx(again, IntPtr.Zero);
                Engine.SdlDiagLog.WriteLine("VOICE " + what + " reopened pad=" + lane.Pad.ToString("N").Substring(0, 8));
                return true;
            }
            return false;
        }

        private static void VoiceBtMicLoop(VoiceMicLane lane)
        {
            IntPtr h = NativeMethods.OpenHidSync(lane.Path);
            if (h == IntPtr.Zero || h == new IntPtr(-1))
            {
                Engine.SdlDiagLog.WriteLine("VOICE bt-mic open FAILED pad=" + lane.Pad.ToString("N").Substring(0, 8));
                _voiceMicLanes.TryRemove(new System.Collections.Generic.KeyValuePair<Guid, VoiceMicLane>(lane.Pad, lane));
                return;
            }
            lane.Handle = h;
            var toggle = new byte[Ds5HapticBtReportSize];
            var report = new byte[547]; // the largest Sony BT report. The DS5's 0x31 input is 78 bytes.
            var dec = OpusCodecFactory.CreateDecoder(Rate, BtMicChannels);
            var pcm = new short[BtMicFrameSamples * BtMicChannels];
            bool sessionOpen = false;
            long openSentTicks = 0;
            long lastFrameTicks = 0;
            int openTries = 0;
            bool decoderStale = false;
            try
            {
                while (!lane.Stop)
                {
                    // The session follows the listen gate. Always-listening
                    // keeps it open; push-to-talk opens on press and closes
                    // after release, which is the battery half of PTT.
                    bool wantOpen = PadForge.Services.VoiceMacroService.ListenGateOpen;
                    long now = Environment.TickCount64;
                    if (SinkAudioLiveFor(lane.Pad))
                    {
                        // A live persona audio stream stamps the session
                        // byte at ~94 Hz and MicOpenFor answers for this
                        // lane, so the stream itself opens and holds the
                        // session. A second writer's 0x32 toggles on a
                        // private counter would inject the exact
                        // discontinuity the one-session rule (#300)
                        // exists to prevent. Track the state, write
                        // nothing.
                        if (wantOpen && !sessionOpen)
                        {
                            sessionOpen = true;
                            openSentTicks = now;
                            openTries = 1;
                            lane.RxFrames = 0;
                        }
                        else if (!wantOpen && sessionOpen)
                        {
                            sessionOpen = false;
                            decoderStale = true;
                        }
                    }
                    else if (wantOpen && !sessionOpen)
                    {
                        FillDs5MicToggle(toggle, true, ResolveVoiceMicSlot(lane.Pad), lane.Pad, lane.Counter++);
                        NativeMethods.WriteFileSyncBestEffort(h, toggle, Ds5HapticBtReportSize);
                        sessionOpen = true;
                        openSentTicks = now;
                        openTries = 1;
                        lane.RxFrames = 0;
                        Engine.SdlDiagLog.WriteLine("VOICE bt-mic OPEN sent pad=" + lane.Pad.ToString("N").Substring(0, 8));
                    }
                    else if (wantOpen && sessionOpen && lane.RxFrames == 0
                             && now - openSentTicks >= 2000 && openTries < 5)
                    {
                        // The persona lane's proven retry: the pad drops an
                        // open now and then, and frames are the only ack.
                        FillDs5MicToggle(toggle, true, ResolveVoiceMicSlot(lane.Pad), lane.Pad, lane.Counter++);
                        NativeMethods.WriteFileSyncBestEffort(h, toggle, Ds5HapticBtReportSize);
                        openSentTicks = now;
                        openTries++;
                        Engine.SdlDiagLog.WriteLine("VOICE bt-mic OPEN retry " + openTries);
                    }
                    else if (wantOpen && sessionOpen && lane.RxFrames > 0
                             && lastFrameTicks != 0 && now - lastFrameTicks > 3000)
                    {
                        // Frames flowed and then stopped while we still hold
                        // the session: another writer closed it underneath
                        // us (the mirror of the handoff hazard). Take it
                        // back.
                        FillDs5MicToggle(toggle, true, ResolveVoiceMicSlot(lane.Pad), lane.Pad, lane.Counter++);
                        NativeMethods.WriteFileSyncBestEffort(h, toggle, Ds5HapticBtReportSize);
                        openSentTicks = now;
                        lastFrameTicks = now;
                        Engine.SdlDiagLog.WriteLine("VOICE bt-mic re-OPEN (frames stalled)");
                    }
                    else if (wantOpen && sessionOpen && lane.RxFrames == 0
                             && openTries >= 5 && now - openSentTicks >= 30_000)
                    {
                        // The burst exhausted with no ack. A dead mic until
                        // session teardown has no exit; re-arm a fresh burst
                        // every 30 s so a recovered pad comes back on its
                        // own.
                        sessionOpen = false;
                        Engine.SdlDiagLog.WriteLine("VOICE bt-mic open burst re-armed");
                    }
                    else if (!wantOpen && sessionOpen)
                    {
                        FillDs5MicToggle(toggle, false, ResolveVoiceMicSlot(lane.Pad), lane.Pad, lane.Counter++);
                        NativeMethods.WriteFileSyncBestEffort(h, toggle, Ds5HapticBtReportSize);
                        sessionOpen = false;
                        decoderStale = true;
                        Engine.SdlDiagLog.WriteLine("VOICE bt-mic CLOSE sent (gate)");
                    }

                    bool read = NativeMethods.ReadFileSync(h, report, report.Length, out int got, out int error);
                    read = ReadOrFault(lane.Pad, read, ref error);
                    if (!read || got < 78)
                    {
                        if (lane.Stop) break;
                        // The pad left its node: open it again in place, since
                        // only a voice session's build starts a lane. The pad
                        // that comes back holds no session, so the open goes
                        // out again.
                        if (!read && ReadEndsReader(error))
                        {
                            if (!ReopenVoiceLane(lane, ref h, "bt-mic", error)) break;
                            sessionOpen = false;
                            decoderStale = true;
                            continue;
                        }
                        System.Threading.Thread.Sleep(50);
                        continue;
                    }
                    if (report[0] != 0x31) continue;
                    if ((report[1] & 0x02) == 0) continue; // plain state report
                    lane.RxFrames++;
                    lastFrameTicks = Environment.TickCount64;
                    if (!sessionOpen) continue; // draining a just-closed session

                    // Opus carries state across packets; after a gate-closed
                    // stretch, start the decoder clean.
                    if (decoderStale) { dec.ResetState(); decoderStale = false; }
                    int n;
                    try { n = dec.Decode(report.AsSpan(3, BtMicPayloadBytes), pcm.AsSpan(), BtMicFrameSamples, false); }
                    catch { continue; }
                    if (n <= 0) continue;
                    // During a hand-off the persona's decode tee already
                    // feeds this pad's session, and two producers into one
                    // recognizer garble both streams. The incoming owner
                    // wins; this lane just drains until its stop lands.
                    if (IsBtMicLaneActive(lane.Pad)) continue;
                    PadForge.Services.VoiceMacroService.SubmitPadMic48k(
                        lane.Pad, pcm.AsSpan(0, n * BtMicChannels), BtMicChannels);
                }
            }
            finally
            {
                // Close the session on the way out, UNLESS ownership moved:
                // one session per pad, last command wins, and closing a
                // handed-off session silences the new owner. Ownership is
                // re-checked HERE, at exit time, not only at stop time
                // (SkipClose): a persona lane or a successor voice lane
                // that started between StopVoiceBtMic and this thread's
                // exit owns the session now, and this lane's stop-time
                // snapshot cannot know that. An orphaned session is still
                // the latch hazard (2026-07-31: a wedged pad until
                // power-cycle), so the close stays for every true exit.
                bool successor = _voiceMicLanes.TryGetValue(lane.Pad, out var cur)
                    && !ReferenceEquals(cur, lane);
                if (!lane.SkipClose && !successor && !IsBtMicLaneActive(lane.Pad))
                {
                    try
                    {
                        FillDs5MicToggle(toggle, false, ResolveVoiceMicSlot(lane.Pad), lane.Pad, lane.Counter++);
                        NativeMethods.WriteFileSyncBestEffort(h, toggle, Ds5HapticBtReportSize);
                        Engine.SdlDiagLog.WriteLine("VOICE bt-mic CLOSE sent (stop)");
                    }
                    catch { }
                }
                else
                {
                    Engine.SdlDiagLog.WriteLine("VOICE bt-mic handed off (no close): "
                        + (successor ? "successor voice lane" : "persona owns the session"));
                }
                if (h != IntPtr.Zero) NativeMethods.CloseHandle(h);
                // Compare-remove: after a stop-then-start cycle the map
                // holds the SUCCESSOR's entry, and a blind remove here
                // deleted it, leaving a live lane unregistered and
                // unstoppable.
                _voiceMicLanes.TryRemove(new System.Collections.Generic.KeyValuePair<Guid, VoiceMicLane>(lane.Pad, lane));
            }
        }

        /// <summary>One DS4 tick: resample the tick's 48 kHz pull to 32 kHz
        /// s16 (persistent-phase linear, exact 3:2 so pitch is exact; the
        /// drift trim arrives through <paramref name="inFrames"/> like the
        /// DS5 lane), encode full 256-sample blocks to 109-byte SBC frames,
        /// then drain the queue the way ds4mac does: wait for four buffered
        /// frames, then ship reports while at least two remain, 4-frame 0x17
        /// preferred and 2-frame 0x14 as the fallback. That means a tick
        /// after a stall sends more than one report on purpose, which is the
        /// reference's proven recovery. The DS5's one-report-per-tick rule
        /// is a DS5 finding and is deliberately not projected here (see the
        /// drain loop's own note). Steady state: 2.67 frames produced per
        /// 10.667 ms tick, one report per ~16 ms.</summary>
        private static void Ds4BtTick(Sink s, float[] pull, int inFrames)
        {
            if (s.Ds4Sbc == null || s.Ds4Pending == null || s.Ds4Frames == null) return;

            // Route (#528): the resolved Output Path picks the target, the
            // speaker (0x02) or the headphone jack (0x24). The speaker is mono
            // and taps one channel of a stereo stream rather than downmixing
            // (the DS5 hardware observation of 2026-08-07, same firmware
            // family), so every route but Headphones (Stereo) folds to mono
            // first, the rule the DS5 lane applies (Ds5BtFrameNeedsMonoFold).
            // pull is refilled per sink, so the in-place fold cannot leak into
            // another sink's tick.
            int outPath = ResolvedPathOf(s.Slot, s.DeviceGuid);
            if (!Ds4BtAudio.IsStereoRoute(outPath)) FoldFrameToMono(pull);
            byte target = Ds4BtAudio.TargetFor(outPath);
            byte mode = Ds4AudioMode(s.DeviceGuid);

            // 48 → 32 kHz, continuous across ticks: the virtual input is
            // [carry] + pull[0..inFrames-1] with position 0 at the carry
            // sample, so every output position has a real interpolation
            // pair and the phase stays in [0, 1.5) — no boundary jitter.
            double pos = s.Ds4ResamplePhase;
            int cap = s.Ds4Pending.Length;
            while (pos < inFrames && s.Ds4PendingCount <= cap - 2)
            {
                int i0 = (int)pos;
                double t = pos - i0;
                float l0 = i0 == 0 ? s.Ds4CarryL : pull[(i0 - 1) * 2];
                float r0 = i0 == 0 ? s.Ds4CarryR : pull[(i0 - 1) * 2 + 1];
                float l1 = pull[i0 * 2];
                float r1 = pull[i0 * 2 + 1];
                float l = (float)(l0 * (1 - t) + l1 * t);
                float r = (float)(r0 * (1 - t) + r1 * t);
                s.Ds4Pending[s.Ds4PendingCount++] = (short)Math.Clamp((int)(l * 32767f), short.MinValue, short.MaxValue);
                s.Ds4Pending[s.Ds4PendingCount++] = (short)Math.Clamp((int)(r * 32767f), short.MinValue, short.MaxValue);
                pos += Ds4ResampleStep;
            }
            s.Ds4ResamplePhase = Math.Max(0, pos - inFrames);
            s.Ds4CarryL = pull[(inFrames - 1) * 2];
            s.Ds4CarryR = pull[(inFrames - 1) * 2 + 1];

            // Encode every complete 256-sample block (128 per channel = one
            // 4 ms SBC frame).
            if (s.Ds4FreeFrames == null)
            {
                s.Ds4FreeFrames = new System.Collections.Generic.Stack<byte[]>(Ds4FrameQueueCap);
                for (int i = 0; i < Ds4FrameQueueCap; i++) s.Ds4FreeFrames.Push(new byte[Ds4SbcEncoder.FrameBytes]);
            }
            int consumed = 0;
            while (s.Ds4PendingCount - consumed >= Ds4SbcEncoder.PcmSamplesPerFrame)
            {
                // A full queue drops its oldest frame to bound latency, and
                // its array takes the new frame.
                byte[] frame = s.Ds4Frames.Count >= Ds4FrameQueueCap ? s.Ds4Frames.Dequeue()
                    : s.Ds4FreeFrames.Count > 0 ? s.Ds4FreeFrames.Pop()
                    : new byte[Ds4SbcEncoder.FrameBytes];
                Array.Clear(frame);
                s.Ds4Sbc.Encode(
                    s.Ds4Pending.AsSpan(consumed, Ds4SbcEncoder.PcmSamplesPerFrame), frame);
                consumed += Ds4SbcEncoder.PcmSamplesPerFrame;
                s.Ds4Frames.Enqueue(frame);
            }
            if (consumed > 0)
            {
                Array.Copy(s.Ds4Pending, consumed, s.Ds4Pending, 0, s.Ds4PendingCount - consumed);
                s.Ds4PendingCount -= consumed;
            }

            // Reference cadence (DS4AudioStreamer HidAudioRouterWorker._worker,
            // corroborated by ds4mac §12.6-12.7): wake at ≥ 4 buffered frames,
            // then drain while ≥ 2 remain — 4-frame 0x17 preferred, 2-frame
            // 0x14 fallback. Post-stall bursts are the reference's proven
            // recovery; the DS4 codec resynchronizes via the frame counter.
            // (The DS5's one-report-per-tick contract is a DS5 finding and
            // deliberately NOT projected here.)
            if (s.Ds4Frames.Count < Ds4MinBufferedFrames) return;
            while (s.Ds4Frames.Count >= 2)
            {
                int frames = s.Ds4Frames.Count >= Ds4FramesPerReport ? Ds4FramesPerReport : 2;
                int size = frames == Ds4FramesPerReport ? Ds4BtReportSize : Ds4SmallReportSize;
                var report = frames == Ds4FramesPerReport
                    ? (s.Ds4Report4 ??= new byte[Ds4BtReportSize])
                    : (s.Ds4Report2 ??= new byte[Ds4SmallReportSize]);
                Array.Clear(report);
                // Byte 2 is 0xA0, or 0xA1 while the headset microphone is
                // armed. 0xA2 stopped a genuine CUH-ZCT2's input after a few
                // reports in the hbashton fork's hardware sweeps (#528).
                Ds4BtAudio.WriteStreamHeader(report, frames == Ds4FramesPerReport,
                    s.Ds4FrameCounter, mode, target);
                int o2 = 6;
                for (int i = 0; i < frames; i++)
                {
                    var f = s.Ds4Frames.Dequeue();
                    Array.Copy(f, 0, report, o2, f.Length);
                    o2 += f.Length;
                    s.Ds4FreeFrames.Push(f);
                }
                s.Ds4FrameCounter += (ushort)frames;
                uint crc = Crc32(report, size - 4);
                report[size - 4] = (byte)crc;
                report[size - 3] = (byte)(crc >> 8);
                report[size - 2] = (byte)(crc >> 16);
                report[size - 1] = (byte)(crc >> 24);

                bool hardFail = true;   // no pool == hard failure
                bool sent = s.Tx != null && s.Tx.TrySend(s.BtHandle, report, out hardFail);
                if (!sent)
                {
                    if (hardFail) s.TransportFailed = true;
                    break;   // pool saturated: leave frames queued for next tick
                }
            }
        }

        /// <summary>Single synchronous overlapped write for one-shot control
        /// reports (the streaming pool's buffers are sized for audio reports
        /// and must not pad a short control report).</summary>
        private static bool WriteOneShot(IntPtr h, byte[] report)
        {
            var pin = System.Runtime.InteropServices.GCHandle.Alloc(report, System.Runtime.InteropServices.GCHandleType.Pinned);
            IntPtr ev = NativeMethods.CreateEventW(IntPtr.Zero, true, false, null);
            IntPtr ol = System.Runtime.InteropServices.Marshal.AllocHGlobal(32);
            bool leak = false;
            try
            {
                for (int i = 0; i < 32; i += 8) System.Runtime.InteropServices.Marshal.WriteInt64(ol, i, 0);
                System.Runtime.InteropServices.Marshal.WriteIntPtr(ol, 24, ev); // OVERLAPPED.hEvent (x64)
                bool ok = NativeMethods.WriteFileRaw(h, pin.AddrOfPinnedObject(), (uint)report.Length, IntPtr.Zero, ol);
                if (!ok && System.Runtime.InteropServices.Marshal.GetLastWin32Error() == 997 /* ERROR_IO_PENDING */)
                {
                    ok = NativeMethods.WaitForSingleObject(ev, 1000) == 0;
                    if (!ok)
                    {
                        // CancelIo only requests cancellation: the kernel keeps
                        // referencing the pinned buffer and native OVERLAPPED until
                        // the canceled completion fires, so drain on the event and,
                        // when even that times out, leak the trio (bounded,
                        // pathological-path-only) instead of freeing memory the
                        // completion will write into. Same discipline as
                        // BtWritePool.Dispose.
                        NativeMethods.CancelIo(h);
                        leak = NativeMethods.WaitForSingleObject(ev, 200) != 0;
                    }
                }
                return ok;
            }
            finally
            {
                if (!leak)
                {
                    System.Runtime.InteropServices.Marshal.FreeHGlobal(ol);
                    NativeMethods.CloseHandle(ev);
                    pin.Free();
                }
            }
        }

        /// <summary>48 kHz stereo, 10 ms frames, hard CBR at 160 kbps so
        /// every frame is exactly <see cref="Ds5OpusBytes"/> bytes — the
        /// firmware expects the frame to fill the 0x13 packet slot.</summary>
        private static IOpusEncoder CreateDs5OpusEncoder()
        {
            var enc = OpusCodecFactory.CreateEncoder(Rate, 2, OpusApplication.OPUS_APPLICATION_AUDIO);
            enc.Bitrate = Ds5OpusBytes * 8 * 100;
            enc.UseVBR = false;
            return enc;
        }

        /// <summary>Reflected CRC32 over the first <paramref name="length"/> bytes,
        /// pre-seeded with the 0xA2 BT output-report prefix: the firmware checks
        /// CRC32({0xA2} + report bytes), like every Sony BT output report. The init
        /// constant is the CRC state after hashing 0xA2 — the reference's
        /// `crc = ~0xEADA2D49; // 0xA2 seed` (audioPassthrough.cpp).</summary>
        private static uint Crc32(byte[] data, int length)
        {
            uint crc = 0x1525D2B6; // == ~0xEADA2D49
            for (int i = 0; i < length; i++)
            {
                crc ^= data[i];
                for (int b = 0; b < 8; b++)
                    crc = (crc >> 1) ^ (0xEDB88320u & (uint)(-(crc & 1)));
            }
            return ~crc;
        }

        // ─────────────────────────────────────────────
        //  Native interop
        // ─────────────────────────────────────────────

        private static class NativeMethods
        {
            // ── IPolicyConfig (undocumented mmsys policy store; the same
            //    interface SoundSwitch / AudioEndPointLibrary use). Only
            //    SetEndpointVisibility is called; the earlier methods are
            //    slot placeholders — vtable ORDER is the contract
            //    (AudioEndPointLibrary PolicyConfig.h, IPolicyConfig
            //    {f8679f50-850a-41cf-9c72-430f290290c8}). ──
            [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"),
             InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IPolicyConfig
            {
                int GetMixFormat(IntPtr a, IntPtr b);
                int GetDeviceFormat(IntPtr a, int b, IntPtr c);
                int ResetDeviceFormat(IntPtr a);
                int SetDeviceFormat(IntPtr a, IntPtr b, IntPtr c);
                int GetProcessingPeriod(IntPtr a, int b, IntPtr c, IntPtr d);
                int SetProcessingPeriod(IntPtr a, IntPtr b);
                int GetShareMode(IntPtr a, IntPtr b);
                int SetShareMode(IntPtr a, IntPtr b);
                int GetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
                int SetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
                int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
                int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int visible);
            }

            [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
            private class PolicyConfigClient { }

            /// <summary>Re-enables an endpoint disabled in Windows sound
            /// settings. Returns true when the policy store accepted it.</summary>
            public static bool TryEnableEndpoint(string endpointId)
            {
                if (AudioEndpointAccess.Refuses) return false;
                try
                {
                    var pc = (IPolicyConfig)new PolicyConfigClient();
                    try { return pc.SetEndpointVisibility(endpointId, 1) >= 0; }
                    finally { Marshal.ReleaseComObject(pc); }
                }
                catch { return false; }
            }

            /// <summary>Restores the default render endpoint for all three
            /// roles (Console / Multimedia / Communications).</summary>
            public static bool TrySetDefaultEndpoint(string endpointId)
            {
                if (AudioEndpointAccess.Refuses) return false;
                try
                {
                    var pc = (IPolicyConfig)new PolicyConfigClient();
                    try
                    {
                        bool ok = true;
                        for (int role = 0; role <= 2; role++)
                            ok &= pc.SetDefaultEndpoint(endpointId, role) >= 0;
                        return ok;
                    }
                    finally { Marshal.ReleaseComObject(pc); }
                }
                catch { return false; }
            }

            [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint ms);
            [DllImport("winmm.dll")] public static extern uint timeEndPeriod(uint ms);
            [DllImport("kernel32.dll", SetLastError = true)] public static extern bool ResetEvent(IntPtr h);
            [DllImport("kernel32.dll", SetLastError = true)] public static extern bool SetEvent(IntPtr h);
            [DllImport("kernel32.dll", SetLastError = true)] public static extern bool CancelIo(IntPtr h);
            [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "WriteFile")]
            public static extern bool WriteFileRaw(IntPtr h, IntPtr buf, uint n, IntPtr written, IntPtr overlapped);

            // High-resolution waitable timer — true sub-ms waits regardless
            // of the scheduler quantum (timeBeginPeriod is ignored under
            // Win11 power throttling for background processes). Same primitive
            // the reference haptic timer threads use.
            private const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x2;
            // TIMER_MODIFY_STATE | SYNCHRONIZE — TIMER_ALL_ACCESS gets
            // rejected together with the high-resolution flag on some builds
            // (the field telemetry showed the fallback Sleep quantum, meaning
            // creation was failing).
            private const uint TIMER_ACCESS = 0x0002 | 0x00100000;
            [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            private static extern IntPtr CreateWaitableTimerExW(IntPtr attrs, string name, uint flags, uint access);
            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool SetWaitableTimer(IntPtr h, ref long dueTime, int period, IntPtr cb, IntPtr arg, bool resume);

            /// <summary>A high-resolution timer, or IntPtr.Zero if unavailable
            /// (caller falls back to Thread.Sleep).</summary>
            public static IntPtr CreateHighResTimer()
            {
                IntPtr t = CreateWaitableTimerExW(IntPtr.Zero, null, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ACCESS);
                if (t == IntPtr.Zero) // pre-1803 or flag rejected: plain timer beats the Sleep quantum
                    t = CreateWaitableTimerExW(IntPtr.Zero, null, 0, TIMER_ACCESS);
                return t;
            }

            /// <summary>Wait <paramref name="ms"/> with sub-ms accuracy.</summary>
            public static void HighResWait(IntPtr timer, double ms)
            {
                long due = -(long)(ms * 10000.0); // negative = relative, 100 ns units
                if (SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
                    WaitForSingleObject(timer, 100);
            }
            [DllImport("kernel32.dll", SetLastError = true)] public static extern bool CloseHandle(IntPtr h);
            // Unblocks a reader parked in a synchronous ReadFile without
            // invalidating the handle, so the thread that opened it stays
            // the only thread that closes it (see StopUsbJack).
            [DllImport("kernel32.dll", SetLastError = true)] public static extern bool CancelIoEx(IntPtr h, IntPtr overlapped);
            [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            public static extern IntPtr CreateEventW(IntPtr attrs, bool manualReset, bool initial, string name);

            [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            private static extern IntPtr CreateFileW(string path, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr template);

            [DllImport("kernel32.dll")]
            public static extern uint WaitForSingleObject(IntPtr h, uint ms);

            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool ReadFile(IntPtr h, byte[] buf, int n, out int read, IntPtr overlapped);

            /// <summary>Blocking read on a synchronous HID handle.
            /// CancelIoEx interrupts a pending read without closing the handle.</summary>
            public static bool ReadFileSync(IntPtr h, byte[] buf, int n, out int read)
                => ReadFileSync(h, buf, n, out read, out _);

            /// <summary>One synchronous read, and the error Windows gave
            /// when it failed (0 when it did not).</summary>
            public static bool ReadFileSync(IntPtr h, byte[] buf, int n, out int read, out int error)
            {
                read = 0;
                error = 0;
                if (h == IntPtr.Zero) { error = ErrorInvalidHandle; return false; }
                try
                {
                    if (ReadFile(h, buf, n, out read, IntPtr.Zero)) return true;
                    error = Marshal.GetLastPInvokeError();
                    return false;
                }
                catch { return false; }
            }

            internal const int ErrorFileNotFound = 2, ErrorInvalidHandle = 6, ErrorOperationAborted = 995, ErrorDeviceNotConnected = 1167;

            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool WriteFile(IntPtr h, byte[] buf, int n, out int written, IntPtr overlapped);

            /// <summary>One synchronous write on the mic reader's handle,
            /// best effort: the stop path must never throw.</summary>
            public static void WriteFileSyncBestEffort(IntPtr h, byte[] buf, int n)
            {
                try { WriteFile(h, buf, n, out _, IntPtr.Zero); } catch { }
            }

            /// <summary>OpenHid without FILE_FLAG_OVERLAPPED, for the
            /// blocking-read mic loop.</summary>
            public static IntPtr OpenHidSync(string path)
            {
                // The test host opens no device (DirectDeviceAccess): the
                // answer of a failed open.
                if (DirectDeviceAccess.Refuses(path)) return new IntPtr(-1);
                return CreateFileW(path,
                    0x40000000u | 0x80000000u,
                    0x1u | 0x2u,
                    IntPtr.Zero, 3u, 0u, IntPtr.Zero);
            }

            public static IntPtr OpenHid(string path)
            {
                if (DirectDeviceAccess.Refuses(path)) return new IntPtr(-1);
                return CreateFileW(path,
                    0x40000000u | 0x80000000u,        // GENERIC_WRITE | GENERIC_READ
                    0x1u | 0x2u,                      // share read/write
                    IntPtr.Zero, 3u /*OPEN_EXISTING*/, 0x40000000u /*FILE_FLAG_OVERLAPPED*/, IntPtr.Zero);
            }

            // ── Container ID from a HID device interface path (duaLib port) ──

            [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
            private static extern int CM_Get_Device_Interface_PropertyW(
                string pszDeviceInterface, ref DEVPROPKEY propertyKey,
                out uint propertyType, byte[] propertyBuffer, ref uint propertyBufferSize, uint flags);

            [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
            private static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

            [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
            private static extern int CM_Get_DevNode_PropertyW(
                uint devInst, ref DEVPROPKEY propertyKey,
                out uint propertyType, byte[] propertyBuffer, ref uint propertyBufferSize, uint flags);

            [StructLayout(LayoutKind.Sequential)]
            private struct DEVPROPKEY { public Guid fmtid; public uint pid; }

            public static Guid GetContainerIdForDevicePath(string interfacePath)
            {
                try
                {
                    // DEVPKEY_Device_InstanceId = {78C34FC8-104A-4ACA-9EA4-524D52996E57}, 256
                    var keyInstanceId = new DEVPROPKEY
                    { fmtid = new Guid("78C34FC8-104A-4ACA-9EA4-524D52996E57"), pid = 256 };
                    var buf = new byte[1024];
                    uint size = (uint)buf.Length;
                    if (CM_Get_Device_Interface_PropertyW(interfacePath, ref keyInstanceId,
                            out _, buf, ref size, 0) != 0)
                        return Guid.Empty;
                    string instanceId = System.Text.Encoding.Unicode.GetString(buf, 0, (int)size).TrimEnd('\0');
                    if (CM_Locate_DevNodeW(out uint devInst, instanceId, 0) != 0)
                        return Guid.Empty;

                    // Walk up to the device container root if needed — the
                    // ContainerId property exists on every node of the
                    // container, so the direct node suffices.
                    // DEVPKEY_Device_ContainerId = {8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C}, 2
                    var keyContainer = new DEVPROPKEY
                    { fmtid = new Guid("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"), pid = 2 };
                    var guidBuf = new byte[16];
                    uint gSize = 16;
                    if (CM_Get_DevNode_PropertyW(devInst, ref keyContainer,
                            out _, guidBuf, ref gSize, 0) != 0 || gSize != 16)
                        return Guid.Empty;
                    return new Guid(guidBuf);
                }
                catch
                {
                    return Guid.Empty;
                }
            }
        }
    }
}
