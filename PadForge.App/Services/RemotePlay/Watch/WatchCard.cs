using System.Runtime.InteropServices;
using PadForge.Services.RemotePlay.Picture;
using static PadForge.Common.Input.ScreenColor.ScreenDxgi;
using static PadForge.Services.RemotePlay.Picture.Com;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>
    /// What a watch has on one graphics card: the device, three pictures, and
    /// the swap chain that shows them in the window. One picture is on the
    /// screen, one waits for the display, and one is being decoded.
    ///
    /// <para>The swap chain is of the flip model and presents without an
    /// interval. The display takes the newest picture at each refresh, nothing
    /// tears, and no call waits (Moonlight's
    /// app/streaming/video/ffmpeg-renderers/d3d11va.cpp).</para>
    /// </summary>
    internal sealed unsafe class WatchCard : IDisposable
    {
        private static readonly Guid
            IID_IDXGIFactory2 = new("50c83a1c-e072-4c48-87b0-3630fa36a6d0"),
            IID_IDXGIDevice2 = new("05008617-fbfd-4051-a790-144884b4f6a9");

        private readonly PictureWork _work;
        private WatchPicture _shown = new(), _next = new();
        private nint _signals, _chain, _back;
        private int _width, _height;
        private (int, int, bool) _drawn;
        /// <summary>The swap chain has the form for HDR, and it takes the numbers
        /// of such a picture as they are.</summary>
        private bool _hdr, _asIs;
        /// <summary>What the display has heard of the stream's light.</summary>
        private PictureLight _light;

        public StreamGpu Gpu { get; }

        public nint Window { get; }

        /// <summary>The picture that is being decoded.</summary>
        public WatchPicture Coming { get; private set; } = new();

        /// <summary>A picture is in the window.</summary>
        public bool Shows => _back != 0;

        /// <summary>The size of the picture that is on the screen.</summary>
        public (int Width, int Height) Size => (_shown.Width, _shown.Height);

        /// <summary>The picture that is on the screen came in HDR.</summary>
        public bool CameInHdr => _shown.Colors.Pq;

        /// <summary>The display shows HDR, and the user wants it. A picture in HDR
        /// goes there as it is then, and as an ordinary one otherwise. It counts
        /// from the next <see cref="Draw"/> on.</summary>
        public bool Hdr { get; set; }

        /// <summary>What the next <see cref="Present"/> shows.</summary>
        internal nint Back => _back;

        /// <summary>The window takes the numbers of an HDR picture as they
        /// are.</summary>
        internal bool TakesHdr => _asIs;

        /// <summary>Where the picture was drawn last.</summary>
        internal (int X, int Y, int Width, int Height) At { get; private set; }

        /// <param name="gpu">Belongs to this class from here on.</param>
        public WatchCard(StreamGpu gpu, nint window)
        {
            (Gpu, Window) = (gpu, window);
            try { _work = new PictureWork(gpu.Device, gpu.Context); }
            catch
            {
                Dispose();
                throw;
            }
            _signals = Query(gpu.Device, IID_IDXGIDevice2);
        }

        /// <summary>Sets the event when the card has done everything it was
        /// given so far. The decoder hands a picture over before
        /// that.</summary>
        public void Signal(ManualResetEvent done)
        {
            done.Reset();
            if (_signals == 0 || ((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(_signals, 16))(_signals, done.SafeWaitHandle.DangerousGetHandle()) < 0) done.Set(); // EnqueueSetEvent
        }

        /// <summary>The picture that was decoded waits for the display now, and
        /// one that did before is left out.</summary>
        public void Keep() => (_next, Coming) = (Coming, _next);

        /// <summary>The picture that waits goes to the display.</summary>
        public void Show(int width, int height, bool fill)
        {
            (_shown, _next) = (_next, _shown);
            Draw(width, height, fill);
            Present();
        }

        /// <summary>Draws the picture that is on the screen, at the window's
        /// size.</summary>
        /// <param name="fill">It covers the window. What does not fit is cut
        /// off.</param>
        public void Draw(int width, int height, bool fill)
        {
            const int Least = 8; // the least a swap chain takes, for a window that has no size yet
            Fit(Math.Max(width, Least), Math.Max(height, Least), Hdr && CameInHdr);
            var drawn = (_shown.Width, _shown.Height, _shown.Ten);
            if (_drawn != drawn) _work.Forget(); // the pictures' textures are new ones
            _drawn = drawn;
            At = Place(_shown.Width, _shown.Height, _width, _height, fill);
            _work.Watched(_shown, _asIs, _back, _width, _height, At);
        }

        public void Present() => Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, int>)Slot(_chain, 8))(_chain, 0, 0), "Present");

        /// <summary>Where a picture goes in a window: in the middle, as large as
        /// it fits, or as large as the window needs to be covered. The other PC
        /// makes its picture for this window, but with even sides. One that lacks
        /// a pixel or two for that keeps its size, because enlarging it would
        /// blur all of it.</summary>
        internal static (int X, int Y, int Width, int Height) Place(int pictureWidth, int pictureHeight, int width, int height, bool fill)
        {
            double across = width / (double)pictureWidth, down = height / (double)pictureHeight, scale = fill ? Math.Max(across, down) : Math.Min(across, down);
            if (scale >= 1 && (scale - 1) * Math.Min(pictureWidth, pictureHeight) <= 2) scale = 1;
            var (w, h) = ((int)Math.Round(pictureWidth * scale), (int)Math.Round(pictureHeight * scale));
            return ((width - w) / 2, (height - h) / 2, w, h);
        }

        /// <summary>The picture on the screen in a smaller size, as BGRA and in
        /// ordinary color. It waits until the card has drawn it.</summary>
        public (uint[] Pixels, int Width, int Height) Small(int widest)
        {
            const uint Staging = 3, ProcessorReads = 0x20000;
            int width = Math.Min(widest, _shown.Width), height = Math.Max(1, width * _shown.Height / _shown.Width);
            nint small = 0, copy = 0;
            try
            {
                small = Gpu.Texture(width, height, FORMAT_B8G8R8A8_UNORM, StreamGpu.ShaderDraws);
                copy = Gpu.Texture(width, height, FORMAT_B8G8R8A8_UNORM, 0, usage: Staging, access: ProcessorReads);
                _work.Watched(_shown, false, small, width, height, (0, 0, width, height));
                Gpu.Copy(small, copy);
                Check(Gpu.Map(copy, StreamGpu.MapRead, 0, out var mapped), "Map");
                var pixels = new uint[width * height];
                for (int y = 0; y < height; y++) MemoryMarshal.Cast<byte, uint>(mapped.Row(y, width * 4)).CopyTo(pixels.AsSpan(y * width));
                Gpu.Unmap(copy);
                return (pixels, width, height);
            }
            finally
            {
                _work.Forget();
                Release(ref copy);
                Release(ref small);
            }
        }

        // ─────────────────────────────────────────────
        //  The swap chain
        // ─────────────────────────────────────────────

        /// <param name="hdr">The form for HDR. The swap chain takes it on and
        /// leaves it again with other buffers, and what the window shows stays
        /// until the next <see cref="Present"/>.</param>
        private void Fit(int width, int height, bool hdr)
        {
            if ((width, height, hdr) == (_width, _height, _hdr))
            {
                if (_asIs && _light != _shown.Light) GlassForm.Tell(_chain, _light = _shown.Light);
                return;
            }
            bool isNew = _chain == 0;
            if (isNew) Make(width, height);
            if (!isNew || hdr)
            {
                LetGo();
                uint format = hdr == _hdr ? 0 : hdr ? GlassForm.FormatHdr : FORMAT_B8G8R8A8_UNORM; // 0 keeps it
                Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, uint, uint, int>)Slot(_chain, 13))(_chain, 0, (uint)width, (uint)height, format, 0), "ResizeBuffers");
            }
            if (hdr != _hdr) (_hdr, _asIs) = (hdr, GlassForm.Set(_chain, hdr, _light = _shown.Light));
            Guid iid = IID_ID3D11Texture2D;
            nint back;
            Check(((delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)Slot(_chain, 9))(_chain, 0, &iid, &back), "GetBuffer");
            (_back, _width, _height) = (back, width, height);
        }

        private void Make(int width, int height)
        {
            const uint RenderTarget = 0x20; // DXGI_USAGE_RENDER_TARGET_OUTPUT
            const uint Buffers = 5;         // three starve AMD's cards (Moonlight's d3d11va.cpp)
            const uint Stretches = 0, FlipDiscard = 4, IgnoresAlpha = 3;
            const uint NoWindowChanges = 1; // Alt and Enter do nothing of DXGI's
            nint device = Query(Gpu.Device, IID_IDXGIDevice), adapter = 0, factory = 0;
            try
            {
                Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(device, 7))(device, &adapter), "IDXGIDevice::GetAdapter");
                Guid iid = IID_IDXGIFactory2;
                Check(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(adapter, 6))(adapter, &iid, &factory), "IDXGIAdapter::GetParent");
                // DXGI_SWAP_CHAIN_DESC1: size, format, no stereo, one sample, use, buffers, then how it fills the window.
                uint* desc = stackalloc uint[12] { (uint)width, (uint)height, FORMAT_B8G8R8A8_UNORM, 0, 1, 0, RenderTarget, Buffers, Stretches, FlipDiscard, IgnoresAlpha, 0 };
                nint chain;
                Check(((delegate* unmanaged[Stdcall]<nint, nint, nint, uint*, nint, nint, nint*, int>)Slot(factory, 15))(factory, Gpu.Device, Window, desc, 0, 0, &chain), "CreateSwapChainForHwnd");
                _chain = chain;
                ((delegate* unmanaged[Stdcall]<nint, nint, uint, int>)Slot(factory, 8))(factory, Window, NoWindowChanges);
            }
            finally
            {
                Release(ref factory);
                Release(ref adapter);
                Release(ref device);
            }
        }

        /// <summary>Nothing may hold the back buffer when the swap chain changes
        /// its size or goes. The card lets go with the flush.</summary>
        private void LetGo()
        {
            _work.Forget();
            Release(ref _back);
            _width = _height = 0;
            ((delegate* unmanaged[Stdcall]<nint, void>)Slot(Gpu.Context, 110))(Gpu.Context); // ClearState
            Gpu.Flush();
        }

        /// <summary>The window is free for another swap chain after
        /// this.</summary>
        public void Dispose()
        {
            if (_chain != 0)
            {
                LetGo();
                Release(ref _chain);
                Gpu.Flush();
            }
            _work?.Dispose();
            _shown.Dispose();
            _next.Dispose();
            Coming.Dispose();
            Release(ref _signals);
            Gpu.Dispose();
        }
    }
}
