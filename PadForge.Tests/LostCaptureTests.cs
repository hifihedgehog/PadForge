using System.Collections;
using System.Reflection;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using PadForge.Common.Input;
using PadForge.Services;

namespace PadForge.Tests;

/// <summary>
/// Windows ends a capture with an error when its device takes another format,
/// when Spatial Sound is turned on or off and when the audio service stops.
/// The default device stays the same then, so only the capture's own notice
/// tells that it has to be opened again. This class has the capture itself and
/// Audio Rumble.
/// </summary>
public sealed class LostCaptureTests
{
    const BindingFlags Own = BindingFlags.Instance | BindingFlags.NonPublic;
    const int DeviceInvalidated = unchecked((int)0x88890004), ServiceNotRunning = unchecked((int)0x88890010);

    internal static COMException Invalidated() => new("AUDCLNT_E_DEVICE_INVALIDATED", DeviceInvalidated);
    internal static void Until(Func<bool> condition, string what) => Assert.True(SpinWait.SpinUntil(condition, 15_000), what);

    /// <summary>An audio client whose stream runs until the test lets Windows
    /// end it. Its stop fails then, as it does with the audio service
    /// gone.</summary>
    internal sealed class Client : IAudioClient
    {
        public readonly ManualResetEventSlim Ended = new();
        public (AudioClientShareMode Mode, AudioClientStreamFlags Flags, long Length, long Period) Asked;
        public int Stops;

        public int Initialize(AudioClientShareMode shareMode, AudioClientStreamFlags streamFlags, long hnsBufferDuration,
            long hnsPeriodicity, WaveFormat pFormat, ref Guid audioSessionGuid)
        {
            Asked = (shareMode, streamFlags, hnsBufferDuration, hnsPeriodicity);
            return 0;
        }

        /// <summary>The first thing the capture's thread asks. It waits here
        /// while the stream runs.</summary>
        public int GetBufferSize(out uint bufferSize)
        {
            Ended.Wait(TimeSpan.FromSeconds(30));
            bufferSize = 480;
            return 0;
        }

        public int GetService(Guid interfaceId, out object interfacePointer)
        {
            interfacePointer = null;
            return DeviceInvalidated;
        }

        public int Stop()
        {
            Interlocked.Increment(ref Stops);
            throw new COMException("AUDCLNT_E_SERVICE_NOT_RUNNING", ServiceNotRunning);
        }

        public int GetMixFormat(out IntPtr deviceFormatPointer)
        {
            // The caller frees it.
            var format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
            deviceFormatPointer = Marshal.AllocCoTaskMem(Marshal.SizeOf(format));
            Marshal.StructureToPtr(format, deviceFormatPointer, false);
            return 0;
        }

        public int Start() => 0;
        public int Reset() => 0;
        public long GetStreamLatency() => 0;
        public int GetCurrentPadding(out int currentPadding) { currentPadding = 0; return 0; }
        public int GetDevicePeriod(out long defaultDevicePeriod, out long minimumDevicePeriod) { defaultDevicePeriod = minimumDevicePeriod = 100_000; return 0; }
        public int IsFormatSupported(AudioClientShareMode shareMode, WaveFormat pFormat, IntPtr closestMatchFormat) => 0;
        public int SetEventHandle(IntPtr eventHandle) => 0;
    }

    /// <summary>A capture the test ends.</summary>
    internal sealed class Recorder(bool startFails = false) : IWaveIn
    {
        public int Starts, Disposals;
        public WaveFormat WaveFormat { get; set; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
#pragma warning disable CS0067 // Nothing is captured here.
        public event EventHandler<WaveInEventArgs> DataAvailable;
#pragma warning restore CS0067
        public event EventHandler<StoppedEventArgs> RecordingStopped;

        public void StartRecording()
        {
            Interlocked.Increment(ref Starts);
            if (startFails) throw Invalidated();
        }

        public void StopRecording() { }
        public void Dispose() => Interlocked.Increment(ref Disposals);
        public void End(Exception error) => RecordingStopped?.Invoke(this, new StoppedEventArgs(error));
    }

    // ── The capture ──

    /// <summary>The notice comes although the client's stop fails as well. It
    /// has the error that ended the stream, and no error leaves the capture's
    /// thread, which would end PadForge.</summary>
    [Fact]
    public void ACaptureWindowsEnds_SaysSo_WhenItsStopFailsToo()
    {
        var client = new Client();
        var capture = new EndpointCapture(new AudioClient(client), loopback: true);
        StoppedEventArgs notice = null;
        capture.RecordingStopped += (_, e) => Volatile.Write(ref notice, e);
        capture.StartRecording();
        Assert.False(capture.Lost);
        // What NAudio's loopback asks of the client, 100 ms of sound.
        Assert.Equal((AudioClientShareMode.Shared, AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality
            | AudioClientStreamFlags.Loopback, 1_000_000L, 0L), client.Asked);

        client.Ended.Set();
        Until(() => Volatile.Read(ref notice) != null, "the notice comes");
        Assert.Equal(DeviceInvalidated, notice.Exception.HResult);
        Assert.True(capture.Lost);
        Assert.Equal(1, client.Stops);
    }

    /// <summary>A capture that was told to stop is not lost, whatever its
    /// client answers at the end.</summary>
    [Fact]
    public void ACaptureThatWasToldToStop_BringsNoError()
    {
        var client = new Client();
        var capture = new EndpointCapture(new AudioClient(client));
        StoppedEventArgs notice = null;
        capture.RecordingStopped += (_, e) => Volatile.Write(ref notice, e);
        capture.StartRecording();
        capture.StopRecording();
        client.Ended.Set();
        Until(() => Volatile.Read(ref notice) != null, "the notice comes");
        Assert.Null(notice.Exception);
        Assert.False(capture.Lost);
    }

    // ── Audio Rumble ──

    /// <summary>A running detector whose captures and pauses are the
    /// test's.</summary>
    sealed class Rumble : IDisposable
    {
        public readonly AudioBassDetector Detector;
        public volatile Recorder[] Made = [];
        public volatile int[] Pauses = [];
        public volatile bool NoDevice, StartFails;
        volatile TaskCompletionSource pause;

        public Rumble(bool noDevice = false)
        {
            NoDevice = noDevice;
            Detector = new AudioBassDetector
            {
                NewEnumerator = static () => null,
                NewCapture = () =>
                {
                    if (NoDevice) throw Invalidated();
                    var capture = new Recorder(StartFails);
                    Made = [.. Made, capture];
                    return capture;
                },
                Pause = ms =>
                {
                    var end = new TaskCompletionSource();
                    pause = end;
                    Pauses = [.. Pauses, ms];
                    return end.Task;
                },
            };
            Detector.Start();
            if (!noDevice) FirstStarts();
        }

        public void FirstStarts() => Until(() => Made.Length == 1 && Made[0].Starts == 1, "the first capture starts");

        static FieldInfo Member(string name) => typeof(AudioBassDetector).GetField(name, Own)!;

        /// <summary>Ends the pause and waits until the try after it is
        /// over.</summary>
        public void Try()
        {
            EndPause();
            Until(() => (int)Member("_restartWaits").GetValue(Detector)! == 0, "the pause ends in a try");
            lock (Member("_restartGate").GetValue(Detector)!) { }
        }

        public void EndPause() => pause.SetResult();
        public void LastCaptureRanFor(long ms) => Member("_captureSince").SetValue(Detector, Environment.TickCount64 - ms);
        public void Dispose() => Detector.Dispose();
    }

    /// <summary>The output takes another sound format. The notice comes on the
    /// capture's own thread, so it opens nothing there, and a second one adds
    /// no second try.</summary>
    [Fact]
    public void AudioRumble_OpensALostCaptureAgain_AfterAPause()
    {
        using var rumble = new Rumble();
        rumble.Made[0].End(Invalidated());
        rumble.Made[0].End(Invalidated());
        Assert.Equal(new[] { 500 }, rumble.Pauses);
        Assert.Single(rumble.Made);

        rumble.Try();
        Assert.Equal(2, rumble.Made.Length);
        Until(() => rumble.Made[1].Starts == 1, "the new capture starts");
        Until(() => rumble.Made[0].Disposals == 1, "the lost one is let go");
        Assert.Equal(0, rumble.Made[1].Disposals);
    }

    /// <summary>The audio service stays away, so there is no device to open or
    /// its start fails. The tries get further apart, up to half a minute. The
    /// first that works leaves one capture, and once that one has run a while
    /// its loss starts over at half a second.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AudioRumble_TriesLessAndLessOften_UntilOneWorks(bool noDevice)
    {
        using var rumble = new Rumble();
        if (noDevice) rumble.NoDevice = true;
        else rumble.StartFails = true;
        rumble.Made[0].End(Invalidated());
        for (int n = 1; n < 8; n++)
        {
            int pauses = n;
            Until(() => rumble.Pauses.Length == pauses, "pause " + n);
            rumble.EndPause();
        }
        Until(() => rumble.Pauses.Length == 8, "the last pause");
        Assert.Equal(new[] { 500, 1000, 2000, 4000, 8000, 16000, 30000, 30000 }, rumble.Pauses);

        rumble.NoDevice = false;
        rumble.StartFails = false;
        rumble.Try();
        var works = rumble.Made[^1];
        Until(() => works.Starts == 1, "the capture starts");
        Until(() => rumble.Made.Count(capture => capture.Disposals == 0) == 1, "one capture is left");
        Assert.Equal(0, works.Disposals);

        rumble.LastCaptureRanFor(10_001);
        works.End(Invalidated());
        Assert.Equal(9, rumble.Pauses.Length);
        Assert.Equal(500, rumble.Pauses[^1]);
    }

    /// <summary>The user turns Audio Rumble off during the pause.</summary>
    [Fact]
    public void AudioRumble_TurnedOffDuringThePause_OpensNothing()
    {
        using var rumble = new Rumble();
        rumble.Made[0].End(Invalidated());
        rumble.Detector.Dispose();
        rumble.Try();
        Assert.Single(rumble.Made);
        Until(() => rumble.Made[0].Disposals == 1, "the lost capture is let go");
    }

    /// <summary>Audio Rumble is turned on while Windows has no output, as with
    /// the only headphones switched off. The first output that comes starts it,
    /// and the pause that still runs brings no second capture.</summary>
    [Fact]
    public void AudioRumble_TurnedOnWithoutAnOutput_StartsWhenOneComes()
    {
        using var rumble = new Rumble(noDevice: true);
        Assert.Equal(new[] { 500 }, rumble.Pauses);
        rumble.NoDevice = false;
        rumble.Detector.OnDefaultDeviceChanged(DataFlow.Render, Role.Multimedia, "new");
        rumble.FirstStarts();
        rumble.Try();
        Assert.Single(rumble.Made);
        Assert.Equal(0, rumble.Made[0].Disposals);
    }

    /// <summary>Without an output the tries are half a minute apart after a
    /// while. The first output that comes ends that wait, and when it takes
    /// another sound format a moment later the pause is half a second
    /// again.</summary>
    [Fact]
    public void AudioRumble_CountsTheTriesAnew_ForANewOutput()
    {
        using var rumble = new Rumble(noDevice: true);
        for (int n = 2; n <= 7; n++)
        {
            int pauses = n;
            rumble.EndPause();
            Until(() => rumble.Pauses.Length == pauses, "pause " + n);
        }
        Assert.Equal(30_000, rumble.Pauses[^1]);
        rumble.NoDevice = false;
        rumble.Detector.OnDefaultDeviceChanged(DataFlow.Render, Role.Multimedia, "new");
        rumble.FirstStarts();
        rumble.Made[0].End(Invalidated());
        Assert.Equal(8, rumble.Pauses.Length);
        Assert.Equal(500, rumble.Pauses[^1]);
        rumble.Try();
        Until(() => rumble.Made.Length == 2 && rumble.Made[1].Starts == 1, "the capture is opened again");
    }

    /// <summary>PadForge starts before the audio service does, so no notice of a
    /// new output may come. The pauses bring the capture.</summary>
    [Fact]
    public void AudioRumble_TurnedOnBeforeTheAudioService_TriesUntilItRuns()
    {
        using var rumble = new Rumble(noDevice: true);
        rumble.EndPause();
        Until(() => rumble.Pauses.Length == 2, "the second pause");
        Assert.Equal(new[] { 500, 1000 }, rumble.Pauses);
        rumble.NoDevice = false;
        rumble.Try();
        rumble.FirstStarts();
        Assert.Equal(2, rumble.Pauses.Length);
    }

    /// <summary>An unplugged output ends its capture and brings a new default
    /// device, which has its own way to a new capture. The two together leave
    /// one.</summary>
    [Fact]
    public void AudioRumble_KeepsTheCaptureANewDefaultDeviceBrought()
    {
        using var rumble = new Rumble();
        rumble.Made[0].End(Invalidated());
        rumble.Detector.OnDefaultDeviceChanged(DataFlow.Render, Role.Multimedia, "new");
        Until(() => rumble.Made.Length == 2 && rumble.Made[1].Starts == 1, "the new device's capture starts");
        rumble.Try();
        Assert.Equal(2, rumble.Made.Length);
        Until(() => rumble.Made[0].Disposals == 1, "the lost one is let go");
        Assert.Equal(0, rumble.Made[1].Disposals);
    }
}

/// <summary>A voice macro's microphone whose capture Windows ends. The session
/// around it ends too, and its microphone is built again after a pause.
/// </summary>
[Collection("SettingsManagerStatics")]
public sealed class LostVoiceCaptureTests
{
    const BindingFlags Own = BindingFlags.Instance | BindingFlags.NonPublic;
    static readonly Type Service = typeof(VoiceMacroService);
    static readonly Type SessionType = Service.GetNestedType("Session", BindingFlags.NonPublic)!;

    sealed class Sink : IVoicePcmSink
    {
        public int Disposals;
        public void Write(ReadOnlySpan<byte> pcm16k) { }
        public void Dispose() => Disposals++;
    }

    /// <summary>The pause doubles with each loss in a row, and a capture that
    /// ran for ten seconds starts the row over.</summary>
    [Theory]
    [InlineData(0, 0, 500, 1)]
    [InlineData(3, 0, 4000, 4)]
    [InlineData(3, 10_001, 500, 1)]
    public void ALostCapture_EndsItsSession_AndItsMicrophoneWaits(int lossesBefore, int ranMs, int pause, int losses)
    {
        const string Key = "ep:mic";
        var service = (VoiceMacroService)Activator.CreateInstance(Service, nonPublic: true)!;
        object Get(string name) => Service.GetField(name, Own)!.GetValue(service)!;
        void Retire() => Service.GetMethod("RetireSessions", Own)!.Invoke(service, [0]);
        try
        {
            var capture = new LostCaptureTests.Recorder();
            var sink = new Sink();
            object session = Activator.CreateInstance(SessionType, true)!;
            void Set(string name, object value) => SessionType.GetField(name)!.SetValue(session, value);
            Set("Key", Key);
            Set("DisplayName", "mic");
            Set("Sink", sink);
            Set("Losses", lossesBefore);
            Set("BuiltAt", Environment.TickCount64 - ranMs);
            Assert.Same(capture, Service.GetMethod("StartSessionCapture", Own)!.Invoke(service, [capture, session, "mic"]));
            Set("Capture", capture);
            var sessions = (IDictionary)Get("_sessions");
            sessions.Add(Key, session);
            var wanted = (HashSet<string>)Get("_lastDesired");
            wanted.Add(Key);
            var wake = (AutoResetEvent)Get("_wake");

            // A stream that ends without an error was told to, and is not lost.
            capture.End(null);
            Retire();
            Assert.Equal((1, 0), (sessions.Count, capture.Disposals));

            wake.Reset();
            capture.End(LostCaptureTests.Invalidated());
            Assert.True(wake.WaitOne(0), "the worker is woken");
            long before = Environment.TickCount64;
            Retire();
            long after = Environment.TickCount64;
            Assert.Empty(sessions);
            Assert.Equal((1, 1), (capture.Disposals, sink.Disposals));
            var waits = (Dictionary<string, (long Until, int Fails)>)Get("_buildBackoff");
            var (until, fails) = waits[Key];
            Assert.InRange(until, before + pause, after + pause);
            Assert.Equal(losses, fails);

            // An unplugged microphone takes its wait along, so plugged in
            // again it is built at once.
            wanted.Clear();
            Retire();
            Assert.Empty(waits);
        }
        finally { service.Dispose(); }
    }
}

/// <summary>The captures a pass looks after: the system sound a pad plays as
/// tones or on its Wii speaker, and the microphone behind a virtual pad. The
/// next pass opens a lost one again, and leaves one that works alone.</summary>
[Collection("AudioProfileLifecycle")]
public sealed class LostMirrorCaptureTests
{
    const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;

    [Theory]
    [InlineData(typeof(HapticToneService))]
    [InlineData(typeof(WiiSpeakerService))]
    public void TheNextPass_LetsGoOfALostMirror(Type service)
    {
        OnAMirror(service, "speakers", "speakers", (client, capture, passLeavesIt) =>
        {
            capture.StartRecording();
            Assert.True(passLeavesIt());
            client.Ended.Set();
            LostCaptureTests.Until(() => capture.Lost, "Windows ends the capture");
            Assert.False(passLeavesIt());
        });
    }

    /// <summary>A mirror of the default output moves when Windows plays to
    /// another one. It stays while the default is the same and while there is
    /// none, and a mirror of a chosen output does not even ask.</summary>
    [Theory]
    [InlineData(typeof(HapticToneService), "", "headphones", false)]
    [InlineData(typeof(HapticToneService), "", "speakers", true)]
    [InlineData(typeof(HapticToneService), "", null, true)]
    [InlineData(typeof(HapticToneService), "speakers", "headphones", true)]
    [InlineData(typeof(WiiSpeakerService), "", "headphones", false)]
    [InlineData(typeof(WiiSpeakerService), "", "speakers", true)]
    [InlineData(typeof(WiiSpeakerService), "", null, true)]
    [InlineData(typeof(WiiSpeakerService), "speakers", "headphones", true)]
    public void AMirrorOfTheDefaultOutput_MovesWithIt(Type service, string source, string output, bool stays)
    {
        int asked = OnAMirror(service, source, output, (_, _, passLeavesIt) => Assert.Equal(stays, passLeavesIt()));
        Assert.Equal(source == "" ? 1 : 0, asked);
    }

    /// <summary>Runs a test on a sink whose mirror of the speakers is on, while
    /// Windows plays to <paramref name="output"/>. The sink has no mixer, so a
    /// pass that opens its mirror again stops there and reaches no device.
    /// Returns how often the passes asked for the default output.</summary>
    static int OnAMirror(Type service, string source, string output, Action<LostCaptureTests.Client, EndpointCapture, Func<bool>> test)
    {
        FieldInfo Shared(string name) => service.GetField(name, Static)!;
        var sinks = (IList)Shared("_sinks").GetValue(null)!;
        object gate = Shared("_lock").GetValue(null)!;
        object suppressed = Shared("_suppressed").GetValue(null);
        var config = AudioPassthroughService.PassthroughConfigProvider;
        var defaultOutput = EndpointCapture.DefaultOutputId;
        Assert.Empty(sinks);

        int asked = 0;
        var pad = Guid.NewGuid();
        var client = new LostCaptureTests.Client();
        var capture = new EndpointCapture(new AudioClient(client), loopback: true);
        var sinkType = service.GetNestedType("Sink", BindingFlags.NonPublic)!;
        FieldInfo Of(string name) => sinkType.GetField(name)!;
        object sink = Activator.CreateInstance(sinkType, true)!;
        Of("DeviceGuid").SetValue(sink, pad);
        Of("MirrorOn").SetValue(sink, true);
        Of("MirrorSourceId").SetValue(sink, source);
        Of("MirrorEndpointId").SetValue(sink, "speakers");
        Of("MirrorCapture").SetValue(sink, capture);
        try
        {
            AudioPassthroughService.PassthroughConfigProvider = _ => new[] { (pad, true, source) };
            EndpointCapture.DefaultOutputId = () => { asked++; return output; };
            Shared("_suppressed").SetValue(null, false);
            lock (gate) sinks.Add(sink);
            test(client, capture, () =>
            {
                service.GetMethod("ReconcileMirrors", Static)!.Invoke(null, null);
                bool on = (bool)Of("MirrorOn").GetValue(sink)!;
                Assert.Same(on ? capture : null, Of("MirrorCapture").GetValue(sink));
                return on;
            });
            return asked;
        }
        finally
        {
            client.Ended.Set();
            lock (gate) sinks.Remove(sink);
            Shared("_suppressed").SetValue(null, suppressed);
            EndpointCapture.DefaultOutputId = defaultOutput;
            AudioPassthroughService.PassthroughConfigProvider = config;
        }
    }

    [Fact]
    public void TheNextPass_OpensTheVirtualPadsMicrophoneAgain()
    {
        const int Slot = 14;
        var feeds = (IDictionary)typeof(AudioPassthroughService).GetField("_personaFeeds", Static)!.GetValue(null)!;
        object gate = typeof(AudioPassthroughService).GetField("_personaFeedLock", Static)!.GetValue(null)!;
        var factory = AudioPassthroughService.PersonaMicCaptureFactory;
        var feed = new AudioPassthroughService.PersonaFeed { Owner = new(), Slot = Slot, Published = true, RouteGeneration = 1 };
        // A wired DualShock 4: Windows has its microphone, and no reader of its
        // own starts for it.
        var pads = new List<(Guid Guid, string Path, bool IsBt, bool IsDs4)> { (Guid.NewGuid(), "managed-input", false, true) };
        var clients = new List<LostCaptureTests.Client>();
        void Pass() => AudioPassthroughService.RefreshPersonaTargets(feed, Slot, 1, pads);
        object previous;
        lock (gate) { previous = feeds[Slot]; feeds[Slot] = feed; }
        try
        {
            AudioPassthroughService.PersonaMicCaptureFactory = _ =>
            {
                var client = new LostCaptureTests.Client();
                clients.Add(client);
                return new EndpointCapture(new AudioClient(client));
            };
            Pass();
            Pass();
            var first = Assert.IsType<EndpointCapture>(feed.Mic);
            Assert.Single(clients);

            clients[0].Ended.Set();
            LostCaptureTests.Until(() => first.Lost, "Windows ends the capture");
            Pass();
            Assert.Equal(2, clients.Count);
            Assert.NotSame(first, feed.Mic);
            Assert.False(Assert.IsType<EndpointCapture>(feed.Mic).Lost);
        }
        finally
        {
            foreach (var client in clients) client.Ended.Set();
            pads.Clear();
            Pass(); // lets go of the microphone
            AudioPassthroughService.PersonaMicCaptureFactory = factory;
            feed.Retired = true;
            lock (gate) { if (previous == null) feeds.Remove(Slot); else feeds[Slot] = previous; }
        }
    }
}
