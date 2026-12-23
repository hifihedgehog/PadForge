using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using PadForge.Engine.Common;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>
    /// Gives this PC's keyboard and mouse to the PC that one of PadForge's
    /// windows shows, from a click into the picture until the user has them
    /// back. <see cref="InputCapture"/> decides what goes over and when it is
    /// over. This class says it to the other PC, hides the pointer, and hears
    /// when the hooks are gone.
    ///
    /// <para>A word to the other PC may wait for the network, and Windows takes
    /// a hook away that waits. So the hook leaves everything in a queue, and
    /// one thread says it. The same thread says where the mouse is, so nothing
    /// overtakes anything.</para>
    ///
    /// <para>The pointer stands still because the hook swallows its moves, so
    /// nothing has to lock it into the window. It is hidden as a shape that
    /// PadForge's own windows give it. When PadForge hangs or crashes, Windows
    /// has no lock and no hidden pointer to undo.</para>
    /// </summary>
    internal sealed class WatchCapture : IInputCaptureSink, IDisposable
    {
        /// <summary>As much as may be on its way to the other PC
        /// (<see cref="PlayInputSender"/>).</summary>
        private const int Most = 64;

        /// <param name="To">The stream the capture began on.</param>
        /// <param name="Input">What the user did. Its kind is 0 for the
        /// beginning of a capture.</param>
        /// <param name="X">All motion of the mouse up to then.</param>
        /// <param name="Y">The same downward.</param>
        private readonly record struct Word(PlayInputSender To, PlayInputEvent Input, int X, int Y);

        /// <summary>Asks for the keyboard hook and the mouse hook, and says
        /// whether both are in. InputService has them, while the engine
        /// runs.</summary>
        internal static Func<bool> TakeHooks;

        private readonly Func<PlayInputSender> _to;
        private readonly Func<IntPtr> _front;
        private readonly Action<Action> _post;
        private readonly Action<bool> _hidePointer;

        private readonly object _gate = new();
        private readonly Queue<Word> _queue = new(Most);
        private PlayInputSender _sender;
        private int _x, _y;
        // Never disposed of, because the mouse's last move may come late.
        private readonly AutoResetEvent _wake = new(false);
        private Thread _speaker;
        private volatile bool _isDisposed;

        /// <param name="to">The stream that takes the input now, or null while
        /// none runs or it stands still. Asked on any thread.</param>
        /// <param name="front">Test seam: the window in front.</param>
        /// <param name="post">Test seam: runs something on the interface's
        /// thread soon.</param>
        /// <param name="hidePointer">Test seam: hides the pointer over
        /// PadForge's windows, or shows it.</param>
        internal WatchCapture(Func<PlayInputSender> to, Func<IntPtr> front = null, Action<Action> post = null, Action<bool> hidePointer = null)
        {
            _to = to;
            _front = front ?? GetForegroundWindow;
            var ui = Dispatcher.CurrentDispatcher;
            _post = post ?? (run => ui.BeginInvoke(run));
            _hidePointer = hidePointer ?? (hide => Mouse.OverrideCursor = hide ? Cursors.None : null);
        }

        /// <summary>Whether the keyboard and the mouse work on the other PC
        /// now.</summary>
        internal bool Runs => InputHookManager.Capture.RunsFor(this);

        /// <summary>They are back, and why. On the interface's thread, once for
        /// each capture, and not any more after <see cref="Dispose"/>.</summary>
        internal event Action<WatchCaptureEnd> Ended;

        /// <summary>The left button came up in the picture. From now on the
        /// keyboard and the mouse work on the other PC. False when they cannot:
        /// no stream takes them, the window is not in front, or Windows gives no
        /// hook. The interface's thread.</summary>
        /// <param name="window">The window with the picture. The capture ends
        /// when another one comes to the front.</param>
        internal bool Start(IntPtr window)
        {
            if (Runs) return true;
            var to = _isDisposed ? null : _to();
            if (to == null || _front() != window || TakeHooks?.Invoke() != true) return false;
            lock (_gate)
            {
                if (_queue.Count >= Most - 1) return false;            // the last capture is not said yet
                _sender = to;
                _queue.Enqueue(new Word(to, default, _x, _y));
            }
            if (_speaker == null)
            {
                _speaker = new Thread(Speak) { IsBackground = true, Name = "Remote Play keyboard and mouse", Priority = ThreadPriority.AboveNormal };
                _speaker.Start();
            }
            ComponentDispatcher.ThreadFilterMessage += OnMessage;
            _hidePointer(true);
            InputHookManager.Capture.Start(this, () => _front() == window);
            return true;
        }

        /// <summary>Gives the keyboard and the mouse back. Any thread.</summary>
        internal void End(WatchCaptureEnd why = WatchCaptureEnd.Asked) => InputHookManager.Capture.End(this, why);

        /// <summary>The window closes. What was said last still goes
        /// out.</summary>
        public void Dispose()
        {
            End();
            _isDisposed = true;
            _wake.Set();
        }

        bool IInputCaptureSink.Say(in PlayInputEvent input)
        {
            lock (_gate)
            {
                if (_queue.Count >= Most - 1 && input.Kind != PlayInputKind.ReleaseAll) return false;
                _queue.Enqueue(new Word(_sender, input, _x, _y));
            }
            _wake.Set();
            return true;
        }

        void IInputCaptureSink.Moved(int x, int y)
        {
            lock (_gate) (_x, _y) = unchecked((_x + x, _y + y));
            _wake.Set();
        }

        void IInputCaptureSink.Ended(WatchCaptureEnd why) => _post(() =>
        {
            ComponentDispatcher.ThreadFilterMessage -= OnMessage;
            // Another window may have them now.
            if (!InputHookManager.Capture.Runs) _hidePointer(false);
            if (!_isDisposed) Ended?.Invoke(why);
        });

        /// <summary>The thread that speaks to the other PC. It sleeps until
        /// something was said or the mouse moved.</summary>
        private void Speak()
        {
            PlayInputSender to = null;                                 // null between two captures
            bool isLast;
            do
            {
                _wake.WaitOne();
                isLast = _isDisposed;
                Word word;
                while (Take(out word))
                {
                    to = word.To;
                    // Said at the start, so that the first move counts.
                    if (word.Input.Kind == 0) to.Motion(word.X, word.Y, MediaClock.Now);
                    else if (!to.Event(word.Input, word.X, word.Y, MediaClock.Now)) End(_to() == to ? WatchCaptureEnd.NotHeard : WatchCaptureEnd.StreamOver);
                    if (word.Input.Kind == PlayInputKind.ReleaseAll) to = null;
                }
                if (to == null) continue;
                if (_to() == to) to.Motion(word.X, word.Y, MediaClock.Now);
                else End(WatchCaptureEnd.StreamOver);
            }
            while (!isLast);
        }

        /// <summary>The next word, or false and where the mouse is now.</summary>
        private bool Take(out Word word)
        {
            lock (_gate)
            {
                if (_queue.TryDequeue(out word)) return true;
                word = new Word(null, default, _x, _y);
                return false;
            }
        }

        /// <summary>Every message of the interface's thread. While both hooks
        /// are in, no key and no click of the user gets here
        /// (<see cref="InputHookManager.Reached"/>). Moves are left out, since
        /// Windows makes up some of its own, and so are characters, which it
        /// makes of a key when the window gets to it.</summary>
        private static void OnMessage(ref MSG msg, ref bool handled)
        {
            bool isKey = msg.message is WM_KEYDOWN or WM_KEYUP or WM_SYSKEYDOWN or WM_SYSKEYUP;
            if (isKey || msg.message is >= WM_LBUTTONDOWN and <= WM_XBUTTONDBLCLK and not WM_MOUSEWHEEL or >= WM_NCLBUTTONDOWN and <= WM_NCXBUTTONDBLCLK)
                InputHookManager.Reached(isKey, (uint)msg.time);
        }

        private const int WM_NCLBUTTONDOWN = 0x00A1, WM_NCXBUTTONDBLCLK = 0x00AD, WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101,
            WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105, WM_LBUTTONDOWN = 0x0201, WM_MOUSEWHEEL = 0x020A, WM_XBUTTONDBLCLK = 0x020D;

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
    }
}
