using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using HIDMaestro;
using PadForge.Engine.Common;

namespace PadForge.Common.Input
{
    /// <summary>
    /// Where a Keyboard + Mouse slot's virtual HID keyboard or mouse sends its
    /// reports: a HIDMaestro controller in the app, a recorder in the tests.
    /// </summary>
    internal interface IKbmHidSink : IDisposable
    {
        void SubmitKeyboard(HMKeyModifiers modifiers, HMKey[] keys);
        void SubmitConsumer(ushort[] usages);
        void SubmitMouse(in HMMouseState state);

        /// <summary>The LEDs Windows last set, or null before it set
        /// any.</summary>
        HMKeyboardLeds? KeyboardLeds { get; }

        /// <summary>Raised on the SDK's output thread when Windows sets the
        /// LEDs.</summary>
        event Action<HMKeyboardLeds> KeyboardLedsChanged;
    }

    /// <summary>The app's sink: one HIDMaestro keyboard or mouse controller
    /// (HIDMaestro 1.12.0, HMController.SubmitKeyboard, SubmitConsumer and
    /// SubmitMouse).</summary>
    internal sealed class HMControllerSink : IKbmHidSink
    {
        private readonly HMController _controller;

        public HMControllerSink(HMController controller)
        {
            _controller = controller ?? throw new ArgumentNullException(nameof(controller));
            _controller.KeyboardLedsChanged += OnLeds;
        }

        public void SubmitKeyboard(HMKeyModifiers modifiers, HMKey[] keys) => _controller.SubmitKeyboard(modifiers, keys);
        public void SubmitConsumer(ushort[] usages) => _controller.SubmitConsumer(usages);
        public void SubmitMouse(in HMMouseState state) => _controller.SubmitMouse(in state);
        public HMKeyboardLeds? KeyboardLeds => _controller.KeyboardLeds;
        public event Action<HMKeyboardLeds> KeyboardLedsChanged;

        private void OnLeds(HMController c, HMKeyboardLeds leds) => KeyboardLedsChanged?.Invoke(leds);

        public void Dispose()
        {
            _controller.KeyboardLedsChanged -= OnLeds;
            // HMController.Dispose lets go of every key and button the device
            // holds before the device goes, as unplugging it would.
            _controller.Dispose();
        }
    }

    /// <summary>One device that is both the slot's keyboard and its mouse,
    /// such as a keyboard with a TrackPoint. Each half holds a reference, and
    /// the device goes when the second lets go. HMController is thread-safe,
    /// so the two senders share it as they are.</summary>
    internal sealed class SharedKbmHidSink : IKbmHidSink
    {
        private readonly IKbmHidSink _inner;
        private int _users;

        public SharedKbmHidSink(IKbmHidSink inner, int users)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _users = users;
        }

        public void SubmitKeyboard(HMKeyModifiers modifiers, HMKey[] keys) => _inner.SubmitKeyboard(modifiers, keys);
        public void SubmitConsumer(ushort[] usages) => _inner.SubmitConsumer(usages);
        public void SubmitMouse(in HMMouseState state) => _inner.SubmitMouse(in state);
        public HMKeyboardLeds? KeyboardLeds => _inner.KeyboardLeds;

        public event Action<HMKeyboardLeds> KeyboardLedsChanged
        {
            add => _inner.KeyboardLedsChanged += value;
            remove => _inner.KeyboardLedsChanged -= value;
        }

        public void Dispose()
        {
            if (Interlocked.Decrement(ref _users) == 0) _inner.Dispose();
        }
    }

    /// <summary>
    /// A virtual HID keyboard a Keyboard + Mouse slot types through, in place
    /// of SendInput (HIDMaestro 1.12.0, HIDMaestro#67).
    ///
    /// <para>The poll thread hands it the slot's keys and never waits.
    /// HIDMaestro holds each keyboard report until the driver says HID class
    /// took the one before, and spaces reports a millisecond apart
    /// (HMController.AwaitPreviousDelivery), so a submit can block for up to
    /// 200 ms while Windows is not reading the device. A thread of its own
    /// sends, in order, every state the slot's keys passed through, so a tap
    /// shorter than a report interval still presses and releases. The same
    /// split as the SendInput mouse lane, whose hook-chain cost runs on the
    /// injector thread.</para>
    ///
    /// <para>Each key is resolved once, when it goes down
    /// (<see cref="KbmHidKeyMap.Resolve(int)"/>), and released as that same
    /// usage, so a layout switch while a key is held cannot strand it. A key
    /// the device's report cannot carry (<see cref="KbmDeviceCaps"/>) is not
    /// pressed. Past the slots of a key array, a key waits until one frees:
    /// HIDMaestro answers too many keys with ErrorRollOver in every slot, as
    /// a boot keyboard does, and Windows then changes nothing, so holding the
    /// newest key back is what Windows would show anyway, and the hooks get an
    /// exact account of every key the device reports.</para>
    /// </summary>
    internal sealed class KbmHidKeyboard : IDisposable
    {
        private readonly IKbmHidSink _sink;
        private readonly KbmDeviceCaps _caps;
        private readonly Func<int, KbmHidKeyMap.HidKey> _resolve;
        private readonly Thread _thread;
        private readonly AutoResetEvent _wake = new(false);
        private readonly ConcurrentQueue<Frame> _queue = new();
        private volatile bool _stop;
        private int _disposed;

        // Poll-thread state: the usage each key index pressed, and the
        // usages in the order they went down, each with how many keys hold it.
        private readonly KbmHidKeyMap.HidKey[] _pressedAs = new KbmHidKeyMap.HidKey[256];
        // Each key index's cause while it is down.
        private readonly OutputCause[] _causeAs = new OutputCause[256];
        private ulong _k0, _k1, _k2, _k3;
        // The held keys proven own, and the cause of the others, as the
        // last Submit gave them. HeldAllOwn while every held key is own.
        private ulong _o0, _o1, _o2, _o3;
        private int _otherRaw = HeldAllOwn;
        private const int HeldAllOwn = int.MinValue;
        private readonly List<int> _wantOrder = new();
        private readonly Dictionary<int, int> _wantCount = new();
        private Entry[] _lastKeyboard = Array.Empty<Entry>();
        private Entry[] _lastConsumer = Array.Empty<Entry>();

        // Sender-thread state: what the device was last told it holds, each
        // usage with the key index its press was recorded under for the hooks.
        private readonly Dictionary<int, Entry> _sent = new();

        private readonly object _ledLock = new();
        private HMKeyboardLeds? _leds;
        private bool _ledsFromEvent;

        /// <summary>Frames waiting past this many collapse into the newest
        /// state: Windows has stopped reading the device, and replaying a long
        /// backlog later would type into whatever has the focus by then.</summary>
        internal const int MaxQueuedFrames = 128;

        /// <summary>A usage as page &lt;&lt; 16 | usage, and the lowest key
        /// index holding it.</summary>
        private readonly struct Entry
        {
            public readonly int Key;
            public readonly int Index;
            public readonly OutputCause Cause;
            public Entry(int key, int index, OutputCause cause) { Key = key; Index = index; Cause = cause; }
        }

        /// <summary>The whole keyboard or consumer state of one report.</summary>
        private sealed class Frame
        {
            public bool Consumer;
            public Entry[] Entries;
        }

        public string ProfileId { get; }

        /// <summary>The LEDs Windows last set on the keyboard, or null before
        /// it set any.</summary>
        public HMKeyboardLeds? Leds { get { lock (_ledLock) return _leds; } }

        public KbmHidKeyboard(IKbmHidSink sink, KbmDeviceCaps caps, string profileId, int padIndex,
            Func<int, KbmHidKeyMap.HidKey> resolve = null)
        {
            _sink = sink ?? throw new ArgumentNullException(nameof(sink));
            _caps = caps ?? new KbmDeviceCaps();
            _resolve = resolve ?? KbmHidKeyMap.Resolve;
            ProfileId = profileId ?? string.Empty;
            // Attach, then read: Windows sends a new keyboard its LED state
            // while CreateController runs, so the state can land before any
            // handler is attached, and one of the two has it
            // (HMController.KeyboardLeds). An event that lands between the two
            // is newer than the read and keeps its value.
            _sink.KeyboardLedsChanged += OnLeds;
            var current = _sink.KeyboardLeds;
            lock (_ledLock)
                if (!_ledsFromEvent) _leds = current;
            _thread = new Thread(SendLoop)
            {
                IsBackground = true,
                Name = $"PadForge KBM keyboard pad {padIndex + 1}",
            };
            _thread.Start();
        }

        private void OnLeds(HMKeyboardLeds leds)
        {
            lock (_ledLock)
            {
                _leds = leds;
                _ledsFromEvent = true;
            }
        }

        private static int KeyOf(KbmHidKeyMap.HidKey k) => (k.Page << 16) | k.Usage;
        private static ushort PageOf(int key) => (ushort)(key >> 16);
        private static ushort UsageOf(int key) => (ushort)key;
        private static int ScanKeyOf(int key) => KbmHidKeyMap.ScanKeyOf(new KbmHidKeyMap.HidKey(PageOf(key), UsageOf(key)));

        /// <summary>Poll thread: the slot's keys after SOCD, as the
        /// KbmRawState words carry them.</summary>
        public void Submit(ulong k0, ulong k1, ulong k2, ulong k3, KbmCause cause)
        {
            // A held key's cause can change while it stays down: a key the
            // person holds loses its proof once a program feeds it too
            // (InputManager.OutputCauses), and the frame has to say so for
            // the gate to hold it back.
            ulong o0 = k0 & cause.OwnKeys0, o1 = k1 & cause.OwnKeys1, o2 = k2 & cause.OwnKeys2, o3 = k3 & cause.OwnKeys3;
            int other = o0 == k0 && o1 == k1 && o2 == k2 && o3 == k3 ? HeldAllOwn : cause.Other.Raw;
            bool recause = o0 != _o0 || o1 != _o1 || o2 != _o2 || o3 != _o3 || other != _otherRaw;
            if (!recause && k0 == _k0 && k1 == _k1 && k2 == _k2 && k3 == _k3) return;
            _o0 = o0; _o1 = o1; _o2 = o2; _o3 = o3; _otherRaw = other;
            bool changed = Apply(ref _k0, k0, 0, cause);
            changed |= Apply(ref _k1, k1, 64, cause);
            changed |= Apply(ref _k2, k2, 128, cause);
            changed |= Apply(ref _k3, k3, 192, cause);
            if (recause) changed |= Recause(cause);
            if (changed) Publish();
        }

        /// <summary>Gives each held key the cause it has now. True when
        /// one the device can send changed.</summary>
        private bool Recause(KbmCause cause)
        {
            bool any = false;
            for (int index = 0; index < 256; index++)
            {
                if (_pressedAs[index].IsNone) continue;
                var now = cause.Key(index);
                if (now.Raw == _causeAs[index].Raw) continue;
                _causeAs[index] = now;
                any = true;
            }
            return any;
        }

        /// <summary>Poll thread: lets go of every key.</summary>
        public void ReleaseAll() => Submit(0, 0, 0, 0, KbmCause.AllOwn);

        /// <summary>Records the keys that went down or up in one word, each
        /// press with its cause. True when a usage the device can send was
        /// pressed or released.</summary>
        private bool Apply(ref ulong held, ulong now, int baseIndex, KbmCause cause)
        {
            ulong changed = held ^ now;
            held = now;
            if (changed == 0) return false;
            bool any = false;
            for (int bit = 0; bit < 64; bit++)
            {
                ulong mask = 1UL << bit;
                if ((changed & mask) == 0) continue;
                int index = baseIndex + bit;
                if ((now & mask) == 0)
                {
                    var was = _pressedAs[index];
                    _pressedAs[index] = KbmHidKeyMap.None;
                    if (was.IsNone) continue;
                    int key = KeyOf(was);
                    if (_wantCount.TryGetValue(key, out int n) && n > 1) _wantCount[key] = n - 1;
                    else
                    {
                        _wantCount.Remove(key);
                        _wantOrder.Remove(key);
                    }
                    any = true;
                }
                else
                {
                    var usage = _resolve(index);
                    bool sendable = usage.IsKeyboard ? usage.Usage <= 0xFF && _caps.CanSendKey((byte)usage.Usage)
                        : usage.IsConsumer && _caps.CanSendConsumer(usage.Usage);
                    if (!sendable) continue;
                    _pressedAs[index] = usage;
                    _causeAs[index] = cause.Key(index);
                    int key = KeyOf(usage);
                    if (_wantCount.TryGetValue(key, out int n)) _wantCount[key] = n + 1;
                    else
                    {
                        _wantCount[key] = 1;
                        _wantOrder.Add(key);
                    }
                    any = true;
                }
            }
            return any;
        }

        /// <summary>The lowest key index that holds <paramref name="key"/>,
        /// which the hooks see the key under.</summary>
        private int HoldingIndex(int key)
        {
            for (int i = 0; i < 256; i++)
                if (!_pressedAs[i].IsNone && KeyOf(_pressedAs[i]) == key) return i;
            return -1;
        }

        /// <summary>The cause of <paramref name="key"/>: own only when every
        /// key index that holds it is.</summary>
        private OutputCause CauseOf(int key)
        {
            var cause = OutputCause.Own;
            for (int i = 0; i < 256; i++)
                if (!_pressedAs[i].IsNone && KeyOf(_pressedAs[i]) == key) cause = cause.And(_causeAs[i]);
            return cause;
        }

        private void Publish()
        {
            var keyboard = new List<Entry>(8);
            var consumer = new List<Entry>(2);
            int keySlots = 0, consumerSlots = 0;
            foreach (int key in _wantOrder)
            {
                ushort usage = UsageOf(key);
                if (PageOf(key) == 0x07)
                {
                    if (!_caps.IsKeyBit((byte)usage))
                    {
                        if (keySlots >= _caps.KeyArraySlots) continue;
                        keySlots++;
                    }
                    keyboard.Add(new Entry(key, HoldingIndex(key), CauseOf(key)));
                }
                else
                {
                    if (!_caps.IsConsumerBit(usage))
                    {
                        if (consumerSlots >= _caps.ConsumerArraySlots) continue;
                        consumerSlots++;
                    }
                    consumer.Add(new Entry(key, HoldingIndex(key), CauseOf(key)));
                }
            }

            bool queued = false;
            if (!SameUsages(keyboard, _lastKeyboard))
            {
                _lastKeyboard = keyboard.ToArray();
                Enqueue(new Frame { Consumer = false, Entries = _lastKeyboard });
                queued = true;
            }
            if (!SameUsages(consumer, _lastConsumer))
            {
                _lastConsumer = consumer.ToArray();
                Enqueue(new Frame { Consumer = true, Entries = _lastConsumer });
                queued = true;
            }
            if (queued) _wake.Set();
        }

        /// <summary>Whether two states hold the same usages, each with the
        /// same cause. A cause that changed is a new frame: the sender's
        /// gate reads it, and the device's report stays as it is unless the
        /// gate then holds the key back (Holds).</summary>
        private static bool SameUsages(List<Entry> a, Entry[] b)
        {
            if (a.Count != b.Length) return false;
            foreach (var x in a)
            {
                bool found = false;
                foreach (var y in b) if (y.Key == x.Key) { found = y.Cause.Raw == x.Cause.Raw; break; }
                if (!found) return false;
            }
            return true;
        }

        /// <summary>Poll thread. Each frame carries a whole report, so a
        /// backlog collapses to the newest keyboard frame and the newest
        /// consumer frame without losing where the keys end up.</summary>
        private void Enqueue(Frame f)
        {
            if (_queue.Count >= MaxQueuedFrames)
            {
                Frame keyboard = null, consumer = null;
                while (_queue.TryDequeue(out var old))
                {
                    if (old.Consumer) consumer = old;
                    else keyboard = old;
                }
                if (f.Consumer) consumer = null;
                else keyboard = null;
                if (keyboard != null) _queue.Enqueue(keyboard);
                if (consumer != null) _queue.Enqueue(consumer);
            }
            _queue.Enqueue(f);
        }

        private void SendLoop()
        {
            try { SendFrames(); }
            catch (ObjectDisposedException) { /* disposed while it waited */ }
            catch (Exception ex)
            {
                PadForge.Engine.SdlDiagLog.WriteLine($"KBMHID keyboard {ProfileId} sender stopped: {ex.GetType().Name}: {ex.Message}");
            }
        }

        private void SendFrames()
        {
            while (!_stop)
            {
                // A key a program fed is checked against the window in front
                // often while it is held, so it is let go before Windows
                // repeats it into a window with rights.
                _wake.WaitOne(SentAny && (Marked(_wantKeyboard) || Marked(_wantConsumer)) ? GateCheckMs : 250);
                while (!_stop && _queue.TryDequeue(out var f))
                {
                    if (f.Consumer) _wantConsumer = f;
                    else _wantKeyboard = f;
                    Send(Allowed(f));
                }
                if (!_stop) Reconcile();
            }
        }

        /// <summary>How often a held key is checked against the window in
        /// front while a program drives PadForge, in milliseconds. Windows
        /// starts repeating a held key after 250 at the shortest.</summary>
        internal const int GateCheckMs = 50;

        // Sender-thread state: the last whole state of each kind the slot
        // asked for, which the device takes again once the gate opens.
        private Frame _wantKeyboard, _wantConsumer;

        private bool SentAny
        {
            get { lock (_sent) return _sent.Count > 0; }
        }

        private static Frame Nothing(bool consumer) => new Frame { Consumer = consumer, Entries = Array.Empty<Entry>() };

        /// <summary>Whether a frame holds a key not proven the person's
        /// own.</summary>
        private static bool Marked(Frame f)
        {
            if (f == null) return false;
            foreach (var e in f.Entries) if (!e.Cause.IsOwn) return true;
            return false;
        }

        /// <summary>Sender thread: the frame as the gate lets the device hold
        /// it, without the keys not proven the person's own while the window
        /// in front runs with rights.</summary>
        private static Frame Allowed(Frame f)
        {
            if (!Marked(f) || !ProgramInputGate.HoldsKeys()) return f;
            var kept = new List<Entry>(f.Entries.Length);
            OutputCause held = OutputCause.Own;
            foreach (var e in f.Entries)
            {
                if (e.Cause.IsOwn) kept.Add(e);
                else held = held.And(e.Cause);
            }
            ProgramInputGate.NoteHeld(held);
            return new Frame { Consumer = f.Consumer, Entries = kept.ToArray() };
        }

        /// <summary>Sender thread: while the gate holds keys back the device
        /// holds none of them, and once it opens the device holds what the
        /// slot asks for again.</summary>
        private void Reconcile()
        {
            Send(Allowed(_wantKeyboard ?? Nothing(false)));
            Send(Allowed(_wantConsumer ?? Nothing(true)));
        }

        /// <summary>Sender thread: one report, when it differs from what
        /// the device holds of its kind.</summary>
        private void Send(Frame f)
        {
            if (Holds(f)) return;
            // The hooks learn each press and release before the report
            // that carries it can reach them.
            var noted = NoteChanges(f);
            try
            {
                if (f.Consumer)
                {
                    var usages = new ushort[f.Entries.Length];
                    for (int i = 0; i < usages.Length; i++) usages[i] = UsageOf(f.Entries[i].Key);
                    _sink.SubmitConsumer(usages);
                }
                else
                {
                    byte modifiers = 0;
                    var keys = new List<HMKey>(f.Entries.Length);
                    foreach (var e in f.Entries)
                    {
                        ushort u = UsageOf(e.Key);
                        if (u >= 0xE0 && u <= 0xE7) modifiers |= (byte)(1 << (u - 0xE0));
                        else keys.Add((HMKey)u);
                    }
                    _sink.SubmitKeyboard((HMKeyModifiers)modifiers, keys.ToArray());
                }
                _refusing = false;
            }
            catch (ObjectDisposedException) { _stop = true; }
            catch (Exception ex)
            {
                // The report never reached the device. The sender and the
                // hooks hold what they held, so the next check sends it
                // again and no press is counted that Windows never sees.
                UndoChanges(noted);
                if (!_refusing)
                    PadForge.Engine.SdlDiagLog.WriteLine($"KBMHID keyboard {ProfileId} submit failed: {ex.GetType().Name}: {ex.Message}");
                _refusing = true;
            }
        }

        // Sender-thread state: the last submit threw, so the next failure
        // in the row goes unlogged.
        private bool _refusing;

        /// <summary>Whether the device holds exactly the usages of
        /// <paramref name="f"/> for its kind already.</summary>
        private bool Holds(Frame f)
        {
            lock (_sent)
            {
                int held = 0;
                foreach (var kv in _sent)
                    if ((PageOf(kv.Key) == 0x0C) == f.Consumer) held++;
                if (held != f.Entries.Length) return false;
                foreach (var e in f.Entries)
                    if (!_sent.ContainsKey(e.Key)) return false;
                return true;
            }
        }

        /// <summary>What <see cref="NoteChanges"/> told the hooks: each
        /// usage let go with its entry and whether the hooks took the
        /// release, and each usage pressed.</summary>
        private readonly struct Noted
        {
            public readonly List<(Entry Entry, bool Taken)> Gone;
            public readonly List<Entry> Pressed;
            public Noted(List<(Entry, bool)> gone, List<Entry> pressed) { Gone = gone; Pressed = pressed; }
        }

        /// <summary>Sender thread: takes back what <see cref="NoteChanges"/>
        /// told the hooks and the sender, for a report that never reached
        /// the device.</summary>
        private void UndoChanges(Noted noted)
        {
            lock (_sent)
            {
                if (noted.Pressed != null)
                    foreach (var e in noted.Pressed)
                    {
                        OwnHidOutput.ForgetKeyDown(e.Index, ScanKeyOf(e.Key));
                        _sent.Remove(e.Key);
                    }
                if (noted.Gone != null)
                    foreach (var (e, taken) in noted.Gone)
                    {
                        if (taken) OwnHidOutput.ForgetKeyUp(e.Index, ScanKeyOf(e.Key));
                        _sent[e.Key] = e;
                    }
            }
        }

        /// <summary>Sender thread: tells the hooks which usages of the frame's
        /// kind go up and down against what the device last held.</summary>
        private Noted NoteChanges(Frame f)
        {
            lock (_sent)
            {
                List<(Entry, bool)> released = null;
                List<Entry> pressed = null;
                List<int> gone = null;
                foreach (var kv in _sent)
                {
                    if ((PageOf(kv.Key) == 0x0C) != f.Consumer) continue;
                    bool kept = false;
                    foreach (var e in f.Entries) if (e.Key == kv.Key) { kept = true; break; }
                    if (!kept) (gone ??= new()).Add(kv.Key);
                }
                if (gone != null)
                {
                    foreach (int key in gone)
                    {
                        var was = _sent[key];
                        bool taken = OwnHidOutput.NoteKeyUp(was.Index, ScanKeyOf(key));
                        (released ??= new()).Add((was, taken));
                        _sent.Remove(key);
                    }
                }
                foreach (var e in f.Entries)
                {
                    if (_sent.ContainsKey(e.Key)) continue;
                    OwnHidOutput.NoteKeyDown(e.Index, ScanKeyOf(e.Key));
                    (pressed ??= new()).Add(e);
                    _sent[e.Key] = e;
                }
                return new Noted(released, pressed);
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _stop = true;
            _wake.Set();
            bool stopped = _thread.Join(1000);
            _sink.KeyboardLedsChanged -= OnLeds;
            // Disposing the sink lets go of every key the device holds. The
            // hooks hear about those releases first, so they pass as
            // PadForge's. Frames still queued never reached the device and
            // have nothing to release.
            lock (_sent)
            {
                foreach (var kv in _sent) OwnHidOutput.NoteKeyUp(kv.Value.Index, ScanKeyOf(kv.Key));
                _sent.Clear();
            }
            try { _sink.Dispose(); } catch { /* best effort */ }
            // A sender still inside a submit wakes once more on its way out.
            if (stopped) _wake.Dispose();
        }
    }

    /// <summary>
    /// A virtual HID mouse a Keyboard + Mouse slot points through, the twin of
    /// <see cref="KbmHidKeyboard"/>. Movement and wheel turns add up between
    /// reports, so none is lost. Button changes queue in order, so a click
    /// shorter than a report interval still clicks.
    /// </summary>
    internal sealed class KbmHidMouse : IDisposable
    {
        private readonly IKbmHidSink _sink;
        private readonly KbmDeviceCaps _caps;
        private readonly Thread _thread;
        private readonly AutoResetEvent _wake = new(false);
        // Each queued change: the buttons, and above them the buttons not
        // proven the person's own.
        private readonly ConcurrentQueue<ushort> _buttonStates = new();
        private volatile bool _stop;
        private int _disposed;
        private int _armed;

        private int _dx, _dy, _wheel, _pan;
        // Movement and turns not proven the person's own, apart, with the
        // cause of the last one.
        private int _markedDx, _markedDy, _markedWheel, _markedPan, _markedCause;
        private ushort _lastButtons;    // poll thread
        private byte _sentButtons;      // sender thread, under _buttonLock
        private readonly object _buttonLock = new();

        /// <summary>Button changes waiting past this many collapse to the
        /// newest, for the reason <see cref="KbmHidKeyboard.MaxQueuedFrames"/>
        /// gives.</summary>
        internal const int MaxQueuedButtonStates = 128;

        public string ProfileId { get; }

        public KbmHidMouse(IKbmHidSink sink, KbmDeviceCaps caps, string profileId, int padIndex)
        {
            _sink = sink ?? throw new ArgumentNullException(nameof(sink));
            _caps = caps ?? new KbmDeviceCaps();
            ProfileId = profileId ?? string.Empty;
            _thread = new Thread(SendLoop)
            {
                IsBackground = true,
                Name = $"PadForge KBM mouse pad {padIndex + 1}",
            };
            _thread.Start();
        }

        /// <summary>The KbmRawState button bits (0 left, 1 right, 2 middle,
        /// 3 back, 4 forward) the device can send.</summary>
        private byte Sendable(byte buttons)
        {
            byte m = 0;
            for (int i = 0; i < KbmDeviceCaps.WindowsMouseButtons; i++)
                if ((buttons & (1 << i)) != 0 && _caps.CanSendMouseButton(i)) m |= (byte)(1 << i);
            return m;
        }

        /// <summary>Poll thread: the slot's mouse buttons.</summary>
        public void SetButtons(byte buttons, KbmCause cause)
        {
            buttons = Sendable(buttons);
            byte marked = 0;
            for (int i = 0; i < KbmDeviceCaps.WindowsMouseButtons; i++)
                if ((buttons & (1 << i)) != 0 && !cause.Button(i).IsOwn) marked |= (byte)(1 << i);
            if (marked != 0) Volatile.Write(ref _markedCause, cause.Other.Raw);
            ushort state = (ushort)(buttons | (marked << 8));
            if (state == _lastButtons) return;
            _lastButtons = state;
            if (_buttonStates.Count >= MaxQueuedButtonStates)
                while (_buttonStates.TryDequeue(out _)) { }
            _buttonStates.Enqueue(state);
            Signal();
        }

        /// <summary>Poll thread: relative movement in counts.</summary>
        public void AddMotion(int dx, int dy, OutputCause cause)
        {
            if (dx == 0 && dy == 0) return;
            if (cause.IsOwn)
            {
                Interlocked.Add(ref _dx, dx);
                Interlocked.Add(ref _dy, dy);
            }
            else
            {
                Volatile.Write(ref _markedCause, cause.Raw);
                Interlocked.Add(ref _markedDx, dx);
                Interlocked.Add(ref _markedDy, dy);
            }
            Signal();
        }

        /// <summary>Poll thread: wheel detents, positive away from the
        /// user.</summary>
        public void AddWheel(int detents, OutputCause cause)
        {
            if (detents == 0 || !_caps.HasWheel) return;
            if (cause.IsOwn) Interlocked.Add(ref _wheel, detents);
            else
            {
                Volatile.Write(ref _markedCause, cause.Raw);
                Interlocked.Add(ref _markedWheel, detents);
            }
            Signal();
        }

        /// <summary>Poll thread: tilt detents, positive to the right.</summary>
        public void AddPan(int detents, OutputCause cause)
        {
            if (detents == 0 || !_caps.HasPan) return;
            if (cause.IsOwn) Interlocked.Add(ref _pan, detents);
            else
            {
                Volatile.Write(ref _markedCause, cause.Raw);
                Interlocked.Add(ref _markedPan, detents);
            }
            Signal();
        }

        /// <summary>Wakes the sender on the first change after it went idle,
        /// so steady movement costs no kernel call per poll (the injector's
        /// MouseWorkArmed rule).</summary>
        private void Signal()
        {
            if (Interlocked.CompareExchange(ref _armed, 1, 0) == 0) _wake.Set();
        }

        /// <summary>KbmRawState button bit to the hooks' button id (0 left,
        /// 1 middle, 2 right, 3 back, 4 forward).</summary>
        private static readonly int[] HookIdOfBit = { 0, 2, 1, 3, 4 };

        private void SendLoop()
        {
            try { SendReports(); }
            catch (ObjectDisposedException) { /* disposed while it waited */ }
            catch (Exception ex)
            {
                PadForge.Engine.SdlDiagLog.WriteLine($"KBMHID mouse {ProfileId} sender stopped: {ex.GetType().Name}: {ex.Message}");
            }
        }

        private void SendReports()
        {
            while (!_stop)
            {
                // A button a program fed is checked against the windows often
                // while it is held, so it is let go before it can drag into a
                // window with rights.
                _wake.WaitOne(_sentButtons != 0 && (_wantButtons >> 8) != 0 ? KbmHidKeyboard.GateCheckMs : 250);
                // Cleared before the drain, so a change that lands while it runs
                // signals again rather than waiting out the timeout.
                Volatile.Write(ref _armed, 0);
                while (!_stop)
                {
                    bool haveButtons = _buttonStates.TryDequeue(out ushort buttons);
                    if (haveButtons) _wantButtons = buttons;
                    var own = (Dx: Interlocked.Exchange(ref _dx, 0), Dy: Interlocked.Exchange(ref _dy, 0),
                        Wheel: Interlocked.Exchange(ref _wheel, 0), Pan: Interlocked.Exchange(ref _pan, 0));
                    var marked = (Dx: Interlocked.Exchange(ref _markedDx, 0), Dy: Interlocked.Exchange(ref _markedDy, 0),
                        Wheel: Interlocked.Exchange(ref _markedWheel, 0), Pan: Interlocked.Exchange(ref _markedPan, 0));
                    if (!haveButtons && own == default && marked == default) break;
                    Submit(own, marked);
                }
                // The buttons follow the gate even when nothing moved: let go
                // while it holds them back, pressed again as the slot asks
                // once it opens.
                if (!_stop && Effective(false, out _, out _) != _sentButtons) Submit(default, default);
            }
        }

        // Sender-thread state: the buttons the slot asks for, and above them
        // those not proven the person's own, which the device presses again
        // once the gate opens.
        private ushort _wantButtons;

        /// <summary>Sender thread: the buttons the device is to hold now. A
        /// press a program fed waits, and such a held button is let go,
        /// while the gate holds buttons back.</summary>
        private byte Effective(bool markedMotion, out bool keysHeld, out bool buttonsHeld)
        {
            bool any = markedMotion || _wantButtons >> 8 != 0;
            keysHeld = any && ProgramInputGate.HoldsKeys();
            buttonsHeld = any && (keysHeld || ProgramInputGate.HoldsButtons());
            byte want = (byte)_wantButtons;
            return buttonsHeld ? (byte)(want & ~(_wantButtons >> 8)) : want;
        }

        /// <summary>Sender thread: one report with the buttons the gate
        /// lets the device hold, the person's own movement and turns, the
        /// movement a program fed while the window in front runs at medium
        /// integrity or below, and the turns a program fed while buttons go
        /// too.</summary>
        private void Submit((int Dx, int Dy, int Wheel, int Pan) own, (int Dx, int Dy, int Wheel, int Pan) marked)
        {
            byte buttons = Effective(marked != default, out bool keysHeld, out bool buttonsHeld);
            bool held = (byte)_wantButtons != buttons;
            if (keysHeld && (marked.Dx != 0 || marked.Dy != 0)) { marked.Dx = marked.Dy = 0; held = true; }
            if (buttonsHeld && (marked.Wheel != 0 || marked.Pan != 0)) { marked.Wheel = marked.Pan = 0; held = true; }
            if (held) ProgramInputGate.NoteHeld(OutputCause.FromRaw(Volatile.Read(ref _markedCause)));
            int dx = own.Dx + marked.Dx, dy = own.Dy + marked.Dy, wheel = own.Wheel + marked.Wheel, pan = own.Pan + marked.Pan;
            if (buttons == _sentButtons && dx == 0 && dy == 0 && wheel == 0 && pan == 0) return;
            byte before, taken = 0;
            lock (_buttonLock)
            {
                before = _sentButtons;
                byte changed = (byte)(buttons ^ _sentButtons);
                for (int bit = 0; bit < KbmDeviceCaps.WindowsMouseButtons; bit++)
                    if ((changed & (1 << bit)) != 0
                        && OwnHidOutput.NoteButton(HookIdOfBit[bit], (buttons & (1 << bit)) != 0))
                        taken |= (byte)(1 << bit);
                _sentButtons = buttons;
            }
            try
            {
                NoteReports(dx, dy, wheel, pan);
                _sink.SubmitMouse(new HMMouseState
                {
                    Buttons = (HMMouseButtons)buttons,
                    X = dx,
                    Y = dy,
                    Wheel = wheel,
                    Pan = pan,
                });
                _refusing = false;
            }
            catch (ObjectDisposedException) { _stop = true; }
            catch (Exception ex)
            {
                // The report never reached the device. The buttons the
                // sender and the hooks hold go back to what they were, so
                // the next check sends them again. Its movement is lost.
                lock (_buttonLock)
                {
                    for (int bit = 0; bit < KbmDeviceCaps.WindowsMouseButtons; bit++)
                        if ((taken & (1 << bit)) != 0)
                            OwnHidOutput.ForgetButton(HookIdOfBit[bit], (buttons & (1 << bit)) != 0);
                    _sentButtons = before;
                }
                if (!_refusing)
                    PadForge.Engine.SdlDiagLog.WriteLine($"KBMHID mouse {ProfileId} submit failed: {ex.GetType().Name}: {ex.Message}");
                _refusing = true;
            }
        }

        // Sender-thread state: the last submit threw, so the next failure
        // in the row goes unlogged.
        private bool _refusing;

        /// <summary>Tells the hook of each report one submit becomes.
        /// HIDMaestro sends a movement past a field's range as several
        /// reports, and Windows makes an event of each. Noted as one, a fast
        /// movement on a mouse with 8-bit X and Y lost all but its first 127
        /// counts while a consumed mouse was mapped.</summary>
        private void NoteReports(int dx, int dy, int wheel, int pan)
        {
            do
                OwnHidOutput.NoteMotion(Carried(_caps.X, ref dx), Carried(_caps.Y, ref dy),
                    Carried(_caps.Wheel, ref wheel), Carried(_caps.Pan, ref pan));
            while (dx != 0 || dy != 0 || wheel != 0 || pan != 0);
        }

        /// <summary>What the next report carries of <paramref name="owed"/>,
        /// which keeps the rest. The packer's own rule (HIDMaestro
        /// KeyboardMousePacker.Put): a change past the field's range goes on
        /// in the next report, one the field cannot carry is dropped, and a
        /// position is sent once.</summary>
        private static int Carried(KbmDeviceCaps.MotionField field, ref int owed)
        {
            int value = owed;
            owed = 0;
            if (field == null) return 0;
            int carried = Math.Clamp(value, field.Min, field.Max);
            if (!field.Relative) return carried;
            if (Math.Sign(carried) != Math.Sign(value)) return 0;
            int rest = value - carried;
            if (Math.Sign(rest) == Math.Sign(value)) owed = rest;
            return carried;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _stop = true;
            _wake.Set();
            bool stopped = _thread.Join(1000);
            // Disposing the sink lets go of the held buttons, which the hooks
            // hear about first.
            lock (_buttonLock)
            {
                for (int bit = 0; bit < KbmDeviceCaps.WindowsMouseButtons; bit++)
                    if ((_sentButtons & (1 << bit)) != 0) OwnHidOutput.NoteButton(HookIdOfBit[bit], down: false);
                _sentButtons = 0;
            }
            try { _sink.Dispose(); } catch { /* best effort */ }
            if (stopped) _wake.Dispose();
        }
    }
}
