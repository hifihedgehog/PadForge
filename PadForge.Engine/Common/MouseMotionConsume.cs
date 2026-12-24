using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;

namespace PadForge.Engine.Common
{
    /// <summary>What a mapping can read from a mouse besides its buttons,
    /// split the way a user maps it: movement by axis, each wheel by
    /// direction.</summary>
    [Flags]
    public enum MouseParts
    {
        None = 0,
        MoveX = 1,
        MoveY = 2,
        WheelUp = 4,
        WheelDown = 8,
        WheelLeft = 16,
        WheelRight = 32,
        Movement = MoveX | MoveY,
        UprightWheel = WheelUp | WheelDown,
        SidewaysWheel = WheelLeft | WheelRight,
        Wheels = UprightWheel | SidewaysWheel,
    }

    /// <summary>One mouse with Consume Mapped Inputs on, and the parts of it
    /// its slots read. The apply on the UI thread makes it and fills
    /// <see cref="Always"/> and <see cref="OnLayers"/> before the hook sees
    /// it. The poll thread keeps the other two.</summary>
    public sealed class ConsumedMouse
    {
        private readonly UserDevice _device;
        private volatile int _onLayersNow;

        public ConsumedMouse(UserDevice device) => _device = device;

        /// <summary>Read whatever layer is engaged.</summary>
        public MouseParts Always { get; set; }

        /// <summary>Read on some layers only, all of them together.</summary>
        public MouseParts OnLayers { get; set; }

        /// <summary>Of those, what the mapping rows evaluated now read. Poll
        /// thread only.</summary>
        public MouseParts RowsNow { get; set; }

        /// <summary>Of those, what the rows and macros of the engaged layers
        /// read now.</summary>
        public MouseParts OnLayersNow
        {
            get => (MouseParts)_onLayersNow;
            set => _onLayersNow = (int)value;
        }

        internal MouseParts Held => Always | OnLayersNow;

        /// <summary>Whether Windows gets this mouse's input at all. A
        /// touchpad PadForge reads itself, or a mouse of a linked PC, moves
        /// no pointer here.</summary>
        internal bool ReachesWindows => _device?.Device is SdlMouseWrapper;

        /// <summary>Whether this is the mouse of a Raw Input record. The
        /// merged mouse is every one of them.</summary>
        internal bool Reads(IntPtr handle)
            => _device?.Device is SdlMouseWrapper m
               && (m.RawInputHandle == handle || m.RawInputHandle == RawInputListener.AggregateMouseHandle);
    }

    /// <summary>
    /// The mouse hook's decision for movement and the wheels, which Consume
    /// Mapped Inputs holds back as it does keys and buttons.
    ///
    /// <para>The hook is not told which mouse an event came from
    /// (MSLLHOOKSTRUCT names none), and holding every mouse's movement would
    /// leave a PC with no pointer. Raw Input names the mouse. Measured on
    /// Windows 11 26200: Windows posts a wheel's record just before the hook
    /// call and a move's just after it, and each event has a record of its
    /// own. So a wheel turn is judged by its own record, which the hook waits
    /// up to 3 ms for, and by the one before it when none comes and that one
    /// is fresh. A move belongs to the mouse that moved last. When two mice
    /// move at once and one of them is not held, both pass.</para>
    ///
    /// <para>What the hook holds back reaches no window message and leaves
    /// the pointer where it is. A program that reads Raw Input still gets it,
    /// movement, wheel and buttons alike (same measurement: 120 of 120 moves,
    /// 6 of 6 notches and 6 of 6 clicks the hook ate). Only a key is stopped
    /// there too. A game with raw mouse aim therefore still sees the mouse,
    /// and Use Only in PadForge is the switch that takes the mouse away from
    /// it.</para>
    /// </summary>
    public static class MouseMotionConsume
    {
        private static volatile ConsumedMouse[] s_mice = Array.Empty<ConsumedMouse>();
        private static volatile bool s_pointerRead;

        /// <summary>The consumed mice, replaced whole by the apply. Empty
        /// while no mouse has movement or a wheel to hold, and then an event
        /// costs one length check.</summary>
        public static ConsumedMouse[] Mice
        {
            get => s_mice;
            set => s_mice = value ?? Array.Empty<ConsumedMouse>();
        }

        /// <summary>True while a mapping reads the pointer itself ("Mouse
        /// Position"). Holding the movement would stop that mapping, so the
        /// pointer moves. Poll thread.</summary>
        public static bool PointerRead
        {
            get => s_pointerRead;
            set => s_pointerRead = value;
        }

        /// <summary>How long a record speaks for the events after it.</summary>
        internal const long FreshMs = 50;

        /// <summary>How long the hook waits for the reader to take a wheel's
        /// record. Windows posts the record before it calls the hook, but the
        /// reader is a thread of its own and can wake later. Without the wait,
        /// one of three turns on a mouse that is not held was taken for the
        /// held one's.</summary>
        private const int RecordWaitMs = 3;

        /// <summary>No mouse has moved yet, or the last one reported absolute
        /// positions, which PadForge does not map.</summary>
        private const nint NoMouse = -1;

        // The mouse that moved last and the one before it, each with the time
        // of its last move. Written by the Raw Input thread, read by the
        // hook's. The one before is written first when the mouse changes, so
        // a reader that catches the change sees a pair that did move.
        private static nint s_mover = NoMouse, s_moverBefore = NoMouse;
        private static long s_movedAt, s_movedBeforeAt;

        private sealed record WheelTurn(IntPtr Device, MouseParts Direction, long At);

        private static volatile WheelTurn s_wheel;

        // The record the last turn was judged by. Hook thread only.
        private static WheelTurn s_judgedBy;

        // ── Raw Input thread ──

        /// <summary>A mouse moved.</summary>
        internal static void NoteMove(IntPtr device, bool absolute)
        {
            if (s_mice.Length == 0) return;
            nint mover = absolute ? NoMouse : device;
            if (mover != s_mover)
            {
                Volatile.Write(ref s_movedBeforeAt, s_movedAt);
                Volatile.Write(ref s_moverBefore, s_mover);
                Volatile.Write(ref s_mover, mover);
            }
            Volatile.Write(ref s_movedAt, Clock());
        }

        /// <summary>A wheel turned. The direction is the record's own, since
        /// Windows can reverse the one in the message.</summary>
        internal static void NoteWheel(IntPtr device, MouseParts direction)
        {
            if (s_mice.Length != 0) s_wheel = new WheelTurn(device, direction, Clock());
        }

        // ── Hook thread ──

        /// <summary>Whether the hook holds back a move to
        /// (<paramref name="x"/>, <paramref name="y"/>). With one axis mapped
        /// the event is held and the pointer is put where the other axis
        /// takes it. SetCursorPos makes no hook event and no Raw Input
        /// record.</summary>
        internal static bool HandleMove(int x, int y, uint flags, IntPtr extraInfo)
        {
            var mice = s_mice;
            if (mice.Length == 0 || !MayHold(flags, extraInfo) || IsOwnMove(x, y, flags)) return false;

            nint mover = Volatile.Read(ref s_mover);
            if (mover == NoMouse || s_pointerRead) return false;
            // Another program's movement carries no device. It is the
            // mouse's only where PadForge reads records with no device as
            // that mouse, as it does a precision touchpad's.
            if (Injected(flags) && mover != 0) return false;

            var held = HeldBy(mice, mover) & MouseParts.Movement;
            if (held == MouseParts.None) return false;
            nint before = Volatile.Read(ref s_moverBefore);
            if (Clock() - Volatile.Read(ref s_movedBeforeAt) <= FreshMs
                && (before == NoMouse || (HeldBy(mice, before) & MouseParts.Movement) == MouseParts.None))
                return false;

            if (held == MouseParts.Movement) return true;
            if (!CursorPos(out int cx, out int cy)) return false;
            int toX = (held & MouseParts.MoveX) != 0 ? cx : x;
            int toY = (held & MouseParts.MoveY) != 0 ? cy : y;
            return (toX == cx && toY == cy) || MoveCursor(toX, toY);
        }

        /// <summary>Whether the hook holds back a turn of the wheel, or of
        /// the sideways wheel. <paramref name="delta"/> is the message's, up
        /// and right positive.</summary>
        internal static bool HandleWheel(int delta, bool sideways, uint flags, IntPtr extraInfo)
        {
            var mice = s_mice;
            if (mice.Length == 0 || !MayHold(flags, extraInfo) || IsOwnWheel(sideways, flags)) return false;

            var wheel = sideways ? MouseParts.SidewaysWheel : MouseParts.UprightWheel;
            var held = MouseParts.None;
            foreach (var m in mice)
                if (m.ReachesWindows) held |= m.Held & wheel;
            if (held == MouseParts.None) return false;

            bool injected = Injected(flags);
            var turn = injected ? FreshTurn(wheel) : NextTurn(wheel);
            if (turn != null)
                return !(injected && turn.Device != 0)
                       && (HeldBy(mice, turn.Device) & turn.Direction) != 0;

            // No record tells the mouse. A turn one consumed mouse maps is
            // held on every mouse then, as a button is.
            var direction = sideways
                ? (delta > 0 ? MouseParts.WheelRight : MouseParts.WheelLeft)
                : (delta > 0 ? MouseParts.WheelUp : MouseParts.WheelDown);
            return !injected && (held & direction) != 0;
        }

        /// <summary>The record of the turn in hand. One that a turn before
        /// was judged by is not this one's, though it can still be fresh, so
        /// the hook waits for the next: without it a turn the other way, or
        /// another mouse's, was taken for the held one's. When none comes in
        /// time the turn goes by the last record.</summary>
        private static WheelTurn NextTurn(MouseParts wheel)
        {
            var spin = new SpinWait();
            long until = Stopwatch.GetTimestamp() + Stopwatch.Frequency * RecordWaitMs / 1000;
            while (true)
            {
                // The time is read first, so a thread Windows kept waiting
                // still sees the record that came meanwhile.
                bool last = Stopwatch.GetTimestamp() >= until;
                var turn = FreshTurn(wheel);
                if (last || (turn != null && !ReferenceEquals(turn, s_judgedBy))) return s_judgedBy = turn;
                spin.SpinOnce(sleep1Threshold: -1);
            }
        }

        private static WheelTurn FreshTurn(MouseParts wheel)
        {
            var turn = s_wheel;
            return turn != null && (turn.Direction & wheel) != 0 && Clock() - turn.At <= FreshMs ? turn : null;
        }

        private static bool Injected(uint flags) => (flags & InputHookManager.LLMHF_INJECTED) != 0;

        /// <summary>Whether PadForge's own virtual HID mouse moved the pointer
        /// to that place. A yes uses up what its sender noted.</summary>
        internal static bool IsOwnMove(int x, int y, uint flags)
            => !Injected(flags) && OwnHidOutput.AwaitsMotion && CursorPos(out int fromX, out int fromY)
               && OwnHidOutput.IsOwnMove(x - fromX, y - fromY);

        /// <summary>The same for a wheel it turned.</summary>
        internal static bool IsOwnWheel(bool sideways, uint flags)
            => !Injected(flags) && OwnHidOutput.AwaitsMotion && OwnHidOutput.IsOwnWheel(sideways);

        /// <summary>False for an event that is never held: PadForge's own
        /// output (InputHookManager.OutputTag), one that comes while the
        /// engine evaluates nothing, a pen's or a finger's, and any while a
        /// window of PadForge's is in front, so the switch can be turned off
        /// with the mouse it holds.</summary>
        private static bool MayHold(uint flags, IntPtr extraInfo)
            => extraInfo != InputHookManager.OutputTag
               && !InputHookManager.ConsumePaused
               && !OwnTouch.IsTouch(extraInfo)
               && !OwnWindowInFront();

        private static MouseParts HeldBy(ConsumedMouse[] mice, nint device)
        {
            var held = MouseParts.None;
            foreach (var m in mice)
                if (m.Reads(device)) held |= m.Held;
            return held;
        }

        // ── What a read takes ──

        /// <summary>The parts of a mouse that a read of
        /// <paramref name="descriptor"/> takes. A half-axis read takes one
        /// direction of the wheel, or both with <paramref name="both"/>. A
        /// whole-axis read takes both directions where the output has a
        /// range, and turns on for one of them where it is a press
        /// (<paramref name="press"/>), which is how a wheel recorded onto a
        /// button is saved. An axis of movement is taken whole. "Mouse
        /// Position" and "Mouse Gesture" take nothing: they follow the
        /// pointer's movement, which has to go on. Nor does "Mouse Motion",
        /// a Joy-Con 2's own sensor, which moves no pointer.</summary>
        /// <param name="anyDevice">The read names no device, and then it
        /// takes no wheel from a mouse (InputManager.DeviceHasAxis).</param>
        public static MouseParts PartsRead(string descriptor, bool press, bool half = false,
            bool invert = false, bool both = false, bool anyDevice = false)
        {
            if (string.IsNullOrEmpty(descriptor)) return MouseParts.None;
            switch (descriptor)
            {
                case SourceCoercion.MouseTravelXDescriptor: return MouseParts.MoveX;
                case SourceCoercion.MouseTravelYDescriptor: return MouseParts.MoveY;
                case SourceCoercion.WheelTravelDescriptor: return MouseParts.UprightWheel;
                case SourceCoercion.WheelTravelSidewaysDescriptor: return MouseParts.SidewaysWheel;
            }
            if (BoundedReads.Parse(descriptor) is { } bounded)
            {
                descriptor = bounded.Inner;
                (press, half, invert, both) = (true, bounded.HalfAxis, bounded.Invert, false);
            }
            // A controller's names ("Gamepad LeftStickX") share the numbers
            // and never read a mouse.
            if (SourceCoercion.IsGamepadAliasDescriptor(descriptor)) return MouseParts.None;
            SourceCoercion.NumberedAxesRead(descriptor, out int first, out int second);
            return Of(first) | Of(second);

            MouseParts Of(int axis) => axis switch
            {
                0 => MouseParts.MoveX,
                1 => MouseParts.MoveY,
                2 when anyDevice => MouseParts.None,
                2 when (half ? both : !press) => MouseParts.UprightWheel,
                2 => invert ? MouseParts.WheelDown : MouseParts.WheelUp,
                _ => MouseParts.None,
            };
        }

        // ── Windows ──

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out POINT point);

        [DllImport("user32.dll", EntryPoint = "SetCursorPos")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetCursorPosNative(int x, int y);

        /// <summary>The one way this class moves the pointer. The test host
        /// moves none and is answered a refused move.</summary>
        private static bool SetCursorPos(int x, int y)
            => !InputHookManager.DesktopInputOffLimits && SetCursorPosNative(x, y);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

        private static bool s_ownInFront;
        private static long s_ownInFrontAt = -16;

        /// <summary>Hook thread. Asked anew every 16 ms at most, since a
        /// mouse can move 8,000 times a second.</summary>
        private static bool IsOwnWindowInFront()
        {
            long now = Environment.TickCount64;
            if (now - s_ownInFrontAt < 16) return s_ownInFront;
            s_ownInFrontAt = now;
            return s_ownInFront = AsksWindowInFront();
        }

        /// <summary>Whether one of PadForge's windows is in front now. The test
        /// host is answered no.</summary>
        internal static bool AsksWindowInFront()
        {
            if (InputHookManager.DesktopInputOffLimits) return false;
            GetWindowThreadProcessId(GetForegroundWindow(), out uint process);
            return process == (uint)Environment.ProcessId;
        }

        internal delegate bool ReadPoint(out int x, out int y);

        private static bool ReadCursor(out int x, out int y)
        {
            bool read = GetCursorPos(out var at);
            (x, y) = (at.X, at.Y);
            return read;
        }

        // What a test replaces, and ResetForTests puts back.
        internal static Func<long> Clock = () => Environment.TickCount64;
        internal static ReadPoint CursorPos = ReadCursor;
        internal static Func<int, int, bool> MoveCursor = SetCursorPos;
        internal static Func<bool> OwnWindowInFront = IsOwnWindowInFront;

        internal static void ResetForTests()
        {
            Mice = null;
            PointerRead = false;
            s_mover = s_moverBefore = NoMouse;
            s_movedAt = s_movedBeforeAt = 0;
            s_wheel = s_judgedBy = null;
            Clock = () => Environment.TickCount64;
            CursorPos = ReadCursor;
            MoveCursor = SetCursorPos;
            OwnWindowInFront = IsOwnWindowInFront;
        }
    }
}
