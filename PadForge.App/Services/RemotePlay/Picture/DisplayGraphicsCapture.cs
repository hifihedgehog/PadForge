using System.Runtime.InteropServices;
using PadForge.Common.Input.ScreenColor;
using PadForge.Engine;
using PadForge.Engine.RemotePlay.Media;
using Windows.Foundation.Metadata;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;
using static PadForge.Common.Input.ScreenColor.ScreenDxgi;

namespace PadForge.Services.RemotePlay.Picture
{
    /// <summary>
    /// One display through Windows.Graphics.Capture, for
    /// <see cref="DisplayPictures"/> where Desktop Duplication cannot run: on
    /// some laptops with two graphics cards, or while four other programs have
    /// it. Windows hands over each picture on a thread of its own, already
    /// turned, about 3 ms later than a duplication. It says nothing about the
    /// pointer, and nothing when Windows shows its own desktop, so this class
    /// asks for both. Used from one thread.
    /// </summary>
    internal sealed class DisplayGraphicsCapture : IDisplayCapture
    {
        /// <summary>How long a look waits at most before it asks for the
        /// pointer again, in milliseconds.</summary>
        private const int PointerEvery = 4;

        [StructLayout(LayoutKind.Sequential)]
        private struct CursorInfo { public int Size, Flags; public nint Cursor; public int X, Y; }

        private readonly OutputInfo _display;
        private readonly SizeInt32 _size;
        private readonly bool _pointer;
        private readonly ScreenModeWatch _watch;
        private readonly GraphicsCaptureItem _item;
        private readonly IDirect3DDevice _device;
        private readonly Direct3D11CaptureFramePool _pool;
        private readonly GraphicsCaptureSession _session;
        private readonly AutoResetEvent _came = new(false);
        private readonly object _gate = new();
        private Direct3D11CaptureFrame _newest;
        /// <summary>So many pixels the pictures since the last look drew anew, or
        /// less than 0 where Windows does not say, and how many they
        /// were.</summary>
        private long _drawn;
        private int _times;
        private volatile bool _closed;
        private bool _over;
        private nint _output, _factory;

        // The pointer as the last look found it.
        private bool _seen;
        private nint _cursor;
        private int _x, _y, _hotX, _hotY;

        /// <summary>The pictures a second that Windows was told, and whether it
        /// has to be.</summary>
        private int _fps;
        private readonly bool _paced;
        /// <summary>Whether this Windows says what each picture drew. Windows 11
        /// 24H2 began with it.</summary>
        private readonly bool _saysWhat = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)
            && ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.Direct3D11CaptureFrame", "DirtyRegions");

        /// <param name="reader">The device that does nothing else.</param>
        /// <param name="output">The display. This class keeps its own
        /// reference to it and to the factory it was found with.</param>
        /// <exception cref="ScreenGrabberWaiting">Windows holds the desktop
        /// for now.</exception>
        /// <exception cref="ScreenGrabberUnavailable">It cannot run on this
        /// PC.</exception>
        public DisplayGraphicsCapture(StreamGpu reader, nint output, nint factory, OutputInfo display)
        {
            WindowsCaptureGrabber.NeedsThisWindows();
            if (!DesktopIsOpen()) throw new ScreenGrabberWaiting("Windows shows a desktop of its own");
            _display = display;
            Marshal.AddRef(_output = output);
            Marshal.AddRef(_factory = factory);
            try
            {
                _device = WindowsCaptureGrabber.Wrap(reader.Device);
                _item = WindowsCaptureGrabber.ItemOf(display);
                _item.Closed += (_, _) => _closed = true;
                _size = _item.Size;
                bool hdr = IsHdr(output);
                var (format, white) = WindowsCaptureGrabber.PoolFormat(hdr, () => SdrWhiteNits(display.Name));
                _watch = new ScreenModeWatch(hdr, white, () => IsCurrent(_factory) && DesktopIsOpen(), () => IsHdr(_output),
                    () => SdrWhiteNits(display.Name), () => Environment.TickCount64);
                // One of the three waits here for the next look, and the others are Windows' to fill.
                _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_device, format, 3, _size);
                _session = _pool.CreateCaptureSession(_item);
                _pointer = WindowsCaptureGrabber.TurnOffBorderAndPointer(_session);
                // Windows 11 24H2 brought the setting, and with it a limit of about 53 pictures a second for whoever leaves it alone.
                _paced = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)
                    && ApiInformation.IsPropertyPresent(WindowsCaptureGrabber.SessionClass, "MinUpdateInterval");
                Pace(0);
                _pool.FrameArrived += Arrived;
                _session.StartCapture();
            }
            catch (Exception e)
            {
                Dispose();
                if (e is ScreenGrabberWaiting or ScreenGrabberUnavailable) throw;
                throw new ScreenGrabberUnavailable(e.Message);
            }
        }

        private void Pace(int fps)
        {
            _fps = fps;
            if (_paced) _session.MinUpdateInterval = Interval(fps);
        }

        /// <summary>The least time between two pictures. Windows compares it only
        /// when it draws. With one near a picture's own time every other picture
        /// would be lost, so it is a quarter of that. Windows heeds none below a
        /// millisecond.</summary>
        internal static TimeSpan Interval(int fps) => TimeSpan.FromMilliseconds(Math.Clamp(250.0 / fps, 1, 4));

        /// <summary>On a thread of Windows'. A picture that nobody takes would
        /// keep its place in the pool, so the newest replaces the one that
        /// waits.</summary>
        private void Arrived(Direct3D11CaptureFramePool pool, object _)
        {
            lock (_gate)
            {
                if (_over) return;
                try
                {
                    var frame = WindowsCaptureGrabber.Newest(() => Counted(pool.TryGetNextFrame()));
                    if (frame == null) return;
                    _newest?.Dispose();
                    _newest = frame;
                }
                catch (Exception) { _closed = true; }
                _came.Set();
            }
        }

        /// <summary>A picture that nobody takes has drawn something too.</summary>
        private Direct3D11CaptureFrame Counted(Direct3D11CaptureFrame frame)
        {
            if (frame == null) return null;
            _times++;
            if (!_saysWhat) _drawn = -1;
            else foreach (var part in frame.DirtyRegions) _drawn += (long)part.Width * part.Height;
            return frame;
        }

        public ScreenGrabResult Look(int millis, DisplayPictures pictures)
        {
            if (pictures.Fps != _fps) Pace(pictures.Fps);
            bool came, moved;
            int waited = 0;
            do
            {
                if (_closed || _watch.Changed()) return ScreenGrabResult.Lost;
                came = _came.WaitOne(Math.Min(PointerEvery, millis - waited));
                // Before Windows 10 2004 the pointer is in the picture already.
                moved = _pointer ? LookForPointer(pictures) : pictures.Point(false, 0, 0);
                waited += PointerEvery;
            }
            while (!came && !moved && waited < millis);
            if (moved) pictures.Time = MediaClock.Now;
            if (!came) return moved ? ScreenGrabResult.Frame : ScreenGrabResult.NoChange;

            Direct3D11CaptureFrame frame;
            long drawn;
            int times;
            lock (_gate) (frame, _newest, drawn, times, _drawn, _times) = (_newest, null, _drawn, _times, 0, 0);
            // The last look took this one, just before its signal.
            if (frame == null) return _closed ? ScreenGrabResult.Lost : moved ? ScreenGrabResult.Frame : ScreenGrabResult.NoChange;
            using (frame)
            {
                // The pool's pictures were made for the size it began with.
                if (frame.ContentSize != _size) return ScreenGrabResult.Lost;
                nint texture = WindowsCaptureGrabber.TextureOf(frame);
                if (texture == 0) return ScreenGrabResult.Lost;
                try { pictures.Keep(texture, WindowsCaptureGrabber.IdentityRotation, _watch.SdrWhite); }
                finally { Release(ref texture); }
                Tell(pictures, drawn, times);
                if (!moved) pictures.Time = frame.SystemRelativeTime.Ticks;
                return ScreenGrabResult.Frame;
            }
        }

        /// <summary>Says how many pictures there were since the last look, and what
        /// each of them drew.</summary>
        /// <param name="drawn">The pixels of all of them added up, or less than 0
        /// where Windows does not say. One after the other can draw the same place, so
        /// it may be more than the display has.</param>
        internal static void Tell(DisplayPictures pictures, long drawn, int times) => pictures.Drew(drawn < 0 ? drawn : drawn / times, times);

        /// <summary>True when the picture looks different for the
        /// pointer.</summary>
        private bool LookForPointer(DisplayPictures pictures)
        {
            const int Showing = 1;
            var now = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
            if (!GetCursorInfo(ref now)) return false;
            int x = now.X - _display.Left, y = now.Y - _display.Top;
            bool seen = now.Flags == Showing && x >= 0 && y >= 0 && x < _size.Width && y < _size.Height;
            if (seen == _seen && (!seen || now.Cursor == _cursor && x == _x && y == _y)) return false;
            if (seen && now.Cursor != _cursor)
            {
                _cursor = now.Cursor;
                if (CursorShape.Read(_cursor) is { } shape)
                {
                    pictures.Shape(shape.Type, shape.Width, shape.Height, shape.Width * 4, shape.HotX, shape.HotY, shape.Pixels);
                    (_hotX, _hotY) = (shape.HotX, shape.HotY);
                }
            }
            (_seen, _x, _y) = (seen, x, y);
            // Windows names the place of the tip here, and the shape's corner in a duplication.
            return pictures.Point(seen, x - _hotX, y - _hotY);
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _over = true;
                Close(_newest);
                _newest = null;
            }
            Close(_session);
            Close(_pool);
            Close(_device);
            _came.Dispose();
            Release(ref _output);
            Release(ref _factory);
        }

        /// <summary>A display or a driver that has gone can make one of these
        /// fail, and the others have to go all the same.</summary>
        private static void Close(IDisposable part)
        {
            try { part?.Dispose(); }
            catch (Exception e) { SdlDiagLog.WriteLine("REMOTE PLAY picture: " + e.Message); }
        }

        /// <summary>False while a security prompt or the lock screen has the
        /// PC. No program may open that desktop.</summary>
        private static bool DesktopIsOpen()
        {
            const uint ReadObjects = 1;
            nint desktop = OpenInputDesktop(0, false, ReadObjects);
            if (desktop != 0) CloseDesktop(desktop);
            return desktop != 0;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorInfo(ref CursorInfo info);

        [DllImport("user32.dll")]
        private static extern nint OpenInputDesktop(uint flags, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint access);

        [DllImport("user32.dll")]
        private static extern int CloseDesktop(nint desktop);
    }
}
