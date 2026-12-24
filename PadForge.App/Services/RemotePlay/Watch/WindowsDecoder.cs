using System.Runtime.InteropServices;
using PadForge.Engine;
using PadForge.Services.RemotePlay.Picture;
using static PadForge.Common.Input.ScreenColor.ScreenDxgi;
using static PadForge.Services.RemotePlay.Picture.Com;
using static PadForge.Services.RemotePlay.Picture.MediaFoundation;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>An H.264 decoder of one stream. It is used from one
    /// thread.</summary>
    internal interface IPictureDecoder : IDisposable
    {
        /// <summary>Decodes the stream's next picture into one that stays. The
        /// first has to be a key frame. False when none came out for
        /// it.</summary>
        /// <exception cref="NotSupportedException">The graphics card has no
        /// decoder for a picture of this size.</exception>
        bool Decode(ReadOnlySpan<byte> bytes, WatchPicture into);
    }

    /// <summary>Opens a decoder. When it cannot, it throws.</summary>
    /// <param name="processor">The processor decodes and not the graphics
    /// card.</param>
    internal delegate IPictureDecoder DecoderMaker(StreamGpu gpu, bool processor);

    /// <summary>
    /// The H.264 decoder that comes with Windows, the only one every PC has. It
    /// works on any vendor's graphics card, and without one on the processor.
    /// The order of the calls is that of Firefox
    /// (dom/media/platforms/wmf/MFTDecoder.cpp and WMFVideoMFTManager.cpp).
    ///
    /// <para>A picture is copied as soon as it is out. Some drivers of
    /// NVIDIA's, AMD's and Intel's show wrong colors or crash when a shader
    /// reads the decoder's own textures (Chromium's gpu_driver_bug_list.json,
    /// 185, 321 and 339), and the decoder waits for each texture to come
    /// back.</para>
    /// </summary>
    internal sealed unsafe class WindowsDecoder : IPictureDecoder
    {
        private static readonly Guid
            IID_ID3D11VideoDevice = new("10EC4D5B-975A-4689-B9E4-D0AAC30FE333"),
            H264Profile = new("1b81be68-a0c7-11d3-b984-00c04f2e73c5"); // D3D11_DECODER_PROFILE_H264_VLD_NOFGT

        private readonly StreamGpu _gpu;
        private readonly bool _processor;
        private nint _transform, _manager, _memory, _outcome, _staging;
        /// <summary>The picture's size, and how it lies in the processor's
        /// memory: bytes in a row, and rows until the colors begin.</summary>
        private int _width, _height, _stride, _rows;
        private PictureColors _colors;
        /// <summary>The least room a buffer has that goes in.</summary>
        private readonly uint _least;
        private long _number;

        public WindowsDecoder(StreamGpu gpu, bool processor)
        {
            (_gpu, _processor) = (gpu, processor);
            try
            {
                _transform = OwnDecoder();
                nint made;
                Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(_transform, 8))(_transform, &made), "IMFTransform::GetAttributes");
                Set(made, LowLatency, 1); // it holds ten pictures back without
                Release(ref made);
                if (!processor) _manager = UseCard(_transform, gpu);
                made = TypeOf(H264); // the stream's own header says the size
                int hr = ((delegate* unmanaged[Stdcall]<nint, uint, nint, uint, int>)Slot(_transform, 15))(_transform, 0, made, 0);
                Release(ref made);
                Check(hr, "SetInputType");
                TakeType();
                _least = LeastInput(_transform);
                Ahead(() => Check(Message(_transform, BeginStreaming), "BEGIN_STREAMING"));
                Check(Message(_transform, StartOfStream), "START_OF_STREAM");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>Starts the decoder ahead of other programs. The first time in
        /// a process Windows' decoder moves the thread that starts it to every
        /// processor, one after another. Where a thread of another program has a
        /// higher priority and never rests, this one waits for that processor.
        /// Beside a remote desktop server the first picture came up to six
        /// seconds late.</summary>
        internal static void Ahead(Action start)
        {
            const int TimeCritical = 15; // THREAD_PRIORITY_TIME_CRITICAL
            nint thread = GetCurrentThread();
            int own = GetThreadPriority(thread);
            SetThreadPriority(thread, TimeCritical);
            try { start(); }
            finally { SetThreadPriority(thread, own); }
        }

        public bool Decode(ReadOnlySpan<byte> bytes, WatchPicture into)
        {
            const int NeedsMore = unchecked((int)0xC00D6D72), StreamChange = unchecked((int)0xC00D6D61);
            // It names another size once or twice before the picture. And in the
            // first microseconds after it was opened it says at times that it
            // needs more, although it has all of the picture. It gives it when
            // it is asked again.
            const int MostTurns = 100;
            Give(bytes);
            bool came = false;
            for (int turn = 0; turn < MostTurns; turn++)
            {
                if (_memory != 0) SetLength(_memory, 0); // it refuses one that still holds a picture
                var output = new MftOutput { Sample = _outcome };
                uint status;
                int hr = ((delegate* unmanaged[Stdcall]<nint, uint, uint, MftOutput*, uint*, int>)Slot(_transform, 25))(_transform, 0, 1, &output, &status);
                Release(ref output.Events);
                if (hr == NeedsMore)
                {
                    if (came) return true;
                    Thread.Yield();
                    continue;
                }
                if (hr == StreamChange)
                {
                    TakeType();
                    SdlDiagLog.WriteLine($"REMOTE PLAY decoder: on the {(_processor ? "processor" : "graphics card")}, {_width}x{_height}");
                    continue;
                }
                Check(hr, "ProcessOutput");
                if (output.Sample == 0) continue; // some say a picture is there and give none
                try { Keep(output.Sample, into); }
                finally { if (output.Sample != _outcome) Release(ref output.Sample); }
                came = true;
            }
            return came;
        }

        private void Give(ReadOnlySpan<byte> bytes)
        {
            const int AnyFps = 60; // they come out in the order they went in, whatever their times are
            Check(MFCreateMemoryBuffer(Math.Max((uint)bytes.Length, _least), out nint buffer), "MFCreateMemoryBuffer");
            nint sample = 0;
            try
            {
                bytes.CopyTo(Lock(buffer, room: true));
                Unlock(buffer);
                SetLength(buffer, (uint)bytes.Length);
                sample = Sample(buffer, ++_number, AnyFps);
                Check(((delegate* unmanaged[Stdcall]<nint, uint, nint, uint, int>)Slot(_transform, 24))(_transform, 0, sample, 0), "ProcessInput");
            }
            finally
            {
                Release(ref sample);
                Release(ref buffer);
            }
        }

        /// <summary>Takes the decoder's NV12 and what the stream's header says of
        /// it. Before the first picture that is a stand-in.</summary>
        private void TakeType()
        {
            const uint BringsSamples = 0x100 | 0x200, Matrix601 = 2, Whole = 1; // MFT_OUTPUT_STREAM_PROVIDES_SAMPLES or CAN_PROVIDE_SAMPLES
            nint type = 0;
            try
            {
                for (uint n = 0; type == 0; n++)
                {
                    Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, int>)Slot(_transform, 14))(_transform, 0, n, &type), "GetOutputAvailableType");
                    if (Id(type, SubType) != Nv12) Release(ref type);
                }
                (_width, _rows) = Pair(type, FrameSize);
                if (!_processor && !CardDecodes(_width, _rows)) throw new NotSupportedException($"the graphics card has no decoder for {_width}x{_rows}");
                Check(((delegate* unmanaged[Stdcall]<nint, uint, nint, uint, int>)Slot(_transform, 16))(_transform, 0, type, 0), "SetOutputType");
                _height = _rows;
                _stride = Number(type, DefaultStride) is not 0 and var stride ? (int)stride : _width;
                // H.264 works in squares of 16. This is the part that is the picture (MFVideoArea: a place, then a size).
                if (Bytes(type, DisplayAperture) is { Length: 16 } part) (_width, _height) = (BitConverter.ToInt32(part, 8), BitConverter.ToInt32(part, 12));
                _colors = (Number(type, YuvMatrix) == Matrix601 ? PictureColors.Bt601 : PictureColors.Bt709) with { Whole = Number(type, NominalRange) == Whole };
            }
            finally { Release(ref type); }

            Release(ref _outcome);
            Release(ref _memory);
            Release(ref _staging);
            var output = OutputOf(_transform);
            if ((output.Flags & BringsSamples) != 0) return;
            Check(MFCreateMemoryBuffer(output.Size, out _memory), "MFCreateMemoryBuffer");
            _outcome = Sample(_memory, 0, 1);
        }

        /// <summary>D3D11_VIDEO_DECODER_DESC.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct DecoderDesc { public Guid Profile; public int Width, Height; public uint Format; }

        /// <summary>Whether the card decodes pictures of a size. Making a decoder
        /// shows it (CanCreateDecoder in Firefox's DXVA2Manager.cpp). Windows'
        /// decoder reports no error when the card refuses. It gives nothing for
        /// eight pictures, and wrong ones after that until the next key
        /// frame.</summary>
        private bool CardDecodes(int width, int height)
        {
            nint video = Query(_gpu.Device, IID_ID3D11VideoDevice), decoder = 0;
            if (video == 0) return false;
            var desc = new DecoderDesc { Profile = H264Profile, Width = width, Height = height, Format = StreamGpu.FormatNv12 };
            byte* config = stackalloc byte[100]; // D3D11_VIDEO_DECODER_CONFIG
            bool made = ((delegate* unmanaged[Stdcall]<nint, DecoderDesc*, uint, byte*, int>)Slot(video, 15))(video, &desc, 0, config) >= 0 // GetVideoDecoderConfig
                && ((delegate* unmanaged[Stdcall]<nint, DecoderDesc*, byte*, nint*, int>)Slot(video, 3))(video, &desc, config, &decoder) >= 0; // CreateVideoDecoder
            Release(ref decoder);
            Release(ref video);
            return made;
        }

        private void Keep(nint sample, WatchPicture into)
        {
            into.Fit(_gpu, _width, _height, _colors);
            nint buffer;
            Check(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(sample, 40))(sample, 0, &buffer), "GetBufferByIndex");
            nint surface = Query(buffer, IID_IMFDXGIBuffer), texture = 0;
            try
            {
                if (surface == 0) Upload(buffer, into.Texture);
                else
                {
                    Guid iid = IID_ID3D11Texture2D;
                    uint slice;
                    Check(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(surface, 3))(surface, &iid, &texture), "IMFDXGIBuffer::GetResource");
                    Check(((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(surface, 4))(surface, &slice), "GetSubresourceIndex");
                    uint* part = stackalloc uint[6] { 0, 0, 0, (uint)_width, (uint)_height, 1 }; // D3D11_BOX: left, top, front, right, bottom, back
                    ((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, uint, nint, uint, uint*, void>)Slot(_gpu.Context, 46))(
                        _gpu.Context, into.Texture, 0, 0, 0, 0, texture, slice, part); // CopySubresourceRegion
                }
            }
            finally
            {
                Release(ref texture);
                Release(ref surface);
                Release(ref buffer);
            }
        }

        /// <summary>A picture out of the processor's memory. It goes over a
        /// texture that both sides reach, because some of NVIDIA's drivers of
        /// 2025 fail to write memory straight into an NV12 one
        /// (gpu_driver_bug_list.json, 453 and 454).</summary>
        private void Upload(nint buffer, nint texture)
        {
            const uint Staging = 3, ProcessorWrites = 0x10000;
            if (_staging == 0) _staging = _gpu.Texture(_width, _height, StreamGpu.FormatNv12, 0, usage: Staging, access: ProcessorWrites);
            ReadOnlySpan<byte> picture = Lock(buffer);
            try
            {
                Check(_gpu.Map(_staging, StreamGpu.MapWrite, 0, out var mapped), "Map");
                try
                {
                    for (int y = 0; y < _height * 3 / 2; y++) picture.Slice((y < _height ? y : _rows + y - _height) * _stride, _width).CopyTo(mapped.Row(y, _width));
                }
                finally { _gpu.Unmap(_staging); }
            }
            finally { Unlock(buffer); }
            _gpu.Copy(_staging, texture);
        }

        public void Dispose()
        {
            if (_transform != 0) Message(_transform, EndStreaming);
            if (_manager != 0) Message(_transform, SetD3DManager);
            Release(ref _transform);
            Release(ref _manager);
            Release(ref _outcome);
            Release(ref _memory);
            Release(ref _staging);
        }

        [DllImport("kernel32.dll")]
        private static extern nint GetCurrentThread();

        [DllImport("kernel32.dll")]
        private static extern int GetThreadPriority(nint thread);

        [DllImport("kernel32.dll")]
        private static extern bool SetThreadPriority(nint thread, int priority);
    }
}
