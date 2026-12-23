using System.Runtime.InteropServices;
using PadForge.Engine;
using PadForge.Engine.RemotePlay.Media;
using static PadForge.Common.Input.ScreenColor.ScreenDxgi;
using static PadForge.Services.RemotePlay.Picture.MediaFoundation;

namespace PadForge.Services.RemotePlay.Picture
{
    /// <summary>
    /// Windows' own H.264 encoder, which works on the processor, for a viewer
    /// the graphics card has no encoder for. The picture is drawn on the card
    /// as for the other one and read back. It takes one picture at a time, on
    /// a thread of its own.
    ///
    /// <para>Its rate control does not follow a network. It reached a quarter
    /// of a rate it was asked for, and went back up only with a key frame. So
    /// each picture gets its own coarseness (<see cref="PictureQp"/>), and the
    /// next one already has the new rate.</para>
    /// </summary>
    internal sealed unsafe class SoftwareEncoder : IPictureEncoder
    {
        /// <summary>One picture takes 3 ms at 720 lines and 5 at 1080 on a fast
        /// processor. One that is not out by then hangs.</summary>
        private const long Patience = 3 * MediaClock.Second;

        private readonly StreamGpu _gpu;
        private readonly EncodedPicture _out;
        private readonly PictureQp _qp;
        private readonly int _first;
        private readonly MediaWait _wait = new();
        private readonly Thread _thread;
        private nint _transform, _codec, _texture, _readable, _into, _outcome;
        private (long Number, bool Key, bool Fresh, long Given, double Share) _picture;
        private double _share;
        private volatile bool _busy, _over;
        private volatile string _fault;

        public EncoderPlan Plan { get; }
        public string Fault => _fault;

        /// <param name="gpu">The encoder's own share of the device. It goes
        /// with the encoder, also when this fails.</param>
        public SoftwareEncoder(StreamGpu gpu, EncoderPlan plan, int rate, EncodedPicture output)
        {
            const uint Staging = 3, ProcessorReads = 0x20000;
            (_gpu, Plan, _out, _qp) = (gpu, plan, output, new PictureQp(plan.Width * plan.Height));
            try
            {
                _transform = OwnEncoder();
                _codec = Com.Query(_transform, IID_ICodecAPI);
                if (_codec == 0) throw new InvalidOperationException("the encoder has no ICodecAPI");
                SetRate(rate);
                // The properties go in before the types.
                const uint EachPictureItsOwn = 3, NoClock = uint.MaxValue;
                Com.Check(Tell(_codec, RateControlMode, EachPictureItsOwn), "AVEncCommonRateControlMode");
                Com.Check(Tell(_codec, LowLatency, true), "AVLowLatencyMode"); // it holds six pictures back without
                Tell(_codec, BPictures, 0u);
                Tell(_codec, GopSize, NoClock);
                Tell(_codec, WorkerThreads, (uint)Math.Clamp(Environment.ProcessorCount / 2, 1, 8));
                // The first picture has the number that was there before the types.
                _first = _qp.Next(_share, key: true, fresh: true);
                Com.Check(Tell(_codec, PictureQpNow, (ulong)_first), "AVEncVideoEncodeQP");
                // eAVEncH264VProfile: high, main and baseline, of which it uses only what the constrained ones allow.
                uint profile = plan.Profile switch { "640c" or "6400" => 100, "4d00" => 77, _ => 66 };
                if (SetTypes(_transform, 0, 0, plan, profile, plan.MostRate, colors: true) < 0)
                    Com.Check(SetTypes(_transform, 0, 0, plan, profile, plan.MostRate, colors: false), "SetOutputType and SetInputType");
                Com.Check(MFCreateMemoryBuffer((uint)(plan.Width * plan.Height * 2), out _into), "MFCreateMemoryBuffer");
                _outcome = Sample(_into, 0, plan.Fps);
                _texture = gpu.Texture(plan.Width, plan.Height, StreamGpu.FormatNv12, StreamGpu.ShaderDraws);
                _readable = gpu.Texture(plan.Width, plan.Height, StreamGpu.FormatNv12, 0, usage: Staging, access: ProcessorReads);
                Com.Check(Message(_transform, BeginStreaming), "BEGIN_STREAMING");
                Com.Check(Message(_transform, StartOfStream), "START_OF_STREAM");
                _thread = new Thread(Run) { IsBackground = true, Name = "Remote Play encoder", Priority = ThreadPriority.AboveNormal };
                _thread.Start();
                SdlDiagLog.WriteLine($"REMOTE PLAY encoder: on the processor, {plan.Width}x{plan.Height}, {plan.Fps} a second, H.264 {plan.Profile}");
            }
            catch
            {
                Close();
                throw;
            }
        }

        public nint Next(long now)
        {
            if (!_busy) return _texture;
            if (now - _picture.Given > Patience) _fault ??= "a picture did not come out";
            return 0;
        }

        public bool Submit(long number, bool key, bool fresh, long now)
        {
            ((delegate* unmanaged[Stdcall]<nint, nint, nint, void>)Slot(_gpu.Context, 47))(_gpu.Context, _readable, _texture); // CopyResource
            _gpu.Flush();
            _picture = (number, key, fresh, now, _share);
            _busy = true;
            _wait.Wake();
            return true;
        }

        public void SetRate(int rate) => _share = Math.Min(rate, Plan.MostRate) / 8.0 / Plan.Fps;

        public void Dispose()
        {
            _over = true;
            _wait.Wake();
        }

        private void Run()
        {
            // The wait for the card may have taken the wake that says it is over.
            while (!_over)
            {
                if (!_busy)
                {
                    _wait.Rest();
                    continue;
                }
                try { Encode(); }
                catch (Exception e) { _fault ??= e.Message; }
                _busy = false;
            }
            Close();
        }

        private void Encode()
        {
            const int NeedsMore = unchecked((int)0xC00D6D72);
            var (number, key, fresh, _, share) = _picture;
            Com.Check(MFCreateMemoryBuffer((uint)(Plan.Width * Plan.Height * 3 / 2), out nint buffer), "MFCreateMemoryBuffer");
            nint sample = 0;
            int qp = number == 1 ? _first : _qp.Next(share, key, fresh);
            try
            {
                Read(buffer);
                sample = Sample(buffer, number, Plan.Fps);
                Com.Check(Tell(_codec, PictureQpNow, (ulong)qp), "AVEncVideoEncodeQP");
                if (key) Tell(_codec, ForceKeyFrame, 1u);
                Com.Check(((delegate* unmanaged[Stdcall]<nint, uint, nint, uint, int>)Slot(_transform, 24))(_transform, 0, sample, 0), "ProcessInput");
            }
            finally
            {
                Release(ref sample);
                Release(ref buffer);
            }
            while (!_over)
            {
                SetLength(_into, 0);
                var output = new MftOutput { Sample = _outcome };
                uint status;
                int hr = ((delegate* unmanaged[Stdcall]<nint, uint, uint, MftOutput*, uint*, int>)Slot(_transform, 25))(_transform, 0, 1, &output, &status);
                Release(ref output.Events);
                if (hr == NeedsMore) return;
                Com.Check(hr, "ProcessOutput");
                ReadOnlySpan<byte> bytes = Lock(_into);
                try
                {
                    _qp.Took(bytes.Length, qp, share, Number(_outcome, CleanPoint) != 0, fresh);
                    _out(bytes, NumberOf(_outcome, Plan.Fps));
                }
                finally { Unlock(_into); }
            }
        }

        /// <summary>The drawn picture in ordinary memory. The card may still be
        /// at it, and asking again leaves the device to the others, where a wait
        /// inside the call would hold it.</summary>
        private void Read(nint buffer)
        {
            const uint MapRead = 1, DoNotWait = 0x100000;
            const int StillDrawing = unchecked((int)0x887A000A);
            Mapped mapped;
            int hr;
            while ((hr = ((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, Mapped*, int>)Slot(_gpu.Context, 14))(_gpu.Context, _readable, 0, MapRead, DoNotWait, &mapped)) == StillDrawing)
                _wait.Until(MediaClock.Now + MediaClock.Millisecond / 4);
            Com.Check(hr, "Map");
            try
            {
                var into = Lock(buffer, room: true);
                for (int y = 0; y < Plan.Height * 3 / 2; y++) new ReadOnlySpan<byte>(mapped.Data + y * (nint)mapped.Pitch, Plan.Width).CopyTo(into[(y * Plan.Width)..]);
                Unlock(buffer);
                SetLength(buffer, (uint)(Plan.Width * Plan.Height * 3 / 2));
            }
            finally { ((delegate* unmanaged[Stdcall]<nint, nint, uint, void>)Slot(_gpu.Context, 15))(_gpu.Context, _readable, 0); } // Unmap
        }

        /// <summary>D3D11_MAPPED_SUBRESOURCE.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct Mapped { public byte* Data; public uint Pitch, Depth; }

        private void Close()
        {
            if (_transform != 0) Message(_transform, EndStreaming);
            Release(ref _codec);
            Release(ref _transform);
            Release(ref _outcome);
            Release(ref _into);
            Release(ref _readable);
            Release(ref _texture);
            _gpu.Dispose();
            _wait.Dispose();
        }
    }
}
