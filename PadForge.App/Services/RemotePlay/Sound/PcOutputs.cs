using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using PadForge.Common.Input;
using PadForge.Engine;

namespace PadForge.Services.RemotePlay.Sound
{
    /// <summary>The PC's outputs and their mute. Each call throws when the
    /// output refuses, as one that was just plugged in does for a
    /// moment.</summary>
    internal interface IPcOutputs : IDisposable
    {
        /// <summary>The output the PC plays on, by its Windows ID. Null when
        /// there is none.</summary>
        string Default { get; }

        /// <summary>Null while the output is not there.</summary>
        bool? IsMute(string id);

        /// <summary>Whether the output turns its sound off by itself. Windows
        /// does it for the others, and then their loopback is silent
        /// too.</summary>
        bool MutesItself(string id);

        void SetMute(string id, bool on);
    }

    /// <summary>The outputs as Windows has them.</summary>
    internal sealed class PcOutputs : IPcOutputs, IMMNotificationClient
    {
        private readonly MMDeviceEnumerator _devices = new();
        private readonly Dictionary<string, MMDevice> _open = new();
        private readonly Action _news;

        private PcOutputs(Action news) => _news = news;

        /// <param name="news">The PC plays on another output, one is back, or
        /// one that was asked about has its sound turned on. Called on a thread
        /// of Windows, which must not wait.</param>
        internal static IPcOutputs Open(Action news)
        {
            if (AudioEndpointAccess.Refuses) throw new InvalidOperationException("no output is muted here");
            var outputs = new PcOutputs(news);
            outputs._devices.RegisterEndpointNotificationCallback(outputs);
            return outputs;
        }

        public string Default
        {
            get
            {
                if (!_devices.HasDefaultAudioEndpoint(DataFlow.Render, Role.Console)) return null;
                using var output = _devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console);
                return output.ID;
            }
        }

        public bool? IsMute(string id) => Volume(id)?.Mute;

        public bool MutesItself(string id) => SoundCapture.TurnsItselfDown(Volume(id));

        public void SetMute(string id, bool on)
        {
            if (AudioEndpointAccess.Refuses) return;
            Volume(id).Mute = on;
        }

        private AudioEndpointVolume Volume(string id)
        {
            const int NotFound = unchecked((int)0x80070490);
            if (!_open.TryGetValue(id, out var output))
            {
                try { output = _devices.GetDevice(id); }
                catch (Exception e) when (e.HResult == NotFound) { return null; }
                if (output.State != DeviceState.Active) return null;
                output.AudioEndpointVolume.OnVolumeNotification += now => { if (!now.Muted) _news(); };
                _open.Add(id, output);
            }
            return output.AudioEndpointVolume;
        }

        public void Dispose()
        {
            foreach (var output in _open.Values) Close(output);
            _devices.UnregisterEndpointNotificationCallback(this);
            _devices.Dispose();
        }

        /// <summary>Lets go of an output and its volume.</summary>
        internal static void Close(MMDevice output)
        {
            try { output?.Dispose(); }
            catch (Exception e)
            {
                SdlDiagLog.WriteLine("REMOTE PLAY sound: volume: " + e.Message);
                // Their finalizers would throw the same again, and that would end PadForge.
                GC.SuppressFinalize(output.AudioEndpointVolume);
                GC.SuppressFinalize(output);
            }
        }

        // ─────────────────────────────────────────────
        //  What Windows says about outputs
        // ─────────────────────────────────────────────

        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string id)
        {
            if (flow == DataFlow.Render && role == Role.Console) _news();
        }

        public void OnDeviceStateChanged(string id, DeviceState state)
        {
            if (state == DeviceState.Active) _news();
        }

        public void OnDeviceAdded(string id) { }
        public void OnDeviceRemoved(string id) { }
        public void OnPropertyValueChanged(string id, PropertyKey key) { }
    }
}
