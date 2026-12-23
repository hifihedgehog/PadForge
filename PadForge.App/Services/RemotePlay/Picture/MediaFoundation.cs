using System.Runtime.InteropServices;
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
    /// The parts of Media Foundation an H.264 encoder needs. The IDs and the
    /// slot numbers are those of the Windows SDK 10.0.26100 headers (mfapi.h,
    /// mfobjects.h, mftransform.h, icodecapi.h and codecapi.h).
    /// </summary>
    internal static unsafe class MediaFoundation
    {
        /// <summary>No encoder is opened in the test host.</summary>
        internal static bool OffLimitsForTest;

        public static readonly Guid
            IID_IMFTransform = new("bf94c121-5b05-4e6f-8000-ba598961414d"),
            IID_IMFMediaEventGenerator = new("2CD0BD52-BCD5-4B89-B62C-EADC0C031E7D"),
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
            Video = new("73646976-0000-0010-8000-00AA00389B71"),
            H264 = new("34363248-0000-0010-8000-00AA00389B71"),
            Nv12 = new("3231564E-0000-0010-8000-00AA00389B71");

        /// <summary>On an encoded picture: nothing before it is
        /// needed.</summary>
        public static readonly Guid CleanPoint = new("9cdf01d8-a0f0-43ba-b077-eaa06cbd728a");

        // What an encoder is told (codecapi.h).
        public static readonly Guid
            RateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423"),
            MeanBitRate = new("f7222374-2144-4815-b550-a37f8e12ee52"),
            BufferSize = new("0db96574-b6a4-4c8b-8106-3773de0310cd"),
            GopSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1"),
            LowLatency = new("9c27891a-ed7a-40e1-88e8-b22727a024ee"),
            QualityVsSpeed = new("98332df8-03cd-476b-89fa-3f9e442dec9f"),
            MinQp = new("0ee22c6a-a37c-4568-b5f1-9d4c2b3ab886"),
            BPictures = new("8d390aac-dc5c-4200-b57f-814d04babab2"),
            Scenario = new("b28a6e64-3ff9-446a-8a4b-0d7a53413236"),
            TemporalLayers = new("19caebff-b74d-4cfd-8c27-c2f9d97d5f52"),
            ForceKeyFrame = new("398c1b98-8353-475a-9ef2-8f265d260345");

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
            if (OffLimitsForTest) return false;
            const uint Version = 0x00020070, Lite = 1;
            try { return MFStartup(Version, Lite) >= 0; }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TypeInfo { public Guid Major, Sub; }

        /// <summary>The H.264 encoder of the graphics card with this LUID, as
        /// an IMFActivate, or 0 when the card has none.</summary>
        public static nint FindHardwareEncoder(long luid)
        {
            const uint HardwareSortedAndFiltered = 0x4 | 0x40;
            Guid videoEncoder = new("f79eac7d-e545-4387-bdee-d647d7bde42a"), adapterLuid = new("1d39518c-e220-4da8-a07f-ba172552d6b1");
            if (!IsHere) return 0;
            Com.Check(MFCreateAttributes(out nint only, 1), "MFCreateAttributes");
            // IMFAttributes::SetBlob
            ((delegate* unmanaged[Stdcall]<nint, Guid*, void*, uint, int>)Slot(only, 26))(only, &adapterLuid, &luid, 8);
            var output = new TypeInfo { Major = Video, Sub = H264 };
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
        public static extern int MFCreateDXGIDeviceManager(out uint token, out nint manager);

        [DllImport("mfplat.dll")]
        public static extern int MFCreateDXGISurfaceBuffer(in Guid iid, nint surface, uint subresource, int bottomUp, out nint buffer);

        [DllImport("mfplat.dll")]
        public static extern int MFCreateSample(out nint sample);

        [DllImport("mfplat.dll")]
        public static extern int MFCreateMediaType(out nint type);
    }
}
