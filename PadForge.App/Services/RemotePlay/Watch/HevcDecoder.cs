using System.Buffers.Binary;
using System.Runtime.InteropServices;
using PadForge.Engine;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay.Picture;
using static PadForge.Common.Input.ScreenColor.ScreenDxgi;
using static PadForge.Services.RemotePlay.Picture.Com;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>D3D11_VIDEO_DECODER_DESC.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct DecoderDesc { public Guid Profile; public int Width, Height; public uint Format; }

    /// <summary>
    /// The graphics card's HEVC decoder, straight through Direct3D 11. Windows
    /// has one of its own only on a PC whose user installed an extension, and
    /// the card's driver needs none. It takes the slices of a picture and what
    /// <see cref="HevcStream"/> read of them. The order of the calls is that of
    /// FFmpeg (libavcodec/dxva2.c and dxva2_hevc.c) and Chromium
    /// (media/gpu/windows/d3d11_video_decoder_wrapper.cc).
    ///
    /// <para>No picture overtakes another in this stream
    /// (<see cref="HevcHeaders.Complete"/>), so each one is copied as soon as it
    /// is decoded.</para>
    /// </summary>
    internal sealed unsafe class HevcDecoder : IPictureDecoder
    {
        internal static readonly Guid IID_ID3D11VideoDevice = new("10EC4D5B-975A-4689-B9E4-D0AAC30FE333");

        private static readonly Guid
            IID_ID3D11VideoContext = new("61F21C45-3C0E-4a74-9CEA-67100D9AD5E4"),
            Main = new("5b11d51b-2f4c-4452-bcc3-09f2a1160cc0"), // D3D11_DECODER_PROFILE_HEVC_VLD_MAIN
            NotEncrypted = new("1b81bed0-a0c7-11d3-b984-00c04f2e73c5"); // DXVA_NoEncrypt

        /// <summary>D3D11_VIDEO_DECODER_CONFIG: what is encrypted and how, then
        /// how the slices come, and in the last two halves of a number the
        /// surfaces needed at least and what is special.</summary>
        internal const int ConfigSize = 100;
        private const int Slices = 48, LeastSurfaces = 96, Special = 98;

        /// <summary>D3D11_VIDEO_DECODER_BUFFER_TYPE.</summary>
        private const uint PictureParameters = 0, Matrix = 4, SliceControl = 5, Stream = 6;

        /// <summary>The most usual stream: 1080 lines, which are coded as 1088, from
        /// an encoder that keeps one picture.</summary>
        internal static readonly (int Width, int Height, int Surfaces) Usual = (1920, 1088, 3);

        private readonly StreamGpu _gpu;
        private readonly Action<int, int, int> _open;
        private readonly HevcStream _stream = new();
        private nint _video, _context, _decoder;
        private (int Width, int Height) _size;
        /// <summary>One texture with a slice for each surface, or one texture for
        /// each. A view stands for a surface.</summary>
        private nint[] _textures = [], _views = [];
        /// <summary>The log has what is open now.</summary>
        private bool _said;

        /// <summary>Opens the card's decoder for <see cref="Usual"/>, so that the
        /// first picture finds it open. A stream of another size opens it
        /// again.</summary>
        /// <param name="open">Opens it for a size with so many surfaces, in a
        /// test.</param>
        public HevcDecoder(StreamGpu gpu, Action<int, int, int> open = null)
        {
            (_gpu, _open) = (gpu, open ?? Open);
            _video = Query(gpu.Device, IID_ID3D11VideoDevice);
            _context = Query(gpu.Context, IID_ID3D11VideoContext);
            if (_video == 0 || _context == 0)
            {
                Dispose();
                throw new NotSupportedException("the graphics card decodes no video");
            }
            try { _open(Usual.Width, Usual.Height, Usual.Surfaces); }
            catch (Exception) { LetGo(); } // the stream's own size may open all the same, and says why when it does not
        }

        /// <summary>The largest picture in HEVC that the card decodes, and whether it
        /// takes that turned by 90 degrees too. Nothing when it decodes none, and
        /// nothing for a driver that crashes at it (<see cref="Fails"/>).</summary>
        public static LinkCodec Most(StreamGpu gpu)
        {
            nint video = Fails(gpu.Card) ? 0 : Query(gpu.Device, IID_ID3D11VideoDevice);
            if (video == 0) return default;
            try
            {
                if (Knows(video))
                    foreach (var (width, height) in (ReadOnlySpan<(int, int)>)[(8192, 8192), (8192, 4352), (7680, 4320), (4096, 4096), (4096, 2304), (3840, 2160), (2560, 1600), (1920, 1200), (1920, 1088)])
                        if (Configs(video, width, height) > 0) return new(PictureCodec.Hevc, width, height) { AsIs = Configs(video, height, width) == 0 };
                return default;
            }
            finally { Release(ref video); }
        }

        /// <summary>For the log.</summary>
        /// <param name="most">What <see cref="Most"/> says of the card.</param>
        internal static string Takes((uint Maker, uint Model, Version Driver) card, LinkCodec most)
            => most.Width > 0 ? $"the graphics card takes HEVC up to {most.Width}x{most.Height}"
                : Fails(card) ? $"the graphics card's driver {card.Driver} crashes at HEVC, so it gets none" : "the graphics card takes no HEVC";

        /// <summary>Drivers whose decoder crashed (Chromium's
        /// gpu/config/gpu_driver_bug_list.json: 328, 353, 354, 420 and
        /// 465).</summary>
        internal static bool Fails((uint Maker, uint Model, Version Driver) card) => card.Maker switch
        {
            // The last five digits are NVIDIA's own number, 451.48 for one.
            StreamGpu.Nvidia => card.Driver.Build % 10 * 10000 + card.Driver.Revision < 45148,
            StreamGpu.Amd => card.Model == 0x98E4 && card.Driver.Major is >= 24 and <= 27,
            StreamGpu.Intel => card.Driver >= new Version(20, 19, 15, 4284) && card.Driver <= new Version(20, 19, 15, 5172)
                || card.Model == 0x8A56 && card.Driver.Major is 26 or 27
                || card.Model is 0x9A49 or 0x9A78 && card.Driver == new Version(27, 20, 100, 8439),
            _ => false,
        };

        /// <summary>Intel's Meteor Lake and Arrow Lake showed wrong blocks for a
        /// while when all surfaces were in one texture (450 in the same
        /// list).</summary>
        internal static bool BreaksInOneTexture((uint Maker, uint Model, Version Driver) card)
            => card.Maker == StreamGpu.Intel && (card.Model & 0xFF00) is 0x7D00 or 0xB600 && card.Driver >= new Version(32, 0, 101, 6079) && card.Driver <= new Version(32, 0, 101, 6971);

        private static bool Knows(nint video)
        {
            Guid main = Main, profile;
            uint count = ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(video, 11))(video); // GetVideoDecoderProfileCount
            for (uint i = 0; i < count; i++)
            {
                if (((delegate* unmanaged[Stdcall]<nint, uint, Guid*, int>)Slot(video, 12))(video, i, &profile) < 0 || profile != Main) continue; // GetVideoDecoderProfile
                int takes = 0;
                return ((delegate* unmanaged[Stdcall]<nint, Guid*, uint, int*, int>)Slot(video, 13))(video, &main, StreamGpu.FormatNv12, &takes) >= 0 && takes != 0; // CheckVideoDecoderFormat
            }
            return false;
        }

        private static DecoderDesc DescOf(int width, int height) => new() { Profile = Main, Width = width, Height = height, Format = StreamGpu.FormatNv12 };

        /// <summary>The ways in which the card decodes that size.</summary>
        private static uint Configs(nint video, int width, int height)
        {
            var desc = DescOf(width, height);
            uint count;
            return ((delegate* unmanaged[Stdcall]<nint, DecoderDesc*, uint*, int>)Slot(video, 14))(video, &desc, &count) < 0 ? 0 : count; // GetVideoDecoderConfigCount
        }

        /// <summary>How the card decodes that size (D3D11_VIDEO_DECODER_CONFIG),
        /// or null when it has no way that fits. It has to take the slices as they
        /// are, and it need not be able to decrypt them.</summary>
        internal static byte[] Choose(nint video, int width, int height)
        {
            var desc = DescOf(width, height);
            byte* next = stackalloc byte[ConfigSize];
            byte[] found = null;
            for (uint i = 0, count = Configs(video, width, height); i < count; i++)
            {
                if (((delegate* unmanaged[Stdcall]<nint, DecoderDesc*, uint, byte*, int>)Slot(video, 15))(video, &desc, i, next) < 0 || *(uint*)(next + Slices) != 1) continue; // GetVideoDecoderConfig
                bool plain = *(Guid*)next == NotEncrypted;
                if (found == null || plain) found = new ReadOnlySpan<byte>(next, ConfigSize).ToArray();
                if (plain) break;
            }
            return found;
        }

        /// <summary>How many surfaces the decoder gets, and whether each one is a
        /// texture of its own.</summary>
        /// <param name="config">What <see cref="Choose"/> found.</param>
        /// <param name="surfaces">As many as the stream needs. The driver may need
        /// more.</param>
        internal static (int Count, bool Own) RoomFor(ReadOnlySpan<byte> config, int surfaces, (uint Maker, uint Model, Version Driver) card)
        {
            const int OwnTextures = 1 << 14;
            bool own = (BinaryPrimitives.ReadUInt16LittleEndian(config[Special..]) & OwnTextures) != 0 || BreaksInOneTexture(card);
            return (Math.Max(surfaces, BinaryPrimitives.ReadUInt16LittleEndian(config[LeastSurfaces..])), own);
        }

        private void Open(int width, int height, int surfaces)
        {
            if (MediaFoundation.OffLimitsForTest) throw new InvalidOperationException("no graphics card encodes or decodes here");
            const int Room = 128;
            LetGo();
            var desc = DescOf(width, height);
            byte[] config = Choose(_video, width, height) ?? throw new NotSupportedException($"the graphics card has no HEVC decoder for {width}x{height}");
            nint made;
            fixed (byte* way = config)
                Check(((delegate* unmanaged[Stdcall]<nint, DecoderDesc*, byte*, nint*, int>)Slot(_video, 3))(_video, &desc, way, &made), $"CreateVideoDecoder {width}x{height}");
            _decoder = made;

            (surfaces, bool own) = RoomFor(config, surfaces, _gpu.Card);
            (_textures, _views) = (new nint[own ? surfaces : 1], new nint[surfaces]);
            for (int i = 0; i < _textures.Length; i++)
                _textures[i] = _gpu.Texture((width + Room - 1) / Room * Room, (height + Room - 1) / Room * Room, StreamGpu.FormatNv12, StreamGpu.DecoderDraws, slices: own ? 1 : surfaces);
            for (int i = 0; i < surfaces; i++)
            {
                var view = new ViewDesc { Profile = Main, Dimension = 1, Slice = own ? 0 : i };
                Check(((delegate* unmanaged[Stdcall]<nint, nint, ViewDesc*, nint*, int>)Slot(_video, 7))(_video, _textures[own ? i : 0], &view, &made), "CreateVideoDecoderOutputView");
                _views[i] = made;
            }
            (_size, _said) = ((width, height), false);
        }

        /// <summary>D3D11_VIDEO_DECODER_OUTPUT_VIEW_DESC, for one slice of a
        /// texture.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct ViewDesc { public Guid Profile; public uint Dimension; public int Slice; }

        public bool Decode(ReadOnlySpan<byte> bytes, WatchPicture into)
        {
            if (!_stream.Read(bytes)) return false;
            var sequence = _stream.Sequence;
            if (_decoder == 0 || _size != (sequence.Width, sequence.Height) || _views.Length < _stream.Surfaces) _open(sequence.Width, sequence.Height, _stream.Surfaces);
            bool own = _textures.Length > 1;
            if (!_said)
            {
                _said = true;
                SdlDiagLog.WriteLine($"REMOTE PLAY decoder: HEVC on the graphics card, {_size.Width}x{_size.Height}, {_views.Length} surfaces{(own ? " in textures of their own" : string.Empty)}");
            }
            int surface = _stream.Parameters.Surface, ended;
            Begin(_views[surface]);
            try { Submit(bytes); }
            finally { ended = ((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(_context, 10))(_context, _decoder); } // DecoderEndFrame, also when the picture did not get there
            Check(ended, "DecoderEndFrame");

            var (x, y, width, height) = sequence.Shown;
            into.Fit(_gpu, width, height, sequence.Colors);
            _gpu.Copy(_textures[own ? surface : 0], own ? 0 : (uint)surface, x, y, width, height, into.Texture);
            return true;
        }

        private void Begin(nint view)
        {
            const int Pending = unchecked((int)0x8000000A), StillDrawing = unchecked((int)0x8876021C); // E_PENDING, D3DERR_WASSTILLDRAWING
            const long MostWait = 100 * MediaClock.Millisecond;
            long since = MediaClock.Now;
            var wait = new SpinWait();
            int hr;
            while ((hr = ((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void*, int>)Slot(_context, 9))(_context, _decoder, view, 0, null)) is Pending or StillDrawing
                && MediaClock.Now - since < MostWait) wait.SpinOnce();
            Check(hr, "DecoderBeginFrame");
        }

        /// <summary>D3D11_VIDEO_DECODER_BUFFER_DESC. Of its numbers only the
        /// first and the size count here.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct BufferDesc
        {
            public uint Kind;
            private uint _index, _offset;
            public int Bytes;
            private fixed uint _blocks[6];
            private nint _vector;
            private fixed uint _encryption[5];
        }

        /// <summary>DXVA_Slice_HEVC_Short: where a slice begins in the stream
        /// buffer, how long it is, and whether it goes on in another one, which
        /// it never does here.</summary>
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        internal struct Slice { public int At, Bytes; public ushort Cut; }

        /// <summary>Puts a picture's slices into the stream buffer, each one
        /// behind a start code. The buffer's data end on a multiple of 128 bytes,
        /// and what fills them up counts as the last slice's.</summary>
        /// <param name="slices">Where they lie in the picture.</param>
        /// <param name="places">Gets where they lie in the buffer.</param>
        /// <returns>The bytes in all.</returns>
        internal static int Lay(ReadOnlySpan<byte> bytes, List<(int Start, int Length)> slices, Span<byte> room, Span<Slice> places)
        {
            const int Round = 128;
            ReadOnlySpan<byte> startCode = [0, 0, 1];
            int at = 0;
            for (int i = 0; i < slices.Count; i++)
            {
                var (start, length) = slices[i];
                startCode.CopyTo(room[at..]);
                bytes.Slice(start, length).CopyTo(room[(at + 3)..]);
                places[i] = new Slice { At = at, Bytes = length + 3 };
                at += length + 3;
            }
            int fill = Math.Min((Round - at % Round) % Round, room.Length - at);
            room.Slice(at, fill).Clear();
            places[^1].Bytes += fill;
            return at + fill;
        }

        private void Submit(ReadOnlySpan<byte> bytes)
        {
            var buffers = stackalloc BufferDesc[4];
            uint count = 0;
            buffers[count++] = Give(PictureParameters, MemoryMarshal.AsBytes(new ReadOnlySpan<HevcParameters>(in _stream.Parameters)));
            if (_stream.Lists is { } lists) buffers[count++] = Give(Matrix, lists);

            var slices = new Slice[_stream.Slices.Count];
            int all;
            var room = Take(Stream);
            try { all = Lay(bytes, _stream.Slices, room, slices); }
            finally { Done(Stream); }
            buffers[count++] = new BufferDesc { Kind = Stream, Bytes = all };
            buffers[count++] = Give(SliceControl, MemoryMarshal.AsBytes<Slice>(slices));
            Check(((delegate* unmanaged[Stdcall]<nint, nint, uint, BufferDesc*, int>)Slot(_context, 11))(_context, _decoder, count, buffers), "SubmitDecoderBuffers");
        }

        private BufferDesc Give(uint kind, ReadOnlySpan<byte> data)
        {
            var room = Take(kind);
            try { data.CopyTo(room); }
            finally { Done(kind); }
            return new BufferDesc { Kind = kind, Bytes = data.Length };
        }

        /// <summary>The driver's own memory for one kind of data
        /// (GetDecoderBuffer), until <see cref="Done"/>.</summary>
        private Span<byte> Take(uint kind)
        {
            uint size;
            void* data;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, uint, uint*, void**, int>)Slot(_context, 7))(_context, _decoder, kind, &size, &data), "GetDecoderBuffer " + kind);
            return new Span<byte>(data, (int)size);
        }

        private void Done(uint kind) => Check(((delegate* unmanaged[Stdcall]<nint, nint, uint, int>)Slot(_context, 8))(_context, _decoder, kind), "ReleaseDecoderBuffer " + kind);

        private void LetGo()
        {
            for (int i = 0; i < _views.Length; i++) Release(ref _views[i]);
            for (int i = 0; i < _textures.Length; i++) Release(ref _textures[i]);
            Release(ref _decoder);
        }

        public void Dispose()
        {
            LetGo();
            Release(ref _context);
            Release(ref _video);
        }
    }
}
