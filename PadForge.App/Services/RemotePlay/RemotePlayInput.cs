using System.Windows;
using PadForge.Common.Crosshairs;
using PadForge.Common.Input;
using PadForge.Engine.RemotePlay;
using PadForge.Engine.RemotePlay.Link;

namespace PadForge.Services.RemotePlay
{
    /// <summary>
    /// What one device does on this PC, on the display whose picture it has. It
    /// counts while <see cref="On"/>: the user lets the device control the PC,
    /// and somebody looks at its page.
    ///
    /// <para>A device that holds something down says so four times a second.
    /// After a second without a word everything goes up, since its network or
    /// its page may be gone.</para>
    /// </summary>
    internal sealed class RemotePlayInput : IPlayPageInput, IDisposable
    {
        internal static readonly TimeSpan Silence = TimeSpan.FromSeconds(1);

        private readonly object _gate = new();
        private readonly TouchOutput _touch;
        private readonly Func<string, Int32Rect> _boundsOf;
        private readonly TimeProvider _time;
        private string _display;
        private Int32Rect _bounds;
        private ITimer _clock;
        private long _heard;
        /// <summary>The fingers that are down, a bit for each.</summary>
        private int _down;
        private bool _on, _over;

        /// <param name="touch">What touches the screen.</param>
        /// <param name="boundsOf">Test seam: where a display is, by its Windows
        /// name.</param>
        internal RemotePlayInput(TouchOutput touch, Func<string, Int32Rect> boundsOf = null, TimeProvider time = null)
        {
            _touch = touch;
            _boundsOf = boundsOf ?? DisplayBounds.Of;
            _time = time ?? TimeProvider.System;
        }

        internal bool On
        {
            get { lock (_gate) return _on; }
            set
            {
                lock (_gate)
                {
                    if (value == _on || _over) return;
                    _on = value;
                    if (!value) ReleaseAll();
                }
            }
        }

        /// <summary>The device sees this display now, by its Windows
        /// name.</summary>
        internal void Show(string display)
        {
            lock (_gate)
            {
                if (display == _display) return;
                _display = display;
                ReleaseAll();
            }
        }

        public void Touch(ReadOnlySpan<PlayTouch> touches)
        {
            lock (_gate)
            {
                if (!_on || _display == null) return;
                Span<PlayTouch> placed = stackalloc PlayTouch[PlayTouch.MostFingers];
                int count = 0;
                foreach (var touch in touches)
                {
                    int finger = 1 << touch.Finger;
                    if (touch.Phase == PlayTouchPhase.Down)
                    {
                        // A game may have changed the display's size since the last one.
                        _bounds = _boundsOf(_display);
                        if (!_bounds.HasArea) continue;
                        _down |= finger;
                    }
                    else if ((_down & finger) == 0) continue;
                    else if (touch.Phase != PlayTouchPhase.Move) _down &= ~finger;
                    placed[count++] = touch with { X = Place(touch.X, _bounds.X, _bounds.Width), Y = Place(touch.Y, _bounds.Y, _bounds.Height) };
                }
                if (count > 0) _touch.Send(this, placed[..count]);
                Heard();
            }
        }

        // Only fingers count so far.
        public void Move(int dx, int dy) { }
        public void Point(int x, int y) { }
        public void Apply(in PlayInputEvent input) { }

        private static int Place(int value, int start, int length) => start + (int)((long)value * length >> 16);

        public void Hold()
        {
            lock (_gate) Heard();
        }

        public void LetGo()
        {
            lock (_gate) ReleaseAll();
        }

        private void ReleaseAll()
        {
            if (_down == 0) return;
            _down = 0;
            _touch.LetGo(this);
            Heard();
        }

        /// <summary>The device spoke. The clock runs while it holds something
        /// down.</summary>
        private void Heard()
        {
            _heard = _time.GetTimestamp();
            if (_down != 0) _clock ??= _time.CreateTimer(_ => Listen(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _clock?.Change(_down != 0 ? Silence : Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        private void Listen()
        {
            lock (_gate)
            {
                if (_down == 0) return;
                var left = Silence - _time.GetElapsedTime(_heard);
                if (left > TimeSpan.Zero) _clock.Change(left, Timeout.InfiniteTimeSpan);
                else ReleaseAll();
            }
        }

        /// <summary>Its picture ended. Nothing it says counts any
        /// more.</summary>
        public void Dispose()
        {
            lock (_gate)
            {
                ReleaseAll();
                _on = false;
                _over = true;
                _clock?.Dispose();
                _clock = null;
            }
        }
    }
}
