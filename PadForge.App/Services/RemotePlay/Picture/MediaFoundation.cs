using System.Runtime.InteropServices;
using PadForge.Engine.RemotePlay.Media;
using static PadForge.Common.Input.ScreenColor.ScreenDxgi;

namespace PadForge.Services.RemotePlay.Picture
{
    /// <summary>MFT_OUTPUT_DATA_BUFFER (mftransform.h).</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct MftOutput
    {
        public uint Stream;
        public nint Sample;
        public uint Status;
        public nint Events;
    }

    /// <summary>
    /// The parts of Media Foundation the encoders and H.264's decoder need. The
    /// IDs and the slot numbers are those of the Windows SDK 10.0.26100 headers
    /// (mfapi.h, mfobjects.h, mftransform.h, icodecapi.h, codecapi.h and
    /// wmcodecdsp.h).
    /// </summary>
    internal static unsafe class MediaFoundation
    {
        /// <summary>No graphics card encodes or decodes in the test host.
        /// Windows' own encoder and decoder, which work on the processor,
        /// do.</summary>
        internal static bool OffLimitsForTest;

        public static readonly Guid
            IID_IMFTransform = new("bf94c121-5b05-4e6f-8000-ba598961414d"),
            IID_IMFMediaEventGenerator = new("2CD0BD52-BCD5-4B89-B62C-EADC0C031E7D"),
            IID_IMFDXGIBuffer = new("e7174cfa-1c9e-48b1-8866-626226bfc258"),
            IID_ICodecAPI = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");

        // What an encoder says about itself.
        public static readonly Guid
            IsAsynchronous = new("f81a699a-649a-497d-8c73-29f8fed6ad7a"),
            UnlockAsynchronous = new("e5666d6b-3422-4eb6-a421-da7db1f8e207"),
            FriendlyName = new("314ffbae-5b41-4c95-9c19-4e7d586face3"),
            Vendor = new("3aecb0cc-035b-4bcc-8185-2b8d551ef3af");

        // A media type.
        public static readonly Guid
            MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"),
            SubType = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
            AverageBitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e"),
            FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0"),
            FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d"),
            PixelAspect = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6"),
            Interlacing = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd"),
            Profile = new("ad76a80b-2d5c-4e0b-b375-64e520137036"),
            SequenceHeader = new("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3"),
            Primaries = new("dbfbe4d7-0740-4ee0-8192-850ab0e21935"),
            Transfer = new("5fb0fce9-be5c-4935-a811-ec838f8eed93"),
            YuvMatrix = new("3e23d450-2c75-4d25-a00e-b91670d12327"),
            NominalRange = new("c21b8ee5-b956-4071-8daf-325edf5cab11"),
            DisplayAperture = new("d7388766-18fe-48c6-a177-ee894867c8c4"),
            DefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6"),
            Video = new("73646976-0000-0010-8000-00AA00389B71"),
            H264 = new("34363248-0000-0010-8000-00AA00389B71"),
            Hevc = new("43564548-0000-0010-8000-00AA00389B71"),
            Nv12 = new("3231564E-0000-0010-8000-00AA00389B71");

        /// <summary>On an encoded picture: nothing before it is
        /// needed.</summary>
        public static readonly Guid CleanPoint = new("9cdf01d8-a0f0-43ba-b077-eaa06cbd728a");

        /// <summary>On a picture for an encoder: how coarse it becomes.</summary>
        public static readonly Guid PictureQpHere = new("b2efe478-f979-4c66-b95e-ee2b82c82f36");

        // What an encoder is told, and the second one a decoder too (codecapi.h).
        public static readonly Guid
            RateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423"),
            MeanBitRate = new("f7222374-2144-4815-b550-a37f8e12ee52"),
            BufferSize = new("0db96574-b6a4-4c8b-8106-3773de0310cd"),
            GopSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1"),
            LowLatency = new("9c27891a-ed7a-40e1-88e8-b22727a024ee"),
            QualityVsSpeed = new("98332df8-03cd-476b-89fa-3f9e442dec9f"),
            MinQp = new("0ee22c6a-a37c-4568-b5f1-9d4c2b3ab886"),
            BPictures = new("8d390aac-dc5c-4200-b57f-814d04babab2"),
            MostReferences = new("964829ed-94f9-43b4-b74d-ef40944b69a0"),
            Scenario = new("b28a6e64-3ff9-446a-8a4b-0d7a53413236"),
            TemporalLayers = new("19caebff-b74d-4cfd-8c27-c2f9d97d5f52"),
            SelectLayer = new("eb1084f5-6aaa-4914-bb2f-6147227f12e7"),
            ForceKeyFrame = new("398c1b98-8353-475a-9ef2-8f265d260345"),
            PictureQpNow = new("2cb5696b-23fb-4ce1-a0f9-ef5b90fd55ca"),
            WorkerThreads = new("b0c8bf60-16f7-4951-a30b-1db1609293d6");

        /// <summary>Two values of <see cref="RateControlMode"/>. The encoder
        /// keeps a constant rate by itself, or it is told how coarse each picture
        /// becomes (eAVEncCommonRateControlMode_CBR and _Quality).</summary>
        public const uint ConstantRate = 0, EachPictureItsOwn = 3;

        private static readonly Lazy<bool> s_started = new(Start);

        /// <summary>
        /// Whether this Windows has Media Foundation. The N editions have none
        /// until the user adds the Media Feature Pack. It is started once and
        /// stays, because other parts of the process may use it (Chromium does
        /// the same, media/base/win/mf_initializer.cc).
        /// </summary>
        public static bool IsHere => s_started.Value;

        private static bool Start()
        {
            const uint Version = 0x00020070, Lite = 1;
            try { return MFStartup(Version, Lite) >= 0; }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TypeInfo { public Guid Major, Sub; }

        private static Guid FormatOf(PictureCodec codec) => codec == PictureCodec.Hevc ? Hevc : H264;

        /// <summary>The encoder for that codec of the graphics card with this
        /// LUID, as an IMFActivate, or 0 when the card has none.</summary>
        public static nint FindHardwareEncoder(long luid, PictureCodec codec)
        {
            const uint HardwareSortedAndFiltered = 0x4 | 0x40;
            Guid videoEncoder = new("f79eac7d-e545-4387-bdee-d647d7bde42a"), adapterLuid = new("1d39518c-e220-4da8-a07f-ba172552d6b1");
            if (OffLimitsForTest || !IsHere) return 0;
            Com.Check(MFCreateAttributes(out nint only, 1), "MFCreateAttributes");
            // IMFAttributes::SetBlob
            ((delegate* unmanaged[Stdcall]<nint, Guid*, void*, uint, int>)Slot(only, 26))(only, &adapterLuid, &luid, 8);
            var output = new TypeInfo { Major = Video, Sub = FormatOf(codec) };
            // On an error MFTEnum2 frees what it finds here, so this starts empty.
            nint* found = null;
            uint count = 0;
            int hr = MFTEnum2(videoEncoder, HardwareSortedAndFiltered, null, &output, only, &found, &count);
            Release(ref only);
            if (hr < 0 || found == null) return 0;
            nint first = count > 0 ? found[0] : 0;
            for (uint i = 1; i < count; i++) Release(ref found[i]);
            Marshal.FreeCoTaskMem((nint)found);
            return first;
        }

        /// <summary>The H.264 encoder that comes with Windows, as an
        /// IMFTransform. It works on the processor
        /// (CLSID_MSH264EncoderMFT).</summary>
        public static nint OwnEncoder() => Own(new Guid("6CA50344-051A-4DED-9779-A43305165E35"), "Windows' H.264 encoder");

        /// <summary>The H.264 decoder that comes with Windows. It works on the
        /// processor until <see cref="UseCard"/>
        /// (CLSID_CMSH264DecoderMFT).</summary>
        public static nint OwnDecoder() => Own(new Guid("62CE7E72-4C71-4d20-B15D-452831A87D9D"), "Windows' H.264 decoder");

        private static nint Own(Guid what, string name)
        {
            const uint InProcess = 1;
            if (!IsHere) throw new InvalidOperationException("this Windows has no Media Foundation");
            Com.Check(CoCreateInstance(what, 0, InProcess, IID_IMFTransform, out nint made), name);
            return made;
        }

        /// <summary>Has a transform work on a graphics card. What comes back is
        /// kept as long as the transform (IMFDXGIDeviceManager).</summary>
        public static nint UseCard(nint transform, StreamGpu gpu)
        {
            if (OffLimitsForTest) throw new InvalidOperationException("no graphics card encodes or decodes here");
            Com.Check(MFCreateDXGIDeviceManager(out uint token, out nint manager), "MFCreateDXGIDeviceManager");
            try
            {
                Com.Check(((delegate* unmanaged[Stdcall]<nint, nint, uint, int>)Slot(manager, 7))(manager, gpu.Device, token), "ResetDevice");
                Com.Check(Message(transform, SetD3DManager, manager), "SET_D3D_MANAGER");
                return manager;
            }
            catch
            {
                Release(ref manager);
                throw;
            }
        }

        /// <summary>The type of whole pictures, one after the other, in a
        /// format.</summary>
        public static nint TypeOf(Guid format)
        {
            const uint Progressive = 2;
            Com.Check(MFCreateMediaType(out nint type), "MFCreateMediaType");
            Set(type, MajorType, Video);
            Set(type, SubType, format);
            Set(type, Interlacing, Progressive);
            return type;
        }

        /// <summary>A picture's type for an encoder: its size, its pace and,
        /// where the encoder takes them, its colors.</summary>
        public static nint PictureType(Guid format, EncoderPlan plan, bool colors)
        {
            const uint Bt709 = 2, Transfer709 = 5, Matrix709 = 1, Limited = 2;
            nint type = TypeOf(format);
            Set(type, FrameSize, plan.Width, plan.Height);
            Set(type, FrameRate, plan.Fps, 1);
            Set(type, PixelAspect, 1, 1);
            if (!colors) return type;
            Set(type, Primaries, Bt709);
            Set(type, Transfer, Transfer709);
            Set(type, YuvMatrix, Matrix709);
            Set(type, NominalRange, Limited);
            return type;
        }

        /// <summary>The output's type first and then the input's. The other
        /// order is refused.</summary>
        /// <param name="profile">eAVEncH264VProfile or
        /// eAVEncH265VProfile.</param>
        /// <param name="rate">0 for none. Some encoders refuse a rate of 0
        /// (Chromium, media_foundation_video_encode_accelerator_win.cc).</param>
        public static int SetTypes(nint transform, uint output, uint input, EncoderPlan plan, uint profile, int rate, bool colors)
        {
            nint type = PictureType(FormatOf(plan.Codec), plan, colors);
            if (rate > 0) Set(type, AverageBitrate, (uint)rate);
            Set(type, Profile, profile);
            int hr = ((delegate* unmanaged[Stdcall]<nint, uint, nint, uint, int>)Slot(transform, 16))(transform, output, type, 0);
            Release(ref type);
            if (hr < 0) return hr;
            type = PictureType(Nv12, plan, colors);
            hr = ((delegate* unmanaged[Stdcall]<nint, uint, nint, uint, int>)Slot(transform, 15))(transform, input, type, 0);
            Release(ref type);
            return hr;
        }

        /// <summary>MFT_INPUT_STREAM_INFO.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct InputInfo { public long MostLatency; public uint Flags, Size, LookAhead, Alignment; }

        /// <summary>The least room of a buffer that goes into a transform, once
        /// its types are set. What lies in it may be less.</summary>
        public static uint LeastInput(nint transform)
        {
            InputInfo info;
            Com.Check(((delegate* unmanaged[Stdcall]<nint, uint, InputInfo*, int>)Slot(transform, 6))(transform, 0, &info), "GetInputStreamInfo");
            return info.Size;
        }

        /// <summary>MFT_OUTPUT_STREAM_INFO.</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct OutputInfo { public uint Flags, Size, Alignment; }

        /// <summary>How a transform's output comes out, once its types are
        /// set: who makes room for it, and how much it takes.</summary>
        public static OutputInfo OutputOf(nint transform)
        {
            OutputInfo info;
            Com.Check(((delegate* unmanaged[Stdcall]<nint, uint, OutputInfo*, int>)Slot(transform, 7))(transform, 0, &info), "GetOutputStreamInfo");
            return info;
        }

        // MFT_MESSAGE_TYPE
        public const uint Flush = 0, SetD3DManager = 2, BeginStreaming = 0x10000000, EndStreaming = 0x10000001, StartOfStream = 0x10000003;

        /// <summary>IMFTransform::ProcessMessage.</summary>
        public static int Message(nint transform, uint message, nint parameter = 0)
            => ((delegate* unmanaged[Stdcall]<nint, uint, nint, int>)Slot(transform, 23))(transform, message, parameter);

        /// <summary>A sample around one buffer. The time is the picture's
        /// number. It comes back with the encoded picture and says which one
        /// that is (<see cref="NumberOf"/>).</summary>
        public static nint Sample(nint buffer, long number, int fps)
        {
            Com.Check(MFCreateSample(out nint sample), "MFCreateSample");
            Com.Check(((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(sample, 42))(sample, buffer), "AddBuffer");
            Com.Check(((delegate* unmanaged[Stdcall]<nint, long, int>)Slot(sample, 36))(sample, number * MediaClock.Second / fps), "SetSampleTime");
            Com.Check(((delegate* unmanaged[Stdcall]<nint, long, int>)Slot(sample, 38))(sample, MediaClock.Second / fps), "SetSampleDuration");
            return sample;
        }

        public static long NumberOf(nint sample, int fps)
        {
            long time;
            Com.Check(((delegate* unmanaged[Stdcall]<nint, long*, int>)Slot(sample, 35))(sample, &time), "GetSampleTime");
            return (time * fps + MediaClock.Second / 2) / MediaClock.Second;
        }

        // ── IMFMediaBuffer ──────────────────────────────

        /// <summary>What a buffer holds, until <see cref="Unlock"/>.</summary>
        /// <param name="room">All it has room for, to write into.</param>
        public static Span<byte> Lock(nint buffer, bool room = false)
        {
            byte* data;
            uint most, length;
            Com.Check(((delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, int>)Slot(buffer, 3))(buffer, &data, &most, &length), "Lock");
            return new Span<byte>(data, (int)(room ? most : length));
        }

        public static void Unlock(nint buffer) => ((delegate* unmanaged[Stdcall]<nint, int>)Slot(buffer, 4))(buffer);

        public static void SetLength(nint buffer, uint length)
            => Com.Check(((delegate* unmanaged[Stdcall]<nint, uint, int>)Slot(buffer, 6))(buffer, length), "SetCurrentLength");

        // ── IMFAttributes ───────────────────────────────

        public static void Set(nint attributes, Guid key, uint value)
            => Com.Check(((delegate* unmanaged[Stdcall]<nint, Guid*, uint, int>)Slot(attributes, 21))(attributes, &key, value), "SetUINT32");

        /// <summary>Two numbers in one value: a size, or a fraction.</summary>
        public static void Set(nint attributes, Guid key, int upper, int lower)
            => Com.Check(((delegate* unmanaged[Stdcall]<nint, Guid*, ulong, int>)Slot(attributes, 22))(attributes, &key, (ulong)(uint)upper << 32 | (uint)lower), "SetUINT64");

        public static void Set(nint attributes, Guid key, Guid value)
            => Com.Check(((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Slot(attributes, 24))(attributes, &key, &value), "SetGUID");

        /// <summary>The value, or 0 when there is none.</summary>
        public static uint Number(nint attributes, Guid key)
        {
            uint value = 0;
            return ((delegate* unmanaged[Stdcall]<nint, Guid*, uint*, int>)Slot(attributes, 7))(attributes, &key, &value) < 0 ? 0 : value;
        }

        public static Guid Id(nint attributes, Guid key)
        {
            Guid value;
            return ((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Slot(attributes, 10))(attributes, &key, &value) < 0 ? default : value;
        }

        /// <summary>The two numbers of one value, or two times 0.</summary>
        public static (int Upper, int Lower) Pair(nint attributes, Guid key)
        {
            ulong value = 0;
            return ((delegate* unmanaged[Stdcall]<nint, Guid*, ulong*, int>)Slot(attributes, 8))(attributes, &key, &value) < 0 ? default : ((int)(value >> 32), (int)value);
        }

        public static string Text(nint attributes, Guid key)
        {
            char* text = null;
            uint length;
            if (((delegate* unmanaged[Stdcall]<nint, Guid*, char**, uint*, int>)Slot(attributes, 13))(attributes, &key, &text, &length) < 0) return string.Empty;
            string value = new(text, 0, (int)length);
            Marshal.FreeCoTaskMem((nint)text);
            return value;
        }

        public static byte[] Bytes(nint attributes, Guid key)
        {
            byte* bytes = null;
            uint length;
            if (((delegate* unmanaged[Stdcall]<nint, Guid*, byte**, uint*, int>)Slot(attributes, 16))(attributes, &key, &bytes, &length) < 0) return [];
            byte[] value = new ReadOnlySpan<byte>(bytes, (int)length).ToArray();
            Marshal.FreeCoTaskMem((nint)bytes);
            return value;
        }

        // ── ICodecAPI ───────────────────────────────────

        /// <summary>VARIANT on a 64-bit Windows.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct Variant { public ushort Type, R1, R2, R3; public ulong Value, Rest; }

        public static int Tell(nint codec, Guid property, uint value) => Tell(codec, property, new Variant { Type = 19, Value = value });      // VT_UI4
        public static int Tell(nint codec, Guid property, ulong value) => Tell(codec, property, new Variant { Type = 21, Value = value });     // VT_UI8
        public static int Tell(nint codec, Guid property, bool value) => Tell(codec, property, new Variant { Type = 11, Value = value ? 0xFFFFu : 0 }); // VT_BOOL

        private static int Tell(nint codec, Guid property, Variant value)
            => ((delegate* unmanaged[Stdcall]<nint, Guid*, Variant*, int>)Slot(codec, 9))(codec, &property, &value);

        // ── mfplat.dll ──────────────────────────────────

        [DllImport("mfplat.dll")]
        private static extern int MFStartup(uint version, uint flags);

        [DllImport("mfplat.dll")]
        private static extern int MFCreateAttributes(out nint attributes, uint size);

        [DllImport("mfplat.dll")]
        private static extern int MFTEnum2(Guid category, uint flags, TypeInfo* input, TypeInfo* output, nint attributes, nint** found, uint* count);

        [DllImport("mfplat.dll")]
        private static extern int MFCreateDXGIDeviceManager(out uint token, out nint manager);

        [DllImport("mfplat.dll")]
        public static extern int MFCreateDXGISurfaceBuffer(in Guid iid, nint surface, uint subresource, int bottomUp, out nint buffer);

        [DllImport("mfplat.dll")]
        private static extern int MFCreateSample(out nint sample);

        [DllImport("mfplat.dll")]
        public static extern int MFCreateMemoryBuffer(uint size, out nint buffer);

        [DllImport("mfplat.dll")]
        private static extern int MFCreateMediaType(out nint type);

        [DllImport("ole32.dll")]
        private static extern int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint made);
    }
}
