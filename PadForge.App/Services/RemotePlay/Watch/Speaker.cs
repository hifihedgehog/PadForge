using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>What plays sound on this PC until it is disposed of.</summary>
    internal interface ISpeaker : IDisposable
    {
        /// <summary>It is to be opened again, because the user picked another
        /// output or this one is gone.</summary>
        bool Changed { get; }
    }

    /// <summary>Opens a speaker. When there is none, it throws.</summary>
    /// <param name="take">Fills what the speaker plays next: left and right by
    /// turns, at 48 kHz. Called on a thread of the speaker's.</param>
    /// <param name="changed">Called when <see cref="ISpeaker.Changed"/> has
    /// become true, on any thread.</param>
    internal delegate ISpeaker SpeakerMaker(SpeakerTake take, Action changed);

    internal delegate void SpeakerTake(Span<float> output);

    /// <summary>
    /// The default output of this PC. Windows makes of the sound whatever the
    /// output wants. It holds 22 ms of it, and no smaller size was to be had.
    /// </summary>
    internal sealed class Speaker : ISpeaker, IWaveProvider, IMMNotificationClient
    {
        private const int Millis = 20;

        private readonly MMDeviceEnumerator _devices = new();
        private readonly SpeakerTake _take;
        private readonly Action _said;
        private WasapiOut _output;
        private volatile bool _changed;

        private Speaker(SpeakerTake take, Action changed) => (_take, _said) = (take, changed);

        public bool Changed => _changed;

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(RtpOpus.SampleRate, RtpOpus.Channels);

        /// <summary>Throws when there is no output, and when one program keeps
        /// it to itself.</summary>
        internal static ISpeaker Open(SpeakerTake take, Action changed)
        {
            if (AudioEndpointAccess.Refuses) throw new InvalidOperationException("no output is opened here");
            var speaker = new Speaker(take, changed);
            try { speaker.Start(); }
            catch
            {
                speaker.Dispose();
                throw;
            }
            return speaker;
        }

        private void Start()
        {
            _devices.RegisterEndpointNotificationCallback(this);
            _output = new WasapiOut(AudioClientShareMode.Shared, true, Millis);
            _output.PlaybackStopped += (_, _) => Change(); // it was unplugged
            _output.Init(this);
            _output.Play();
        }

        private void Change()
        {
            _changed = true;
            _said();
        }

        public int Read(byte[] buffer, int offset, int count)
        {
            Thread.CurrentThread.Priority = ThreadPriority.Highest; // NAudio's thread has the usual one, and 22 ms are soon played
            _take(MemoryMarshal.Cast<byte, float>(buffer.AsSpan(offset, count)));
            return count;
        }

        public void Dispose()
        {
            try
            {
                _output?.Dispose();
                _devices.UnregisterEndpointNotificationCallback(this);
            }
            catch (Exception e) { SdlDiagLog.WriteLine("REMOTE PLAY speaker: " + e.Message); }
            _devices.Dispose();
        }

        // ─────────────────────────────────────────────
        //  What Windows says about outputs
        // ─────────────────────────────────────────────

        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string id)
        {
            if (flow == DataFlow.Render && role == Role.Console) Change();
        }

        public void OnDeviceStateChanged(string id, DeviceState state) { }
        public void OnDeviceAdded(string id) { }
        public void OnDeviceRemoved(string id) { }
        public void OnPropertyValueChanged(string id, PropertyKey key) { }
    }
}
