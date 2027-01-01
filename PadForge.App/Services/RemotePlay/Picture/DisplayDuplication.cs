using System.Diagnostics;
using System.Runtime.InteropServices;
using PadForge.Common.Input.ScreenColor;
using PadForge.Engine.RemotePlay.Media;
using static PadForge.Common.Input.ScreenColor.ScreenDxgi;

namespace PadForge.Services.RemotePlay.Picture
{
    /// <summary>One way of reading a display. Used from one thread.</summary>
    internal interface IDisplayCapture : IDisposable
    {
        /// <summary>Waits up to that long for the display to change, and hands
        /// what changed to <paramref name="pictures"/>.</summary>
        ScreenGrabResult Look(int millis, DisplayPictures pictures);
    }

    /// <summary>
    /// One display through Desktop Duplication, for <see cref="DisplayPictures"/>.
    /// Windows hands over the picture as the card holds it, unturned, and the
    /// pointer apart from it: its place with each move, its shape when that
    /// changes. Used from one thread.
    /// </summary>
    internal sealed unsafe class DisplayDuplication : IDisplayCapture
    {
        /// <summary>DXGI_OUTDUPL_FRAME_INFO. Both times are readings of the
        /// performance counter.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct FrameInfo
        {
            public long LastPresentTime, LastMouseUpdateTime;
            public uint AccumulatedFrames;
            public int RectsCoalesced, ProtectedContentMaskedOut, PointerX, PointerY, PointerVisible;
            public uint MetadataSize, PointerShapeSize;
        }

        /// <summary>DXGI_OUTDUPL_POINTER_SHAPE_INFO.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct ShapeInfo { public int Type, Width, Height, Pitch, HotX, HotY; }

        /// <summary>RECT, and DXGI_OUTDUPL_MOVE_RECT with the place that the
        /// pixels came from in front of it.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct Part
        {
            public int Left, Top, Right, Bottom;
            public readonly long Pixels => (long)(Right - Left) * (Bottom - Top);
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct MovedPart { public int FromX, FromY; public Part To; }

        private readonly int _turn;
        private readonly ScreenModeWatch _watch;
        private nint _duplication, _output, _factory;
        private bool _any;
        private byte[] _parts = new byte[1024];

        /// <param name="reader">The device that does nothing else.</param>
        /// <param name="output">The display. This class keeps its own
        /// reference to it and to the factory it was found with.</param>
        /// <exception cref="ScreenGrabberWaiting">Windows holds the desktop
        /// for now.</exception>
        /// <exception cref="ScreenGrabberUnavailable">It cannot run on this
        /// PC.</exception>
        public DisplayDuplication(StreamGpu reader, nint output, nint factory, string name)
        {
            bool hdr = IsHdr(output);
            int hr = Duplicate(output, reader.Device, hdr, out _duplication);
            if (_duplication == 0) throw Refused(name, hr);
            Marshal.AddRef(_output = output);
            Marshal.AddRef(_factory = factory);
            _turn = RotationOf(_duplication);
            _watch = new ScreenModeWatch(hdr, hdr ? SdrWhiteNits(name) : 0, () => IsCurrent(_factory), () => IsHdr(_output),
                () => SdrWhiteNits(name), () => Environment.TickCount64);
        }

        public ScreenGrabResult Look(int millis, DisplayPictures pictures)
        {
            if (_watch.Changed()) return ScreenGrabResult.Lost;
            FrameInfo info;
            nint resource = 0;
            int hr = ((delegate* unmanaged[Stdcall]<nint, uint, FrameInfo*, nint*, int>)Slot(_duplication, 8))(_duplication, (uint)millis, &info, &resource); // AcquireNextFrame
            if (hr == ERROR_WAIT_TIMEOUT) return ScreenGrabResult.NoChange;
            if (hr != 0) return ScreenGrabResult.Lost;
            try
            {
                bool changed = false;
                // The first picture counts whatever its time says. After it, one without a present time only moved the pointer.
                if (resource != 0 && (!_any || info.LastPresentTime != 0))
                {
                    nint texture = Com.Query(resource, IID_ID3D11Texture2D);
                    if (texture == 0) return ScreenGrabResult.Lost;
                    try { pictures.Keep(texture, _turn, _watch.SdrWhite); }
                    finally { Release(ref texture); }
                    pictures.Drew(Drawn(info.MetadataSize), (int)info.AccumulatedFrames);
                    changed = _any = true;
                }
                if (info.PointerShapeSize != 0) TakeShape(info.PointerShapeSize, pictures);
                if (info.LastMouseUpdateTime != 0) changed |= pictures.Point(info.PointerVisible != 0, info.PointerX, info.PointerY);
                if (!changed) return ScreenGrabResult.NoChange;
                long last = Math.Max(info.LastPresentTime, info.LastMouseUpdateTime);
                pictures.Time = last == 0 ? MediaClock.Now : Stopwatch.GetElapsedTime(0, last).Ticks;
                return ScreenGrabResult.Frame;
            }
            finally
            {
                // The next change is collected only after this.
                Release(ref resource);
                ((delegate* unmanaged[Stdcall]<nint, int>)Slot(_duplication, 14))(_duplication); // ReleaseFrame
            }
        }

        /// <summary>How many pixels were drawn since the last frame, or moved to
        /// another place, or -1 when Windows does not say.</summary>
        private long Drawn(uint size)
        {
            if (size == 0) return -1;
            if (_parts.Length < size) _parts = new byte[size];
            long pixels = 0;
            fixed (byte* p = _parts)
            {
                uint bytes;
                if (((delegate* unmanaged[Stdcall]<nint, uint, void*, uint*, int>)Slot(_duplication, 10))(_duplication, size, p, &bytes) != 0) return -1; // GetFrameMoveRects
                for (int i = 0; i < bytes / sizeof(MovedPart); i++) pixels += ((MovedPart*)p)[i].To.Pixels;
                if (((delegate* unmanaged[Stdcall]<nint, uint, void*, uint*, int>)Slot(_duplication, 9))(_duplication, size, p, &bytes) != 0) return -1; // GetFrameDirtyRects
                for (int i = 0; i < bytes / sizeof(Part); i++) pixels += ((Part*)p)[i].Pixels;
            }
            return pixels;
        }

        private void TakeShape(uint size, DisplayPictures pictures)
        {
            byte[] data = new byte[size];
            uint needed;
            ShapeInfo shape;
            int hr;
            fixed (byte* p = data)
                hr = ((delegate* unmanaged[Stdcall]<nint, uint, void*, uint*, ShapeInfo*, int>)Slot(_duplication, 11))(_duplication, size, p, &needed, &shape); // GetFramePointerShape
            if (hr == 0) pictures.Shape(shape.Type, shape.Width, shape.Height, shape.Pitch, shape.HotX, shape.HotY, data);
        }

        public void Dispose()
        {
            Release(ref _duplication);
            Release(ref _output);
            Release(ref _factory);
        }
    }
}
