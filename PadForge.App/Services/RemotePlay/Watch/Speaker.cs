using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay.Sound;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>What plays sound on this PC until it is disposed of.</summary>
    internal interface ISpeaker : IDisposable
    {
        /// <summary>It is to be opened again, because the user picked another
        /// output or this one is gone.</summary>
        bool Changed { get; }

        /// <summary>It is <see cref="Changed"/> because its output is gone, so
        /// nothing of it is heard any more.</summary>
        bool Unplugged => false;

        /// <summary>The output's ID in Windows, its name, and how many channels it
        /// takes: 2, 6 or 8.</summary>
        (string Id, string Name, int Channels) Output => (string.Empty, string.Empty, RtpOpus.Channels);

        /// <summary>Begins to play.</summary>
        void Start() { }
    }

    /// <summary>Opens a speaker, which plays once it is started. When there is
    /// none, it throws.</summary>
    /// <param name="take">Fills what the speaker plays next: one channel after
    /// the other in the order of Windows, at 48 kHz. Called on a thread of the
    /// speaker's.</param>
    /// <param name="changed">Called when <see cref="ISpeaker.Changed"/> has
    /// become true, on any thread.</param>
    internal delegate ISpeaker SpeakerMaker(SpeakerTake take, Action changed);

    internal delegate void SpeakerTake(Span<float> output);

    /// <summary>
    /// The default output of this PC. Windows makes of the sound whatever the
    /// output wants. It holds 22 ms of it, and no smaller size was to be had. An
    /// output with more than two channels gets all of them, made of 5.1 or 7.1
    /// (<see cref="SpeakerPlaces"/>).
    /// </summary>
    internal sealed class Speaker : ISpeaker, IWaveProvider, IMMNotificationClient
    {
        private const int Millis = 20;

        private readonly MMDeviceEnumerator _devices = new();
        private readonly SpeakerTake _take;
        private readonly Action _said;
        private MMDevice _device;
        private WasapiOut _output;
        /// <summary>Where the sound's channels go, or null for stereo.</summary>
        private SpeakerPlaces _places;
        private float[] _sound = [];
        private volatile bool _changed, _unplugged;

        private Speaker(SpeakerTake take, Action changed) => (_take, _said) = (take, changed);

        public bool Changed => _changed;

        public bool Unplugged => _unplugged;

        public WaveFormat WaveFormat { get; private set; } = WaveFormat.CreateIeeeFloatWaveFormat(RtpOpus.SampleRate, RtpOpus.Channels);

        public (string Id, string Name, int Channels) Output { get; private set; } = (string.Empty, string.Empty, RtpOpus.Channels);

        /// <summary>Throws when there is no output, and when one program keeps
        /// it to itself.</summary>
        internal static ISpeaker Open(SpeakerTake take, Action changed)
        {
            if (AudioEndpointAccess.Refuses) throw new InvalidOperationException("no output is opened here");
            var speaker = new Speaker(take, changed);
            try { speaker.Prepare(); }
            catch
            {
                speaker.Dispose();
                throw;
            }
            return speaker;
        }

        /// <summary>The output that <see cref="Open"/> would take now, without
        /// opening it. Empty when there is none.</summary>
        internal static (string Id, string Name, int Channels) Find()
        {
            if (AudioEndpointAccess.Refuses) return (string.Empty, string.Empty, 0);
            using var devices = new MMDeviceEnumerator();
            var device = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console);
            try
            {
                using var client = device.AudioClient;
                return (device.ID, device.FriendlyName, SpeakerPlaces.Of(client.MixFormat)?.Channels ?? RtpOpus.Channels);
            }
            finally { device.Dispose(); }
        }

        private void Prepare()
        {
            _devices.RegisterEndpointNotificationCallback(this);
            _device = _devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console);
            var stereo = WaveFormat;
            for (bool all = true, opened = false; !opened; all = false)
            {
                _output = new WasapiOut(_device, AudioClientShareMode.Shared, true, Millis);
                _places = all ? SpeakerPlaces.Of(_output.OutputWaveFormat) : null;
                WaveFormat = _places?.Format ?? stereo;
                try
                {
                    _output.Init(this);
                    opened = true;
                }
                catch (Exception e) when (_places != null)
                {
                    SdlDiagLog.WriteLine($"REMOTE PLAY speaker: not in {_places.Output.Channels} channels: " + e.Message);
                    _output.Dispose();                                 // one that failed may not be asked again
                }
            }
            _output.PlaybackStopped += (_, _) =>
            {
                _unplugged = IsGone(() => _device.State);
                Change();
            };
            Output = (_device.ID, _device.FriendlyName, _places?.Channels ?? RtpOpus.Channels);
        }

        public void Start() => _output.Play();

        /// <summary>Whether an output that Windows has stopped was unplugged.
        /// Windows also stops one whose format is changed, and some while the user
        /// picks another one. Those are still there.</summary>
        internal static bool IsGone(Func<DeviceState> state)
        {
            try { return state() != DeviceState.Active; }
            catch (Exception) { return true; }                         // Windows does not know it any more
        }

        private void Change()
        {
            _changed = true;
            _said();
        }

        public int Read(byte[] buffer, int offset, int count)
        {
            Thread.CurrentThread.Priority = ThreadPriority.Highest; // NAudio's thread has the usual one, and 22 ms are soon played
            var output = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(offset, count));
            if (_places is not { AreTheSame: false } places) _take(output);
            else
            {
                int length = output.Length / places.Output.Channels * places.Channels;
                if (_sound.Length < length) _sound = new float[length];
                _take(_sound.AsSpan(0, length));
                places.Play(_sound.AsSpan(0, length), output);
            }
            return count;
        }

        public void Dispose()
        {
            try { _output?.Dispose(); }
            catch (Exception e) { SdlDiagLog.WriteLine("REMOTE PLAY speaker: " + e.Message); }
            _devices.UnregisterEndpointNotificationCallback(this);
            _device?.Dispose();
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
