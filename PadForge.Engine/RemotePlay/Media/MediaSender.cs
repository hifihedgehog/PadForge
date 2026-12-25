namespace PadForge.Engine.RemotePlay.Media;

/// <summary>
/// One viewer's picture and sound as RTP, and the answers to what the viewer
/// says about them. Encoded pictures and Opus packets go in on their own
/// threads, RTCP comes in from the carrier's thread, and plain packets go
/// out through <see cref="IRtpPath"/>. A browser session and a Remote Link
/// session use this class alike.
///
/// The locks are taken in one order: this one's, the line's, the rate's.
/// </summary>
public sealed class MediaSender : IDisposable
{
    /// <summary>A picture asked for again within this time is the same request (libwebrtc video/encoder_rtcp_feedback.cc, kMinKeyframeSendIntervalMs).</summary>
    private const long KeyFrameInterval = 300 * MediaClock.Millisecond;
    /// <summary>
    /// A lost packet goes again twice. When a single repair is lost as well, the picture waits until the receiver asks
    /// again, and one that does not know its round trip, like Safari 26 and Firefox, waits 100 ms for that. The rate
    /// control takes repairs out of the picture's share. Selkies does the same (crates/selkies-rtc/src/rtp/sender.rs).
    /// </summary>
    private const int RepairCopies = 2;
    /// <summary>
    /// Between two sender reports. The 5 s of RFC 3550 6.2 are the usual least time, and RFC 4585 3.4 drops it for
    /// sessions with feedback. On a still screen without sound the reports are all that is sent, and a viewer that
    /// hears nothing for a second takes the way for broken.
    /// </summary>
    private const long ReportInterval = MediaClock.Second / 4;

    private readonly IRtpPath _path;
    private readonly MediaPlan _plan;
    private readonly RtpStream _video, _repair, _audio;
    private readonly SendHistory _history = new();
    private readonly PacketLine _line;
    private readonly MediaWait _wait = new();
    private readonly object _gate = new();
    private readonly byte[] _packet;
    private long _nextReport, _lastKeyFrame = long.MinValue / 2, _roundTrip;
    private uint _audioTimestamp;
    private ushort _running;
    private bool _audioRuns, _started;
    private volatile bool _ended;

    /// <summary>The viewer needs a key frame. Called on the carrier's thread.</summary>
    public Action KeyFrameWanted;

    public RateControl Rate { get; }

    /// <summary>Seconds of picture that still wait to leave.</summary>
    public double Waiting => _line.Seconds;

    public MediaSender(IRtpPath path, MediaPlan plan, RateControl rate)
    {
        _path = path;
        _plan = plan;
        Rate = rate;
        _packet = new byte[path.MaxPacket + IRtpPath.Tail];
        _line = new PacketLine(rate, _packet.Length, Leave);
        _video = new RtpStream(plan.VideoSsrc, 90000, plan.VideoExtensions);
        if (Math.Max(plan.Repair, plan.HevcRepair) >= 0) _repair = new RtpStream(plan.RepairSsrc, 90000, plan.VideoExtensions);
        if (plan.Audio >= 0) _audio = new RtpStream(plan.AudioSsrc, RtpOpus.SampleRate, plan.AudioExtensions);
    }

    /// <summary>Starts the thread that sends what waits in the line, and the reports.</summary>
    public void Start()
    {
        _started = true;
        new Thread(Run) { IsBackground = true, Name = "Remote Play sending", Priority = ThreadPriority.AboveNormal }.Start();
    }

    private void Run()
    {
        while (!_ended)
        {
            try { _wait.Until(Pump(MediaClock.Now)); }
            catch (Exception e)
            {
                SdlDiagLog.WriteLine("REMOTE PLAY sending: " + e);
                _wait.Until(MediaClock.Now + 10 * MediaClock.Millisecond);
            }
        }
        _wait.Dispose();
    }

    /// <summary>Sends what is due. Returns when to call again, which is no later than the next report.</summary>
    internal long Pump(long now)
    {
        Report(now);
        return Math.Min(_line.Send(now), _nextReport);
    }

    /// <summary>Puts one encoded picture in the line. The time is the moment it was on the PC's screen.</summary>
    /// <param name="codec">How it is encoded. HEVC goes only to a receiver whose plan has a type for it, and one that
    /// takes the place of the other begins with a key frame.</param>
    public void SendVideo(ReadOnlySpan<byte> picture, long time, PictureCodec codec = PictureCodec.H264)
    {
        bool hevc = codec == PictureCodec.Hevc;
        int type = hevc ? _plan.Hevc : _plan.Video;
        uint timestamp = _video.Timestamp(time);
        // Room for the repair header, so a packet sent again fits as well.
        int most = _path.MaxPacket - _video.HeaderLength - (_repair != null ? 2 : 0);
        RtpPayload send = (payload, last) =>
        {
            byte[] packet = _line.Rent();
            lock (_gate) _line.Add(packet, _video.Write(packet, type, payload, last, timestamp), _video, false);
        };
        if (hevc) RtpH265.Split(picture, most, send); else RtpH264.Split(picture, most, send);
        _wait.Wake();
    }

    /// <summary>Sends one Opus packet, past the line. The time is the moment its first sample was heard on the PC.</summary>
    public void SendAudio(ReadOnlyMemory<byte> opus, long time)
    {
        if (_audio == null) return;
        lock (_gate)
        {
            // Timestamps count samples. After a pause or a jump of more than 20 ms, they catch up with the clock.
            uint expected = _audio.Timestamp(time);
            if (!_audioRuns || Math.Abs((int)(expected - _audioTimestamp)) > 2 * RtpOpus.FrameSamples) _audioTimestamp = expected;
            _audioRuns = true;
            _audio.Anchor(time, _audioTimestamp);
            int length = _audio.Write(_packet, _plan.Audio, opus.Span, false, _audioTimestamp);
            _audioTimestamp += RtpOpus.FrameSamples;
            Leave(_packet, length, _audio);
        }
    }

    /// <summary>
    /// Sends one packet. The number that counts the packets of all streams, the send time and the copy for a repeat
    /// belong to this moment. With an earlier time the wait in the line would look like a queue on the network. An
    /// earlier copy would hold another number than the packet that went out, and without a repair stream one sequence
    /// number would then carry two texts, which AES-GCM must never do.
    /// </summary>
    private void Leave(byte[] packet, int length, RtpStream stream)
    {
        lock (_gate)
        {
            // Firefox takes the number on the picture alone. A packet without it is never reported, so it does not count.
            if (stream.Numbered)
            {
                stream.Number(packet, _running);
                Rate.OnSent(_running++, length, stream == _repair, MediaClock.Now);
            }
            if (stream == _video) _history.Keep(packet.AsSpan(0, length));
            _path.SendRtp(packet, length);
        }
    }

    /// <summary>Takes one plain compound RTCP packet from the viewer.</summary>
    public void OnRtcp(ReadOnlySpan<byte> compound)
    {
        long now = MediaClock.Now;
        var said = RtcpReader.Read(compound, now);
        foreach (long trip in said.RoundTrips) if (trip >= 0) _roundTrip = trip;
        if (said.Arrivals.Count > 0) Rate.OnArrivals(said.Arrivals, now);
        foreach (var (ssrc, sequence) in said.Lost) if (ssrc == _plan.VideoSsrc) Resend(sequence, now);
        if (said.Lost.Count > 0) _wait.Wake();
        if (said.KeyFrame && now - _lastKeyFrame >= KeyFrameInterval)
        {
            _lastKeyFrame = now;
            KeyFrameWanted?.Invoke();
        }
        foreach (var (receiver, clock) in said.Clocks)
            lock (_gate) _path.SendRtcp(_packet, RtcpWriter.ClockEcho(_packet, _plan.VideoSsrc, receiver, clock));
    }

    private void Resend(ushort sequence, long now)
    {
        lock (_gate)
        {
            if (!_history.TryTake(sequence, now, _roundTrip, out var lost)) return;
            int type = (lost[1] & 127) == _plan.Hevc ? _plan.HevcRepair : _plan.Repair;
            for (int copies = RepairCopies; copies > 0; copies--)
            {
                if (type >= 0)
                {
                    byte[] packet = _line.Rent();
                    _line.Add(packet, _repair.WriteRepair(packet, type, lost), _repair, true);
                    continue;
                }
                lost.CopyTo(_packet);                                  // the same bytes under the same number, so nothing in it may be written again
                _path.SendRtp(_packet, lost.Length);
            }
        }
    }

    private void Report(long now)
    {
        lock (_gate)
        {
            if (now < _nextReport) return;
            _nextReport = now + ReportInterval;
            _path.SendRtcp(_packet, _video.WriteReport(_packet, MediaPlan.Name, now));
            if (_audioRuns) _path.SendRtcp(_packet, _audio.WriteReport(_packet, MediaPlan.Name, now));
        }
    }

    public void Dispose()
    {
        _ended = true;
        if (_started) _wait.Wake(); else _wait.Dispose();
    }
}
