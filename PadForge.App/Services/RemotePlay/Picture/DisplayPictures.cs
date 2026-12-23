using System.Runtime.InteropServices;
using PadForge.Common.Input.ScreenColor;
using PadForge.Engine;
using PadForge.Engine.RemotePlay.Media;
using static PadForge.Common.Input.ScreenColor.ScreenDxgi;

namespace PadForge.Services.RemotePlay.Picture
{
    /// <summary>
    /// One display's newest picture and its pointer. The picture is kept on the
    /// device that draws and encodes, at the display's own size. A viewer who
    /// comes to a still screen gets it from there, and so does one that lost
    /// something, or that watches while Windows holds the desktop for a
    /// security prompt. Used from one thread.
    ///
    /// <para>The capture has a device of its own on the same card, and the two
    /// take turns with the kept picture. AcquireNextFrame holds its device's
    /// lock while it waits. With one device for both, an encoded picture came
    /// out 16 to 98 ms late. Sunshine has two devices as well
    /// (src/platform/windows/display_vram.cpp).</para>
    /// </summary>
    internal sealed unsafe class DisplayPictures : IDisposable
    {
        private const int FirstRetry = 20, LongestRetry = 1000; // ms

        /// <summary>The lighting takes this many small pictures a second at
        /// most (ScreenCaptureWorker.FrameMs).</summary>
        private const long SmallEvery = MediaClock.Second / 30;

        private static readonly Guid IID_IDXGIResource = new("035f3ab4-482e-4e50-b41f-8a7f8bd8960b"),
            IID_IDXGIKeyedMutex = new("9d8e1289-d7b3-465f-8126-250e349af85d");

        private readonly string _display;
        private StreamGpu _reader;
        private IDisplayCapture _capture;
        /// <summary>The display as Windows names it, and since when the lighting
        /// knows that it is read here.</summary>
        private string _reads;
        private long _readsSince;

        // The small pictures for the lighting, and whether the card makes one now.
        private readonly StreamedScreen _screen = new();
        private ScreenDownscaler _small;
        private bool _shrinks, _fresh;
        private long _smallAt;
        private long _retryAt;
        private int _retry = FirstRetry;
        private string _said;

        // The kept picture on each of the two devices, with the lock they take turns by.
        private nint _picture, _turns, _pictureThere, _turnsThere;
        private uint _width, _height, _format;
        private int _turn;
        private float _white;

        // The pointer: its two images (PictureWork.Split) and its place.
        private nint _colors, _invert;
        private int _shapeWidth, _shapeHeight, _hotX, _hotY, _x, _y;
        private bool _seen;

        /// <param name="display">The display's Windows name. Empty is the main
        /// display, and so is one that is not attached.</param>
        public DisplayPictures(string display) => _display = display;

        /// <summary>The device to encode on. Another one takes its place when
        /// the display moves to another card or the driver ends it.</summary>
        public StreamGpu Gpu { get; private set; }

        /// <summary>Draws on <see cref="Gpu"/>.</summary>
        public PictureWork Work { get; private set; }

        public bool HasPicture => _picture != 0 && !Gpu.Ended;

        /// <summary>Counts how often a capture was begun, or tried. Each time
        /// the displays may be others than before.</summary>
        public int Opens { get; private set; }

        /// <summary>Since when the PC has had no display at all, or
        /// 0.</summary>
        public long Bare { get; private set; }

        /// <summary>Since when Windows has kept the desktop to itself, for a
        /// security prompt or the lock screen, or 0.</summary>
        public long Held { get; private set; }

        /// <summary>Since when a display that is there has not given a picture,
        /// for any other reason, or 0. Its capture does not open, or nothing comes
        /// of it.</summary>
        public long Unread { get; private set; }

        /// <summary>The picture's size as the user sees the display.</summary>
        public int Width => (int)(_turn is 2 or 4 ? _height : _width);
        public int Height => (int)(_turn is 2 or 4 ? _width : _height);

        /// <summary>When the newest change was on the screen, on the media
        /// clock.</summary>
        public long Time { get; set; }

        /// <summary>Waits up to that long for a change. True when the picture
        /// or the pointer is another one now.</summary>
        public bool Look(int millis)
        {
            // The capture goes on with its own device when the driver has ended only the one that encodes.
            if (Gpu is { Ended: true }) End();
            var came = ScreenGrabResult.NoChange;
            if (_capture == null && !Open()) Thread.Sleep(millis);
            else came = _capture.Look(millis, this);
            if (came == ScreenGrabResult.Lost) End();
            Unread = _capture != null && HasPicture || (Bare | Held) != 0 ? 0 : Unread == 0 ? MediaClock.Now : Unread;
            return came == ScreenGrabResult.Frame;
        }

        private void End()
        {
            var capture = _capture;
            _capture = null;
            try { capture?.Dispose(); }
            catch (Exception e) { SdlDiagLog.WriteLine("REMOTE PLAY picture: " + e.Message); }
        }

        /// <summary>Lets go of the display until the next look, and keeps the
        /// picture. The lighting may read the display itself
        /// meanwhile.</summary>
        public void Rest()
        {
            End();
            DropSmall();
            Reads(null, 0);
            Unread = 0;
        }

        private bool Open()
        {
            if (ScreenColorSource.OffLimitsForTest) return false;
            long now = MediaClock.Now;
            if (now < _retryAt) return false;
            Opens++;
            nint adapter = 0, output = 0, factory = 0;
            try
            {
                FindOutput(_display, out adapter, out output, out var info, out factory);
                Bare = 0;
                Reads(info.Name, now);
                if (Work == null || Gpu.Ended || _reader.Ended || Gpu.Luid != StreamGpu.LuidOf(adapter))
                {
                    Drop();
                    Gpu = new StreamGpu(adapter);
                    _reader = new StreamGpu(adapter);
                    Work = new PictureWork(Gpu.Device, Gpu.Context);
                }
                _capture = Begin(output, factory, info, now);
                _screen.Held = false;
                Held = 0;
                // A new capture names the pointer's place first of all, and says nothing of one that does not show.
                _seen = false;
                return true;
            }
            catch (Exception e) when (e is ScreenGrabberWaiting or ScreenGrabberUnavailable)
            {
                if (output == 0 && Bare == 0) Bare = now;
                Held = e is ScreenGrabberUnavailable || e.HResult == E_INVALIDARG ? 0 : Held == 0 ? now : Held;
                _screen.Held = Held != 0;
                Say(e.Message);
                return false;
            }
            finally
            {
                // The next try comes soon after a mode change. While a prompt or the lock screen stays, it comes once a second.
                _retryAt = now + _retry * MediaClock.Millisecond;
                _retry = Math.Min(_retry * 2, LongestRetry);
                Release(ref output);
                Release(ref adapter);
                Release(ref factory);
            }
        }

        /// <summary>Desktop Duplication, or Windows.Graphics.Capture on a PC
        /// where that cannot run.</summary>
        private IDisplayCapture Begin(nint output, nint factory, OutputInfo info, long now)
        {
            try
            {
                var first = new DisplayDuplication(_reader, output, factory, info.Name);
                Say($"reads {info.Name}");
                return first;
            }
            catch (ScreenGrabberUnavailable e)
            {
                // The lighting has the duplication and lets go of it within a tenth of a second.
                if (e.HResult == E_INVALIDARG && now - _readsSince < MediaClock.Second)
                {
                    _retry = FirstRetry;
                    throw new ScreenGrabberWaiting(e.Message) { HResult = E_INVALIDARG };
                }
                var second = new DisplayGraphicsCapture(_reader, output, factory, info);
                Say($"reads {info.Name} through Windows.Graphics.Capture: {e.Message}");
                return second;
            }
        }

        /// <summary>Tells the lighting which display is read here, and with
        /// null that none is.</summary>
        private void Reads(string name, long now)
        {
            if (name == _reads) return;
            if (_reads != null) ScreenColorSource.Streamed(_reads, _screen, false);
            if (name != null) ScreenColorSource.Streamed(name, _screen, true);
            (_reads, _readsSince) = (name, now);
        }

        private void Say(string what)
        {
            if (what == _said) return;
            _said = what;
            SdlDiagLog.WriteLine("REMOTE PLAY picture: " + what);
        }

        // ─────────────────────────────────────────────
        //  From the capture
        // ─────────────────────────────────────────────

        /// <summary>Takes a captured picture on the capture's device.</summary>
        /// <param name="turn">DXGI_MODE_ROTATION.</param>
        /// <param name="sdrWhite">The display's SDR white in nits, used for a
        /// picture in HDR.</param>
        public void Keep(nint texture, int turn, float sdrWhite)
        {
            uint* desc = stackalloc uint[11];
            ((delegate* unmanaged[Stdcall]<nint, uint*, void>)Slot(texture, 10))(texture, desc);
            if (_picture == 0 || desc[0] != _width || desc[1] != _height || desc[4] != _format) Make(desc[0], desc[1], desc[4]);
            Take(_turnsThere);
            ((delegate* unmanaged[Stdcall]<nint, nint, nint, void>)Slot(_reader.Context, 47))(_reader.Context, _pictureThere, texture); // CopyResource
            Give(_turnsThere);
            (_turn, _white) = (turn, sdrWhite);
            _retry = FirstRetry;
            _fresh = true;
        }

        /// <summary>The pointer's place in the display's pixels. True when the
        /// picture looks different for it.</summary>
        public bool Point(bool seen, int x, int y)
        {
            bool changed = seen != _seen || seen;
            (_seen, _x, _y) = (seen, x, y);
            return changed;
        }

        /// <summary>Another pointer shape. It stays until the next one: Windows
        /// does not send it again for a pointer that hid and came back.</summary>
        public void Shape(int type, int width, int height, int pitch, int hotX, int hotY, ReadOnlySpan<byte> data)
        {
            DropShape();
            var (colors, invert, w, h) = PictureWork.Split(type, width, height, pitch, data);
            (_shapeWidth, _shapeHeight, _hotX, _hotY) = (w, h, hotX, hotY);
            if (colors != null) _colors = Gpu.Texture(w, h, FORMAT_B8G8R8A8_UNORM, StreamGpu.ShaderReads, pixels: colors);
            if (invert != null) _invert = Gpu.Texture(w, h, FORMAT_B8G8R8A8_UNORM, StreamGpu.ShaderReads, pixels: invert);
        }

        /// <summary>The kept picture for a display of this size and
        /// format.</summary>
        private void Make(uint width, uint height, uint format)
        {
            DropPicture();
            nint made = Gpu.Texture((int)width, (int)height, format, StreamGpu.ShaderDraws | StreamGpu.ShaderReads, StreamGpu.TakesTurns), shared = 0;
            try
            {
                shared = Com.Query(made, IID_IDXGIResource);
                nint handle, there;
                Com.Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(shared, 8))(shared, &handle), "GetSharedHandle");
                fixed (Guid* iid = &IID_ID3D11Texture2D)
                    Com.Check(((delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)Slot(_reader.Device, 28))(_reader.Device, handle, iid, &there), "OpenSharedResource");
                _pictureThere = there;
                _turns = Com.Query(made, IID_IDXGIKeyedMutex);
                _turnsThere = Com.Query(there, IID_IDXGIKeyedMutex);
                (_picture, made) = (made, 0);
                (_width, _height, _format) = (width, height, format);
            }
            finally
            {
                Release(ref shared);
                Release(ref made);
            }
        }

        private static void Take(nint turns)
        {
            // A timeout is no failure code here (0x102), so only 0 will do.
            int hr = ((delegate* unmanaged[Stdcall]<nint, ulong, uint, int>)Slot(turns, 8))(turns, 0, 1000);
            if (hr != 0) throw new InvalidOperationException($"AcquireSync 0x{hr:X8}");
        }

        private static void Give(nint turns) => ((delegate* unmanaged[Stdcall]<nint, ulong, int>)Slot(turns, 9))(turns, 0);

        // ─────────────────────────────────────────────
        //  To a viewer
        // ─────────────────────────────────────────────

        /// <summary>Draws the kept picture and the pointer over all of a
        /// viewer's texture.</summary>
        /// <param name="pointerSize">How many times its own size the pointer
        /// is.</param>
        public void Paint(nint target, int width, int height, float pointerSize)
        {
            Take(_turns);
            try { Work.Scene(_picture, target, width, height, width < Width || height < Height, _turn, _format == FORMAT_R16G16B16A16_FLOAT ? _white : 0); }
            finally { Give(_turns); }
            if (_seen && (_colors | _invert) != 0)
                Work.Pointer(_colors, _invert, target, width, height,
                    PictureWork.PointerPlace(_x, _y, _hotX, _hotY, _shapeWidth, _shapeHeight, (float)width / Width, pointerSize));
        }

        // ─────────────────────────────────────────────
        //  To the lighting
        // ─────────────────────────────────────────────

        /// <summary>A small picture for the lighting while that takes them. The
        /// card makes it after the viewers' pictures of this turn, and a later
        /// turn takes it, so no viewer waits for a light.</summary>
        public void Shrink()
        {
            if (!_screen.IsRead || !HasPicture)
            {
                DropSmall();
                return;
            }
            if (_shrinks)
            {
                if (_small.Finish(_turn, _white, wait: false) is not { } made) return;
                _screen.Newest = made;
                _shrinks = false;
            }
            long now = MediaClock.Now;
            if (now < _smallAt || _small != null && !_fresh) return;
            _small ??= new ScreenDownscaler(_reader.Device, _reader.Context);
            Take(_turnsThere);
            try { _shrinks = _small.Start(_pictureThere); }
            finally { Give(_turnsThere); }
            (_fresh, _smallAt) = (false, now + SmallEvery);
        }

        private void DropSmall()
        {
            if (_small == null) return;
            _small.Dispose();
            _small = null;
            _shrinks = false;
            _screen.Newest = null;
        }

        private void DropShape()
        {
            Work?.Forget();
            Release(ref _colors);
            Release(ref _invert);
        }

        private void DropPicture()
        {
            Work?.Forget();
            Release(ref _turnsThere);
            Release(ref _pictureThere);
            Release(ref _turns);
            Release(ref _picture);
        }

        private void Drop()
        {
            DropSmall();
            DropShape();
            DropPicture();
            Work?.Dispose();
            _reader?.Dispose();
            Gpu?.Dispose();
            (Work, _reader, Gpu) = (null, null, null);
        }

        public void Dispose()
        {
            Rest();
            Drop();
        }
    }
}
