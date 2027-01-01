using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wasapi.CoreAudioApi.Interfaces;
using NAudio.Wave;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Services.RemotePlay.Sound
{
    /// <summary>
    /// The PC's sound through WASAPI's loopback. The loopback of the default
    /// output hears what the user hears. Some outputs have no volume control of
    /// their own, as HDMI and many USB devices, and Windows turns their sound
    /// down before that loopback hears it. While such an output is turned down,
    /// the loopback of all programs takes its place. That one hears them at
    /// their full level, and on every output of the PC. Windows has it since
    /// version 2004 (OBS Studio, plugins/win-wasapi/plugin-main.cpp). It can also
    /// leave out PadForge and the programs PadForge started.
    ///
    /// <para>An output with more than two channels is heard with all of them, and
    /// stereo is made from those here (<see cref="SoundMix"/>). Windows would
    /// make it 10 dB quieter. The loopback of all programs hears them after
    /// Windows has fitted them to the default output, so it is asked for that
    /// one's channels too, as OBS Studio asks it for its own
    /// (plugins/win-wasapi/win-wasapi.cpp).</para>
    /// </summary>
    internal sealed unsafe class SoundCapture : ISoundCapture, IMMNotificationClient
    {
        /// <summary>Room for sound that waits while this PC is too busy to take
        /// it, in 100 ns. It makes nothing later (Chromium,
        /// media/audio/win/audio_low_latency_input_win.cc).</summary>
        private const long Room = 100 * MediaClock.Millisecond;

        private readonly AutoResetEvent _ready = new(false);
        private readonly MMDeviceEnumerator _devices = new();
        private MMDevice _output;
        private AudioClient _client, _awake;
        private AudioCaptureClient _capture;
        /// <summary>Where the output's channels go, or null for the two that
        /// Windows makes.</summary>
        private SpeakerPlaces _places;
        private float[] _sound = [];
        private volatile bool _changed;
        private bool _turnedDown;

        public bool Changed => _changed;
        public bool WithoutPadForge { get; private init; }
        public int Channels => _places?.Channels ?? RtpOpus.Channels;
        public long TakenAt { get; private set; }

        /// <summary>Throws when there is no output, and when one program keeps
        /// it to itself.</summary>
        internal static ISoundCapture Open() => Open(false, false);

        /// <summary>One that goes on hearing the PC when its output is muted.
        /// Throws where Windows has no loopback of all programs, and a
        /// <see cref="TimeoutException"/> when Windows gives no
        /// answer.</summary>
        internal static ISoundCapture OpenPastMute() => Open(true, false);

        /// <summary>One that leaves out PadForge's own sound. It hears past a
        /// mute, and it stays the right one until the default output has other
        /// channels. Throws where Windows has no loopback of all
        /// programs.</summary>
        internal static ISoundCapture OpenWithoutPadForge() => Open(false, true);

        private static ISoundCapture Open(bool pastMute, bool withoutPadForge)
        {
            if (AudioEndpointAccess.Refuses) throw new InvalidOperationException("no output is opened here");
            // As if the output were turned down now, so the mute that follows is no change.
            var capture = new SoundCapture { _turnedDown = pastMute, WithoutPadForge = withoutPadForge };
            try
            {
                capture._devices.RegisterEndpointNotificationCallback(capture);
                if (!withoutPadForge) capture.Find();
                capture.Start(pastMute);
            }
            catch
            {
                capture.Dispose();
                throw;
            }
            return capture;
        }

        /// <summary>Finds the default output, and whether Windows turns it down
        /// now. From here on a change of either is a
        /// <see cref="Changed"/>.</summary>
        private void Find()
        {
            static bool Down(float volume, bool muted) => muted || volume < 0.995f;
            _output = _devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console);
            try
            {
                var volume = _output.AudioEndpointVolume;
                if (TurnsItselfDown(volume)) return;
                volume.OnVolumeNotification += now => { if (Down(now.MasterVolume, now.Muted) != _turnedDown) _changed = true; };
                _turnedDown |= Down(volume.MasterVolumeLevelScalar, volume.Mute);
            }
            catch (Exception e) { SdlDiagLog.WriteLine("REMOTE PLAY sound: no volume: " + e.Message); }
        }

        /// <summary>Whether an output has volume and mute of its own. Its
        /// loopback hears the sound before both.</summary>
        internal static bool TurnsItselfDown(AudioEndpointVolume volume)
        {
            const EEndpointHardwareSupport Own = EEndpointHardwareSupport.Volume | EEndpointHardwareSupport.Mute;
            return (volume.HardwareSupport & Own) == Own;
        }

        private void Start(bool pastMute)
        {
            _places = PlacesNow(_output);
            Func<AudioClient> open = null;
            if (WithoutPadForge) open = () => OfPrograms(Environment.ProcessId);
            else if (_turnedDown)
            {
                // Process 4 is Windows' own and plays nothing. Chromium leaves out the same one. In PadForge's place, the games
                // it started would be silent.
                open = () => OfPrograms(4);
                try { _client = open(); }
                catch (Exception e) when (!pastMute)
                {
                    SdlDiagLog.WriteLine("REMOTE PLAY sound: not from all programs: " + e.Message);
                    open = null;
                }
            }
            bool programs = open != null;
            open ??= () => _output.AudioClient;
            _client ??= open();
            if (!programs)
            {
                // An output nothing plays on hands over nothing. One stream that is started and never fed keeps it going.
                _awake = _output.AudioClient;
                _awake.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.None, 0, 0, _awake.MixFormat, Guid.Empty);
                _awake.Start();
            }
            try { Ask(); }
            catch (Exception e) when (_places != null)
            {
                SdlDiagLog.WriteLine($"REMOTE PLAY sound: not in {_places.Output.Channels} channels: " + e.Message);
                _places = null;
                _client.Dispose();                                     // one that failed may not be asked again
                _client = open();
                Ask();
            }
            _client.SetEventHandle(_ready.SafeWaitHandle.DangerousGetHandle());
            _capture = _client.AudioCaptureClient;
            _client.Start();
            SdlDiagLog.WriteLine("REMOTE PLAY sound: from " + (WithoutPadForge ? "all programs but PadForge" : programs ? "all programs" : "the default output")
                + (_places is { } places ? $", {places.Output.Channels} channels (0x{places.Output.Mask:X})" : ""));
        }

        /// <summary>Windows makes 48 kHz of whatever the output has, as Sunshine
        /// asks it to (src/platform/windows/audio.cpp), and two channels of one
        /// that has no more. Any other output is heard in its own
        /// ones.</summary>
        private void Ask() => _client.Initialize(AudioClientShareMode.Shared,
            AudioClientStreamFlags.Loopback | AudioClientStreamFlags.EventCallback | AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality,
            Room, 0, _places?.Format ?? WaveFormat.CreateIeeeFloatWaveFormat(RtpOpus.SampleRate, RtpOpus.Channels), Guid.Empty);

        /// <summary>The places of an output's channels, or of the default one's.
        /// Null for stereo, and when there is no output.</summary>
        private static SpeakerPlaces PlacesNow(MMDevice output = null)
        {
            MMDevice found = null;
            try
            {
                using var devices = new MMDeviceEnumerator();
                using var client = (output ?? (found = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console))).AudioClient;
                return SpeakerPlaces.Of(client.MixFormat);
            }
            catch (Exception e)
            {
                SdlDiagLog.WriteLine("REMOTE PLAY sound: no channels: " + e.Message);
                return null;
            }
            finally { found?.Dispose(); }
        }

        public ReadOnlySpan<float> Read(int millis)
        {
            int count = 0, channels = Channels;
            _ready.WaitOne(millis);
            TakenAt = MediaClock.Now;
            while (_capture.GetNextPacketSize() > 0)
            {
                nint packet = _capture.GetBuffer(out int frames, out var flags);
                int samples = frames * channels;
                if (count + samples > _sound.Length) Array.Resize(ref _sound, count + samples);
                var room = _sound.AsSpan(count, samples);
                if ((flags & AudioClientBufferFlags.Silent) != 0) room.Clear();
                else if (_places is { } places) places.Hear(new ReadOnlySpan<float>((void*)packet, frames * places.Output.Channels), room);
                else new ReadOnlySpan<float>((void*)packet, samples).CopyTo(room);
                _capture.ReleaseBuffer(frames);
                count += samples;
            }
            return _sound.AsSpan(0, count);
        }

        public void Dispose()
        {
            try { _devices.UnregisterEndpointNotificationCallback(this); }
            catch (Exception e) { SdlDiagLog.WriteLine("REMOTE PLAY sound: outputs: " + e.Message); }
            _client?.Dispose();
            _awake?.Dispose();
            PcOutputs.Close(_output);
            _devices.Dispose();
            _ready.Dispose();
        }

        // ─────────────────────────────────────────────
        //  The loopback of all programs
        // ─────────────────────────────────────────────

        [DllImport("Mmdevapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void ActivateAudioInterfaceAsync(string path, in Guid iid, void* parameters,
            IActivateAudioInterfaceCompletionHandler handler, out IActivateAudioInterfaceAsyncOperation operation);

        /// <summary>The answer comes on another thread, which only this says is
        /// welcome.</summary>
        [ComImport, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAgileObject { }

        private sealed class Activation : IActivateAudioInterfaceCompletionHandler, IAgileObject
        {
            private readonly ManualResetEventSlim _done = new();
            private object _client;
            private int _result;

            public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation)
            {
                operation.GetActivateResult(out _result, out _client);
                _done.Set();
            }

            public AudioClient Wait()
            {
                if (!_done.Wait(3000)) throw new TimeoutException("no answer");
                Marshal.ThrowExceptionForHR(_result);
                return new AudioClient((IAudioClient)_client);
            }
        }

        /// <summary>Hears all programs but one process and what that started.
        /// Throws on a Windows that has no such loopback.</summary>
        private static AudioClient OfPrograms(int but)
        {
            // AUDIOCLIENT_ACTIVATION_PARAMS: a loopback of processes, which one, and that it is left out with its children.
            uint* all = stackalloc uint[] { 1, (uint)but, 1 };
            // A PROPVARIANT that holds it as a VT_BLOB.
            byte* parameters = stackalloc byte[24];
            new Span<byte>(parameters, 24).Clear();
            *(ushort*)parameters = 65;
            *(uint*)(parameters + 8) = 3 * sizeof(uint);
            *(uint**)(parameters + 16) = all;
            var activation = new Activation();
            ActivateAudioInterfaceAsync(@"VAD\Process_Loopback", new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), parameters, activation, out _);
            return activation.Wait();
        }

        // ─────────────────────────────────────────────
        //  What Windows says about outputs
        // ─────────────────────────────────────────────

        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string id)
        {
            if (flow != DataFlow.Render || role != Role.Console) return;
            if (WithoutPadForge) LookAgain();
            else _changed = true;
        }

        /// <summary>The user set the output up for other speakers. The loopback of
        /// the output breaks then, and that of all programs goes on with the
        /// former channels.</summary>
        public void OnPropertyValueChanged(string id, PropertyKey key)
        {
            var format = PropertyKeys.PKEY_AudioEngine_DeviceFormat;
            if (key.formatId == format.formatId && key.propertyId == format.propertyId) LookAgain();
        }

        /// <summary>Another number of channels is a change. Windows' own thread is
        /// not to wait for an answer of Windows.</summary>
        private void LookAgain() => Task.Run(() =>
        {
            if (PlacesNow()?.Output != _places?.Output) _changed = true;
        });

        public void OnDeviceStateChanged(string id, DeviceState state) { }
        public void OnDeviceAdded(string id) { }
        public void OnDeviceRemoved(string id) { }
    }
}
