using System.Diagnostics;
using System.Runtime.InteropServices;
using PadForge.Engine;
using static PadForge.Common.Input.ScreenColor.ScreenDxgi;
using static PadForge.Services.RemotePlay.Picture.MediaFoundation;

namespace PadForge.Services.RemotePlay.Picture
{
    /// <summary>What an encoder is opened for.</summary>
    /// <param name="Fps">The most pictures a second it will get.</param>
    /// <param name="MostRate">The highest bit rate it will ever be asked
    /// for.</param>
    /// <param name="Profile">The first four digits of the H.264 profile the
    /// viewer takes.</param>
    internal sealed record EncoderPlan(int Width, int Height, int Fps, int MostRate, string Profile);

    /// <summary>Takes one encoded picture, on the encoder's own thread. The
    /// bytes are gone once the call returns.</summary>
    internal delegate void EncodedPicture(ReadOnlySpan<byte> bytes, long number);

    /// <summary>An H.264 encoder of one viewer. It is used from the capture's
    /// thread. The pictures come out on another one.</summary>
    internal interface IPictureEncoder : IDisposable
    {
        EncoderPlan Plan { get; }

        /// <summary>Why it can go on no longer, or null.</summary>
        string Fault { get; }

        /// <summary>The NV12 texture the next picture is drawn into, or 0
        /// while the encoder takes none.</summary>
        nint Next(long now);

        /// <summary>Gives it the picture in <see cref="Next"/>'s
        /// texture.</summary>
        /// <param name="number">Counts the pictures, from 1.</param>
        /// <param name="fresh">It shows something new. A repeat only gets
        /// sharper.</param>
        void Submit(long number, bool key, bool fresh, long now);

        /// <summary>Bits per second from the next picture on.</summary>
        void SetRate(int rate);
    }

    /// <summary>
    /// The graphics card's own H.264 encoder through Media Foundation, on
    /// every vendor's card. The transform is asynchronous: an event says that
    /// it takes one more picture, another that one has come out. One thread
    /// waits for the events, and one gives it the pictures
    /// (<see cref="PictureFeed"/>). The order of the calls is that of Chromium
    /// (media/gpu/windows/media_foundation_video_encode_accelerator_win.cc)
    /// and displayrecorder (encoder.rs).
    /// </summary>
    internal sealed unsafe class HardwareEncoder : IPictureEncoder
    {
        /// <summary>A lower rate than this is not given to any encoder.
        /// Chromium ignores such a request too.</summary>
        private const int LeastRate = 100_000;

        private const int NotImplemented = unchecked((int)0x80004001), NotAccepting = unchecked((int)0xC00D36B5),
            StreamChange = unchecked((int)0xC00D6D61), Shutdown = unchecked((int)0xC00D3E85);

        private static readonly object s_loading = new();
        private readonly StreamGpu _gpu;
        private readonly EncodedPicture _out;
        private readonly object _gate = new();
        private readonly nint[] _textures = new nint[PictureFeed.Places];
        private readonly uint _inStream, _outStream;
        private readonly PictureFeed _feed;
        private readonly Thread _thread;
        private nint _activate, _transform, _codec, _events, _manager;
        /// <summary>The rate for the next picture, and the one the encoder has
        /// been told.</summary>
        private int _rate, _told;
        /// <summary>When it began to open, until its first picture is out. And
        /// how long opening took.</summary>
        private long _began = Stopwatch.GetTimestamp();
        private TimeSpan _opening;

        public EncoderPlan Plan { get; }
        public string Fault => _feed?.Fault;

        /// <summary>Opens the encoder of the device's own card, which takes 50
        /// to 150 ms.</summary>
        /// <param name="gpu">The encoder's own share of the device. It goes
        /// with the encoder, also when this fails.</param>
        /// <exception cref="NotSupportedException">The card has none that can be
        /// used here.</exception>
        public HardwareEncoder(StreamGpu gpu, EncoderPlan plan, int rate, EncodedPicture output)
        {
            (_gpu, Plan, _out) = (gpu, plan, output);
            try
            {
                _activate = FindHardwareEncoder(gpu.Luid);
                if (_activate == 0) throw new NotSupportedException("no H.264 encoder on this graphics card");
                Guid iid = IID_IMFTransform;
                nint made;
                // Two threads that load NVIDIA's encoder for the first time at once: one of them gets E_UNEXPECTED, in 3 of 40 processes.
                lock (s_loading) Com.Check(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(_activate, 33))(_activate, &iid, &made), "ActivateObject");
                _transform = made;
                Com.Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(_transform, 8))(_transform, &made), "IMFTransform::GetAttributes");
                nint attributes = made;
                bool asynchronous = Number(attributes, IsAsynchronous) != 0;
                if (asynchronous) Set(attributes, UnlockAsynchronous, 1); // every other call is refused without it
                Release(ref attributes);
                if (!asynchronous) throw new NotSupportedException("the encoder is not asynchronous");

                uint inId = 0, outId = 0;
                int hr = ((delegate* unmanaged[Stdcall]<nint, uint, uint*, uint, uint*, int>)Slot(_transform, 5))(_transform, 1, &inId, 1, &outId);
                if (hr != NotImplemented) Com.Check(hr, "GetStreamIDs"); // not implemented means both are 0
                (_inStream, _outStream) = (inId, outId);

                Com.Check(MFCreateDXGIDeviceManager(out uint token, out _manager), "MFCreateDXGIDeviceManager");
                Com.Check(((delegate* unmanaged[Stdcall]<nint, nint, uint, int>)Slot(_manager, 7))(_manager, gpu.Device, token), "ResetDevice");
                Com.Check(Message(_transform, SetD3DManager, _manager), "SET_D3D_MANAGER");

                _codec = Com.Query(_transform, IID_ICodecAPI);
                if (_codec == 0) throw new NotSupportedException("the encoder has no ICodecAPI");
                _rate = _told = Math.Clamp(rate, LeastRate, plan.MostRate);
                SetProperties();
                // Naming the colors is new for encoders, and one that refuses it does so here.
                if (SetTypes(_transform, _outStream, _inStream, plan, Profiles, _rate, colors: true) < 0)
                    Com.Check(SetTypes(_transform, _outStream, _inStream, plan, Profiles, _rate, colors: false), "SetOutputType and SetInputType");
                for (int i = 0; i < _textures.Length; i++)
                    _textures[i] = gpu.Texture(plan.Width, plan.Height, StreamGpu.FormatNv12, StreamGpu.ShaderDraws | StreamGpu.EncoderReads);

                _events = Com.Query(_transform, IID_IMFMediaEventGenerator);
                _feed = new PictureFeed(Take);
                _thread = new Thread(Listen) { IsBackground = true, Name = "Remote Play encoder", Priority = ThreadPriority.AboveNormal };
                _thread.Start();
                Com.Check(Message(_transform, Flush), "FLUSH");
                Com.Check(Message(_transform, BeginStreaming), "BEGIN_STREAMING");
                Com.Check(Message(_transform, StartOfStream), "START_OF_STREAM");
                _opening = Stopwatch.GetElapsedTime(_began);
            }
            catch
            {
                Close();
                throw;
            }
        }

        /// <summary>The properties go in before the types.</summary>
        private void SetProperties()
        {
            const uint ConstantRate = 0, NoClock = uint.MaxValue, FinestQp = 20;
            string vendor = Text(_activate, Vendor);
            var refused = new List<string>();
            void Try(string name, int hr) { if (hr < 0) refused.Add($"{name} 0x{hr:X8}"); }

            // The one mode that follows a new rate on NVIDIA's encoder, and it cannot change later.
            Com.Check(Tell(_codec, RateControlMode, ConstantRate), "AVEncCommonRateControlMode");
            Com.Check(Tell(_codec, MeanBitRate, (uint)_rate), "AVEncCommonMeanBitRate");
            // In bytes: two pictures at the highest rate this viewer can get. It stays what it is now. One made for a
            // start at 8 Mbit/s holds the encoder at 14 when 20 are asked for later.
            Try("BufferSize", Tell(_codec, BufferSize, (uint)(Plan.MostRate / 8 / Plan.Fps * 2)));
            // A key frame when one is asked for, and never by the clock.
            Try("GopSize", Tell(_codec, GopSize, NoClock));
            Try("LowLatency", Tell(_codec, LowLatency, true));
            Try("QualityVsSpeed", Tell(_codec, QualityVsSpeed, 0u));
            // A still screen costs under 100 bytes a picture with this, and 24 kB without.
            Try("MinQp", Tell(_codec, MinQp, FinestQp));
            Try("BPictures", Tell(_codec, BPictures, 0u));
            // Chromium's workarounds: Qualcomm drops pictures unless it records a camera, and Intel wants the
            // number of layers also when it is one.
            const uint Remoting = 1, Camera = 5;
            if (vendor == "VEN_QCOM") Try("Scenario", Tell(_codec, Scenario, Camera));
            if (vendor == "VEN_8086")
            {
                Try("Scenario", Tell(_codec, Scenario, Remoting));
                Try("TemporalLayers", Tell(_codec, TemporalLayers, 1u));
            }
            SdlDiagLog.WriteLine($"REMOTE PLAY encoder: {Text(_activate, FriendlyName)}, {Plan.Width}x{Plan.Height}, {Plan.Fps} a second, " +
                $"{Plan.MostRate / 1e6:0.#} Mbit/s, H.264 {Plan.Profile}{(refused.Count > 0 ? ", refused: " + string.Join(", ", refused) : string.Empty)}");
        }

        /// <summary>eAVEncH264VProfile: constrained high, high, main and
        /// constrained baseline.</summary>
        private uint Profiles => Plan.Profile switch { "640c" => 257, "6400" => 100, "4d00" => 77, _ => 256 };

        // ─────────────────────────────────────────────
        //  In, on the capture's thread
        // ─────────────────────────────────────────────

        public nint Next(long now) => _feed.Next(now) is >= 0 and var place ? _textures[place] : 0;

        public void Submit(long number, bool key, bool fresh, long now) => _feed.Give(new FedPicture(number, key, _rate, now));

        public void SetRate(int rate) => _rate = Math.Max(rate, LeastRate);

        // ─────────────────────────────────────────────
        //  In, on the feed's thread
        // ─────────────────────────────────────────────

        private bool Take(FedPicture picture)
        {
            nint buffer = 0, sample = 0;
            try
            {
                Com.Check(MFCreateDXGISurfaceBuffer(in IID_ID3D11Texture2D, _textures[picture.Number % PictureFeed.Places], 0, 0, out buffer), "MFCreateDXGISurfaceBuffer");
                uint length; // Qualcomm's encoder reads the buffer's length
                Com.Check(((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(buffer, 7))(buffer, &length), "GetMaxLength");
                SetLength(buffer, length);
                sample = Sample(buffer, picture.Number, Plan.Fps);
                int hr;
                lock (_gate)
                {
                    if (Math.Abs(picture.Rate - _told) > _told / 50) Tell(_codec, MeanBitRate, (uint)(_told = picture.Rate));
                    if (picture.Key) Tell(_codec, ForceKeyFrame, 1u);
                    hr = ((delegate* unmanaged[Stdcall]<nint, uint, nint, uint, int>)Slot(_transform, 24))(_transform, _inStream, sample, 0);
                }
                if (hr == NotAccepting) return false;
                Com.Check(hr, "ProcessInput");
                return true;
            }
            finally
            {
                Release(ref buffer);
                Release(ref sample);
            }
        }

        // ─────────────────────────────────────────────
        //  Out, on its own thread
        // ─────────────────────────────────────────────

        private void Listen()
        {
            const uint NeedInput = 601, HaveOutput = 602;
            try
            {
                while (true)
                {
                    nint e;
                    int hr = ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(_events, 3))(_events, 0, &e);
                    if (hr == Shutdown) return;
                    Com.Check(hr, "GetEvent");
                    uint type = 0;
                    int status = 0;
                    ((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(e, 33))(e, &type);
                    ((delegate* unmanaged[Stdcall]<nint, int*, int>)Slot(e, 35))(e, &status);
                    Release(ref e);
                    Com.Check(status, "encoder event " + type);
                    if (type == NeedInput) _feed.Asked();
                    else if (type == HaveOutput) TakeOutput();
                }
            }
            catch (Exception e)
            {
                _feed.Fail(e.Message);
            }
        }

        private void TakeOutput()
        {
            var output = new MftOutput { Stream = _outStream };
            uint status;
            int hr;
            lock (_gate)
            {
                hr = ((delegate* unmanaged[Stdcall]<nint, uint, uint, MftOutput*, uint*, int>)Slot(_transform, 25))(_transform, 0, 1, &output, &status);
                if (hr == StreamChange)
                {
                    // It names another output type. Take it, and the picture comes with the next event.
                    nint type;
                    Com.Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, int>)Slot(_transform, 14))(_transform, _outStream, 0, &type), "GetOutputAvailableType");
                    hr = ((delegate* unmanaged[Stdcall]<nint, uint, nint, uint, int>)Slot(_transform, 16))(_transform, _outStream, type, 0);
                    Release(ref type);
                    Com.Check(hr, "SetOutputType again");
                    return;
                }
            }
            Release(ref output.Events);
            Com.Check(hr, "ProcessOutput");
            nint buffer = 0;
            try
            {
                long number = NumberOf(output.Sample, Plan.Fps);
                _feed.CameOut(number);
                Com.Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(output.Sample, 41))(output.Sample, &buffer), "ConvertToContiguousBuffer");
                ReadOnlySpan<byte> bytes = Lock(buffer);
                try
                {
                    if (Number(output.Sample, CleanPoint) != 0 && !H264Headers.StartWith(bytes)) bytes = H264Headers.InFront(Headers(), bytes);
                    _out(bytes, number);
                }
                finally { Unlock(buffer); }
            }
            finally
            {
                Release(ref buffer);
                Release(ref output.Sample);
            }
            if (_began == 0) return;
            SdlDiagLog.WriteLine($"REMOTE PLAY encoder: first picture after {Stopwatch.GetElapsedTime(_began).TotalMilliseconds:0} ms, {_opening.TotalMilliseconds:0} of them to open it");
            _began = 0;
        }

        /// <summary>The parameter sets as the output's type holds
        /// them.</summary>
        private byte[] Headers()
        {
            nint type;
            lock (_gate)
                if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(_transform, 18))(_transform, _outStream, &type) < 0) return [];
            try { return Bytes(type, SequenceHeader); }
            finally { Release(ref type); }
        }

        // ─────────────────────────────────────────────
        //  The end
        // ─────────────────────────────────────────────

        /// <summary>Closes it on a thread of its own. NVIDIA's takes five
        /// seconds now and then when a picture is on its way out.</summary>
        public void Dispose() => new Thread(Close) { IsBackground = true, Name = "Remote Play encoder closes" }.Start();

        private void Close()
        {
            const int LongestClose = 6000;
            long began = Stopwatch.GetTimestamp();
            for (int waited = 0; waited < 500 && Fault == null && _feed is { Pending: true }; waited += 5) Thread.Sleep(5);
            _feed?.End(500);
            if (_transform != 0)
            {
                Message(_transform, EndStreaming);
                Message(_transform, Flush);
            }
            // IMFActivate::ShutdownObject. It ends the wait for the next event.
            if (_activate != 0) ((delegate* unmanaged[Stdcall]<nint, int>)Slot(_activate, 34))(_activate);
            if (_feed?.End(LongestClose) == false || _thread is { IsAlive: true } && !_thread.Join(LongestClose))
            {
                SdlDiagLog.WriteLine("REMOTE PLAY encoder: a thread of its did not end, so it is left as it is");
                return;
            }
            Release(ref _events);
            Release(ref _codec);
            Release(ref _transform);
            Release(ref _activate);
            Release(ref _manager);
            for (int i = 0; i < _textures.Length; i++) Release(ref _textures[i]);
            _gpu.Dispose();
            var took = Stopwatch.GetElapsedTime(began);
            if (took.TotalSeconds > 1) SdlDiagLog.WriteLine($"REMOTE PLAY encoder: took {took.TotalMilliseconds:0} ms to close");
        }
    }
}
