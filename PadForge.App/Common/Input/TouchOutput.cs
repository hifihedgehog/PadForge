using System.Runtime.InteropServices;
using PadForge.Engine;
using PadForge.Engine.Common;
using PadForge.Engine.RemotePlay;

namespace PadForge.Common.Input
{
    /// <summary>One finger in one frame, as Windows gets it.</summary>
    /// <param name="Id">Its number among all fingers that are down, 0 to
    /// 9.</param>
    /// <param name="Flags">What it does, POINTER_FLAG_*.</param>
    /// <param name="X">Its place on the desktop, in pixels.</param>
    internal readonly record struct TouchContact(int Id, uint Flags, int X, int Y);

    /// <summary>
    /// Touches this PC's screen for the devices that watch it.
    ///
    /// <para>Windows takes a touch in frames (InjectTouchInput). Each frame
    /// holds every finger that is down, also one that did not move, and a finger
    /// goes up at the place it was last seen at. Windows ends a touch it hears
    /// nothing of, so a finger that keeps still is said again every 100 ms.
    /// Chrome Remote Desktop does the same
    /// (remoting/host/touch_injector_win.cc).</para>
    ///
    /// <para>All devices share the ten fingers one program has. One thread sends
    /// them. It begins with the first touch, and sleeps while none is
    /// down.</para>
    /// </summary>
    internal sealed class TouchOutput
    {
        private const uint InContact = 0x2 | 0x4;
        internal const uint Down = InContact | 0x10000, Move = InContact | 0x20000, Up = 0x40000, Cancel = Up | 0x8000;

        /// <summary>Two frames within a tenth of a millisecond: the second is to
        /// be sent again.</summary>
        internal const int NotReady = 21;
        private const int MostTries = 10;

        internal const int RepeatMs = 100;

        /// <summary>While so many frames wait, no finger goes down. A page can tap
        /// faster than Windows takes it, and its taps would go on long after the
        /// user has stopped it.</summary>
        private const int MostWaiting = 32;

        private struct Finger
        {
            /// <summary>Whose it is, or null while this place is
            /// free.</summary>
            public object Owner;
            public int Number, X, Y;

            /// <summary>What the next frame says of it.</summary>
            public uint Flags;

            /// <summary>It did something since the last frame.</summary>
            public bool Did;
        }

        private readonly object _sync = new();
        private readonly Finger[] _fingers = new Finger[PlayTouch.MostFingers];
        private readonly List<TouchContact[]> _waiting = new();
        private readonly Func<TouchContact[], int> _send;
        private Thread _thread;
        private bool _failed;

        internal static TouchOutput Shared { get; } = new();

        /// <param name="send">Test seam: takes a frame in place of Windows, and
        /// gives the error, or 0.</param>
        internal TouchOutput(Func<TouchContact[], int> send = null) => _send = send ?? (frame => Noted(frame, Inject));

        /// <summary>What a device's fingers did, all at one moment. Returns at
        /// once.</summary>
        /// <param name="owner">Tells its fingers from another
        /// device's.</param>
        /// <param name="touches">With places on the desktop, in
        /// pixels.</param>
        internal void Send(object owner, ReadOnlySpan<PlayTouch> touches)
        {
            lock (_sync)
            {
                foreach (var touch in touches)
                {
                    int i = Array.FindIndex(_fingers, f => f.Owner == owner && f.Number == touch.Finger);
                    // One finger does one thing in a frame.
                    if (i >= 0 && _fingers[i].Did)
                    {
                        Frame();
                        if (_fingers[i].Owner == null) i = -1;
                    }
                    if (touch.Phase == PlayTouchPhase.Down)
                    {
                        if (_waiting.Count >= MostWaiting) continue;
                        if (i >= 0)
                        {
                            // Its up got lost, and nobody tapped there.
                            _fingers[i].Flags = Cancel;
                            Frame();
                        }
                        i = Array.FindIndex(_fingers, f => f.Owner == null);
                        if (i < 0) continue;
                        _fingers[i] = new Finger { Owner = owner, Number = touch.Finger, X = touch.X, Y = touch.Y, Flags = Down };
                    }
                    else if (i < 0) continue;
                    else if (touch.Phase == PlayTouchPhase.Move) (_fingers[i].X, _fingers[i].Y) = (touch.X, touch.Y);
                    else _fingers[i].Flags = touch.Phase == PlayTouchPhase.Up ? Up : Cancel;
                    _fingers[i].Did = true;
                }
                if (Array.Exists(_fingers, f => f.Did)) Frame();
            }
        }

        /// <summary>Takes a device's fingers off the screen. What they began is
        /// no tap.</summary>
        internal void LetGo(object owner)
        {
            lock (_sync)
            {
                bool any = false;
                for (int i = 0; i < _fingers.Length; i++)
                    if (_fingers[i].Owner == owner)
                    {
                        _fingers[i].Flags = Cancel;
                        any = true;
                    }
                if (any) Frame();
            }
        }

        /// <summary>Puts the fingers as they are now into the row, as one frame.
        /// One that only moves them takes the place of another such that still
        /// waits.</summary>
        private void Frame()
        {
            var frame = new List<TouchContact>(_fingers.Length);
            for (int i = 0; i < _fingers.Length; i++)
            {
                ref var finger = ref _fingers[i];
                if (finger.Owner == null) continue;
                frame.Add(new TouchContact(i, finger.Flags, finger.X, finger.Y));
                if ((finger.Flags & Up) != 0) finger = default;
                else (finger.Flags, finger.Did) = (Move, false);
            }
            if (frame.Count == 0) return;
            if (_waiting.Count > 0 && OnlyMoves(_waiting[^1]) && OnlyMoves(frame)) _waiting[^1] = frame.ToArray();
            else _waiting.Add(frame.ToArray());
            if (_thread == null)
            {
                _thread = new Thread(Run) { IsBackground = true, Name = "PadForge.TouchOutput", Priority = ThreadPriority.AboveNormal };
                _thread.Start();
            }
            Monitor.Pulse(_sync);
        }

        private static bool OnlyMoves(IEnumerable<TouchContact> frame) => frame.All(c => c.Flags == Move);

        private void Run()
        {
            while (true)
            {
                TouchContact[] frame;
                lock (_sync)
                {
                    while (_waiting.Count == 0)
                        if (Array.TrueForAll(_fingers, f => f.Owner == null)) Monitor.Wait(_sync);
                        else if (!Monitor.Wait(_sync, RepeatMs)) Frame();
                    frame = _waiting[0];
                    _waiting.RemoveAt(0);
                }
                Give(frame);
            }
        }

        private void Give(TouchContact[] frame)
        {
            int error = _send(frame);
            for (int i = 1; error == NotReady && i < MostTries; i++)
            {
                Thread.Sleep(1);
                error = _send(frame);
            }
            if (error != 0)
            {
                // Windows says no while a security prompt or the lock screen has the display, and it has ended every touch itself when a
                // display changed. A finger counts again once it comes down anew.
                lock (_sync)
                {
                    Array.Clear(_fingers);
                    _waiting.Clear();
                }
                var rest = frame.Where(c => c.Flags != Down).Select(c => c with { Flags = Cancel }).ToArray();
                if (rest.Length > 0) _send(rest);
                if (!_failed) SdlDiagLog.WriteLine($"REMOTE PLAY touch: Windows gave error {error}");
            }
            _failed = error != 0;
        }

        // ─────────────────────────────────────────────
        //  Windows
        // ─────────────────────────────────────────────

        private const uint PT_TOUCH = 2, TOUCH_FEEDBACK_DEFAULT = 1, TOUCH_MASK_CONTACTAREA = 1, TOUCH_MASK_ORIENTATION = 2;

        private static bool s_ready;

        private static int Inject(TouchContact[] frame)
        {
            s_ready = s_ready || InitializeTouchInjection(PlayTouch.MostFingers, TOUCH_FEEDBACK_DEFAULT);
            return s_ready && InjectTouchInput((uint)frame.Length, Array.ConvertAll(frame, Contact)) ? 0 : Marshal.GetLastPInvokeError();
        }

        /// <summary>Gives Windows a frame, and notes that PadForge touches the
        /// screen until the last finger went up or Windows refused.</summary>
        internal static int Noted(TouchContact[] frame, Func<TouchContact[], int> windows)
        {
            // A hook hears of the touch before Windows returns.
            OwnTouch.Down();
            int error = windows(frame);
            if (error != 0 || Array.TrueForAll(frame, c => (c.Flags & Up) != 0)) OwnTouch.Up();
            return error;
        }

        internal static POINTER_TOUCH_INFO Contact(TouchContact c) => new()
        {
            pointerInfo = new POINTER_INFO { pointerType = PT_TOUCH, pointerId = (uint)c.Id, pointerFlags = c.Flags, pixelX = c.X, pixelY = c.Y },
            // No size is known of the finger. Windows wants an empty rectangle at its place then.
            touchMask = TOUCH_MASK_CONTACTAREA | TOUCH_MASK_ORIENTATION, left = c.X, top = c.Y, right = c.X, bottom = c.Y,
        };

        [StructLayout(LayoutKind.Sequential)]
        internal struct POINTER_INFO
        {
            public uint pointerType, pointerId, frameId, pointerFlags;
            public nint sourceDevice, hwndTarget;
            public int pixelX, pixelY, himetricX, himetricY, pixelRawX, pixelRawY, himetricRawX, himetricRawY;
            public uint time, historyCount;
            public int inputData;
            public uint keyStates;
            public ulong performanceCount;
            public int buttonChangeType;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct POINTER_TOUCH_INFO
        {
            public POINTER_INFO pointerInfo;
            public uint touchFlags, touchMask;
            public int left, top, right, bottom, rawLeft, rawTop, rawRight, rawBottom;
            public uint orientation, pressure;
        }

        [DllImport("user32.dll", EntryPoint = "InitializeTouchInjection", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool InitializeTouchInjectionNative(uint maxCount, uint mode);

        private static bool InitializeTouchInjection(uint maxCount, uint mode)
            => InputHookManager.DesktopInputOffLimits || InitializeTouchInjectionNative(maxCount, mode);

        [DllImport("user32.dll", EntryPoint = "InjectTouchInput", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool InjectTouchInputNative(uint count, [In] POINTER_TOUCH_INFO[] contacts);

        private static bool InjectTouchInput(uint count, POINTER_TOUCH_INFO[] contacts)
            => InputHookManager.DesktopInputOffLimits || InjectTouchInputNative(count, contacts);
    }
}
