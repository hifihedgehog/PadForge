using System.Buffers.Binary;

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
    /// <summary>A packet that goes twice from the start (<see cref="RateControl.Copies"/>) goes again after this time. What took the first one,
    /// like a radio that was gone for a moment, is mostly over by then. A packet of sound goes sooner, because it is needed sooner.</summary>
    private const long CopyAfter = 30 * MediaClock.Millisecond, SoundCopyAfter = 20 * MediaClock.Millisecond;
    /// <summary>Bytes on the wire that tell how fast a far way is. A first picture with fewer goes again until there are so many.</summary>
    private const int Telling = 13_500;
    /// <summary>Seconds of repairs that may wait. A new key picture is there sooner than more of them.</summary>
    private const double MostRepairs = 0.5;
    /// <summary>Below this rate the picture has better use for the bits of the full sound. Above the other one for so long it goes back to that.</summary>
    private const int ThinBelow = 700_000, FullAbove = 1_500_000;
    /// <summary>A line that carries less than this, the sound included, sends no packet of sound twice. The picture needs the bits more.</summary>
    private const int SoundTwiceFrom = 300_000;
    private const long FullAfter = 5 * MediaClock.Second;
    /// <summary>
    /// Between two sender reports. The 5 s of RFC 3550 6.2 are the usual least time, and RFC 4585 3.4 drops it for
    /// sessions with feedback. On a still screen without sound the reports are all that is sent, and a viewer that
    /// hears nothing for a second takes the way for broken.
    /// </summary>
    private const long ReportInterval = MediaClock.Second / 4;
    /// <summary>So many packets get a number until a report comes. Then only every second one does, after as many again only every fourth, and so
    /// on. A short report holds the numbers of 8,000 packets that way. At 1.5 Gbit/s so many leave in the 50 ms between a browser's
    /// reports.</summary>
    private const int Numbers = 256;

    private readonly IRtpPath _path;
    private readonly MediaPlan _plan;
    private readonly RtpStream _video, _repair, _audio;
    private readonly SendHistory _history = new();
    private readonly PacketLine _line;
    private readonly MediaWait _wait = new();
    private readonly object _gate = new();
    private readonly byte[] _packet;
    private readonly Queue<(long Due, ushort Sequence)> _copies = new();
    private readonly Queue<(long Due, byte[] Packet)> _soundCopies = new();
    private long _nextReport, _lastKeyFrame = long.MinValue / 2, _lastAsked = long.MinValue / 2, _roundTrip, _fullSince;
    private uint _audioTimestamp;
    private int _told;
    private long _toldAt = -1, _heardAt;                               // when the first picture had left, 0 once nothing waits for what it tells
    private ushort _running, _firstPacket, _toldTo, _pictureFrom, _newest;
    private int _numbered, _unnumbered;                                // since the last report, and since the last number
    private long _sinceKey;                                            // packets of the picture that left since the last key picture was asked for
    private bool _audioRuns, _started, _hears, _thinForNow, _pictureGoesOn;
    private SoundKind _thin = SoundKind.Thin;
    /// <summary>The most channels that the viewer plays, and how many the PC's sound has.</summary>
    private int _plays = RtpOpus.Channels, _has = RtpOpus.Channels;
    private volatile bool _ended;

    /// <summary>The viewer needs a key frame. Called on the carrier's thread.</summary>
    public Action KeyFrameWanted;
    /// <summary>For tests, whose networks have a clock of their own.</summary>
    internal Func<long> Clock = () => MediaClock.Now;

    public RateControl Rate { get; }

    /// <summary>Seconds for which a new picture would only wait, here or in a long queue on the way.</summary>
    public double Waiting => _line.Seconds + Rate.Drains(Clock());

    /// <summary>Bytes that one encoded picture may have at the most.</summary>
    public int MostPicture => Rate.MostPicture(Clock());

    /// <summary>How the sound goes there now.</summary>
    public SoundKind Sound { get; private set; }

    public MediaSender(IRtpPath path, MediaPlan plan, RateControl rate)
    {
        _path = path;
        _plan = plan;
        Rate = rate;
        Rate.Sound = 0;                                                // until somebody hears it
        Rate.Keeps = path.Keeps;
        _packet = new byte[path.MaxPacket + IRtpPath.Tail];
        _line = new PacketLine(rate, _packet.Length, Leave);
        _video = new RtpStream(plan.VideoSsrc, 90000, plan.VideoExtensions);
        if (Math.Max(plan.Repair, plan.HevcRepair) >= 0) _repair = new RtpStream(plan.RepairSsrc, 90000, plan.VideoExtensions);
        if (plan.Audio >= 0) _audio = new RtpStream(plan.AudioSsrc, RtpOpus.SampleRate, plan.AudioExtensions);
    }

    /// <summary>Starts the thread that sends what waits in the line, and the reports.</summary>
    /// <param name="way">How long the way takes there and back, as far as the handshake showed it, or 0.</param>
    public void Start(long way = 0)
    {
        if (way > 0) Rate.Expect(way);
        _started = true;
        new Thread(Run) { IsBackground = true, Name = "Remote Play sending", Priority = ThreadPriority.AboveNormal }.Start();
    }

    private void Run()
    {
        while (!_ended)
        {
            try { _wait.Until(Pump(Clock())); }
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
        SendCopies(now);
        long next = Math.Min(Math.Min(_line.Send(now), TellAgain(now)), _nextReport);
        lock (_gate)
        {
            if (_copies.TryPeek(out var copy)) next = Math.Min(next, copy.Due);
            if (_soundCopies.TryPeek(out var sound)) next = Math.Min(next, sound.Due);
        }
        return next;
    }

    /// <summary>Sends the packets again that are due for it. One that the receiver asked for meanwhile went already. And when both got lost, the
    /// receiver asks before it can know of this one, so its request is not taken for answered.</summary>
    private void SendCopies(long now)
    {
        lock (_gate)
        {
            while (_copies.TryPeek(out var copy) && copy.Due <= now)
            {
                _copies.Dequeue();
                if (!_history.IsAnswered(copy.Sequence) && _history.TryFind(copy.Sequence, out var packet)) Repeat(copy.Sequence, packet, 1, false);
            }
            while (_soundCopies.TryPeek(out var sound) && sound.Due <= now)
            {
                _soundCopies.Dequeue();
                sound.Packet.CopyTo(_packet, 0);
                _path.SendRtp(_packet, sound.Packet.Length);           // the same bytes under the same number, as in Repeat
            }
        }
    }

    /// <summary>Puts one encoded picture in the line. The time is the moment it was on the PC's screen.</summary>
    /// <param name="codec">How it is encoded. HEVC goes only to a receiver whose plan has a type for it, and one that
    /// takes the place of the other begins with a key frame.</param>
    /// <param name="once">It shows nothing new, it only makes the last picture sharper. So its packets go once also where others go twice:
    /// nobody sees that one came a round trip later.</param>
    public void SendVideo(ReadOnlySpan<byte> picture, long time, PictureCodec codec = PictureCodec.H264, bool once = false)
    {
        bool hevc = codec == PictureCodec.Hevc;
        int type = hevc ? _plan.Hevc : _plan.Video;
        uint timestamp = _video.Timestamp(time);
        // Room for the repair header, so a packet sent again fits as well.
        int most = _path.MaxPacket - _video.HeaderLength - (_repair != null ? 2 : 0);
        RtpPayload send = (payload, last) =>
        {
            byte[] packet = _line.Rent();
            lock (_gate) _line.Add(packet, _video.Write(packet, type, payload, last, timestamp), _video, false, once);
        };
        if (hevc) RtpH265.Split(picture, most, send); else RtpH264.Split(picture, most, send);
        _wait.Wake();
    }

    /// <summary>Whether the viewer hears the PC's sound now. It is said again when the viewer plays another number of channels. The same words
    /// change nothing.</summary>
    /// <param name="thin">The kind it takes on a thin line.</param>
    /// <param name="channels">The most channels it plays.</param>
    public void Hears(bool on, SoundKind thin = SoundKind.Thin, int channels = RtpOpus.Channels)
    {
        lock (_gate)
        {
            if (on && _hears && (thin, channels) == (_thin, _plays)) return;
            bool isThin = on && _hears ? Sound == _thin : (_thinForNow = on && Rate.Guesses) || Rate.Target < ThinBelow;
            (_hears, _thin, _plays) = (on, thin, channels);
            Take(isThin ? thin : on ? Best : SoundKind.Full);
        }
    }

    /// <summary>The kind it takes now of a sound with so many channels.</summary>
    public SoundKind SoundOf(int channels)
    {
        lock (_gate)
        {
            if (channels != _has)
            {
                _has = channels;
                if (Sound != _thin) Take(Best);
            }
            return Sound;
        }
    }

    /// <summary>Sends one Opus packet, past the line. The time is the moment its first sample was heard on the PC.</summary>
    /// <param name="samples">How many samples of each channel it has.</param>
    /// <param name="channels">2, 6 or 8. More than two go only to a receiver whose plan has a type for them.</param>
    public void SendAudio(ReadOnlyMemory<byte> opus, long time, int samples = RtpOpus.FrameSamples, int channels = RtpOpus.Channels)
    {
        int type = channels switch { 6 => _plan.Audio51, 8 => _plan.Audio71, _ => _plan.Audio };
        if (_audio == null || type < 0) return;
        lock (_gate)
        {
            // Timestamps count samples. After a pause or a jump of more than 20 ms, they catch up with the clock. Each packet begins where the
            // last one ended, also one of another kind. The clock is late now and then, and that is no reason to leave one out.
            uint expected = _audio.Timestamp(time);
            if (!_audioRuns || Math.Abs((int)(expected - _audioTimestamp)) > 2 * RtpOpus.FrameSamples) _audioTimestamp = expected;
            _audioRuns = true;
            _audio.Anchor(time, _audioTimestamp);
            int length = _audio.Write(_packet, type, opus.Span, false, _audioTimestamp);
            _audioTimestamp += (uint)samples;
            Leave(_packet, length, _audio);
            if (_soundCopies.Count > 0) _wait.Wake();
            ChooseSound(Clock());
        }
    }

    /// <summary>The full sound or the thin one. A thin line gets the full one back once it has carried enough for five seconds, and a far way that
    /// has just shown how fast it is at once. Where more than two channels are too much, it is stereo as long as that leaves the picture
    /// enough.</summary>
    private void ChooseSound(long now)
    {
        if (!_hears) return;
        int target = Rate.Target;
        var sound = Sound;
        if (_thinForNow)
        {
            if (Rate.Guesses) return;
            _thinForNow = false;
            sound = target < FullAbove ? _thin : Best;
        }
        else if (sound != _thin && target < ThinBelow)
            sound = sound == SoundKind.Full || target + Rate.Sound - Share(SoundKind.Full) < ThinBelow ? _thin : SoundKind.Full;
        if (target < FullAbove || sound == Best) _fullSince = now;
        else if (now - _fullSince > FullAfter) sound = Best;
        Take(sound);
    }

    /// <summary>The fullest kind for a line that is not thin: of what the PC plays as many channels as the viewer plays. More than two come once the
    /// picture has enough beside them.</summary>
    private SoundKind Best
    {
        get
        {
            var most = Math.Min(_plays, _has) switch
            {
                >= 8 when _plan.Audio71 >= 0 => SoundKind.Surround71,
                >= 6 when _plan.Audio51 >= 0 => SoundKind.Surround51,
                _ => SoundKind.Full,
            };
            bool has = RtpOpus.ChannelsOf(Sound) > RtpOpus.Channels;
            return has || Rate.Target + Rate.Sound - Share(most) >= FullAbove ? most : SoundKind.Full;
        }
    }

    private bool SoundGoesTwice => Rate.Copies && Rate.Carries + Rate.Sound >= SoundTwiceFrom;

    /// <summary>What a kind takes out of the rate: the bits of its packets without what the network puts around them.</summary>
    private int Share(SoundKind kind) => (SoundGoesTwice ? 2 : 1) * kind switch
    {
        SoundKind.Full => 150_000, SoundKind.Thin => 30_000, SoundKind.ThinJoined => 40_000, SoundKind.ThinSingle => 50_000,
        SoundKind.Surround51 => 345_000, _ => 480_000,
    };

    /// <summary>Takes that sound, and its share out of the rate.</summary>
    private void Take(SoundKind sound)
    {
        Sound = sound;
        int share = _hears ? Share(sound) : 0;
        if (Rate.Sound != share) Rate.Sound = share;
    }

    /// <summary>
    /// Sends one packet. The number that counts the packets of all streams, the send time and the copy for a repeat
    /// belong to this moment. With an earlier time the wait in the line would look like a queue on the network. An
    /// earlier copy would hold another number than the packet that went out, and without a repair stream one sequence
    /// number would then carry two texts, which AES-GCM must never do.
    /// </summary>
    private void Leave(byte[] packet, int length, RtpStream stream, bool once = false)
    {
        lock (_gate)
        {
            long now = Clock();
            bool picture = stream == _video, first = picture && !_pictureGoesOn, last = picture && (packet[1] & 0x80) != 0;
            if (picture) _pictureGoesOn = !last;
            // Firefox takes the number on the picture alone. A packet without it is never reported, so it does not count.
            if (stream.Numbered)
            {
                ushort? number = GetsNumber(first || last) ? _running++ : null;
                stream.Number(packet, number);
                Rate.OnSent(number, length, stream == _repair, now);
            }
            if (picture)
            {
                _sinceKey++;
                _newest = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(2));
                if (first) _pictureFrom = _newest;
                _history.Keep(packet.AsSpan(0, length), now, _roundTrip, _pictureFrom);
                if (Rate.Copies && !once && RepairOf(packet) >= 0) _copies.Enqueue((now + CopyAfter, _newest));
                if (_toldAt < 0) Tell(_newest, length, last);
            }
            else if (stream == _repair) _history.Went(RtpStream.Repaired(packet), now);
            else if (SoundGoesTwice) _soundCopies.Enqueue((now + SoundCopyAfter, packet.AsSpan(0, length).ToArray()));
            _path.SendRtp(packet, length);
        }
    }

    /// <summary>Whether the receiver is to report this packet. Where its reports are short, a packet stands for those without a number in front of
    /// it. The first one of a picture always has its own, because it tells of a queue, and so has the last one, and each of the few that find out
    /// whether the way there is open again.</summary>
    /// <param name="edge">It is the first or the last one of a picture.</param>
    private bool GetsNumber(bool edge)
    {
        if (_path.ReportsAreShort && !edge && !Rate.Unheard && ++_unnumbered < 1 << Math.Min(_numbered / Numbers, 12)) return false;
        _unnumbered = 0;
        _numbered++;
        return true;
    }

    /// <summary>Counts the bytes of the first picture. When it has too few of them to show how fast a far way is, its packets go again behind it,
    /// all at once.</summary>
    private void Tell(ushort sequence, int length, bool last)
    {
        if (_told == 0) _firstPacket = sequence;
        _told += length + RateControl.Wrapping;
        if (last) Fill(sequence);
    }

    /// <summary>Sends packets of the first picture again, all at once, until enough left together to show how fast a far way is.</summary>
    /// <param name="to">The last one of that picture.</param>
    private void Fill(ushort to)
    {
        for (ushort s = _firstPacket; _told < Telling && Rate.Guesses; s = s == to ? _firstPacket : (ushort)(s + 1))
        {
            if (!_history.TryFind(s, out var packet) || RepairOf(packet) < 0) break;
            Repeat(s, packet, 1, false);
            _told += packet.Length + RateControl.Wrapping;
        }
        (_toldTo, _toldAt) = (to, Rate.Guesses ? Clock() : 0);
    }

    /// <summary>The second picture waits until the first one has told how fast a far way is. That tells nothing when too many of its packets got
    /// lost, or the list that names them. They go once more then, as soon as a list names one that left later, or when no list comes any more.
    /// Returns when to look again.</summary>
    private long TellAgain(long now)
    {
        lock (_gate)
        {
            if (_toldAt <= 0) return long.MaxValue;
            if (!Rate.Guesses || _newest != _toldTo) { _toldAt = 0; return long.MaxValue; }
            // A browser sends a list every 50 to 250 ms (libwebrtc modules/remote_bitrate_estimator/transport_sequence_number_feedback_generator.cc).
            long due = Math.Max(_toldAt + Rate.LeastTrip, _heardAt) + Rate.LeastTrip / 4 + 300 * MediaClock.Millisecond;
            if (now < due && Rate.HeardTo < _toldAt + 5 * MediaClock.Millisecond) return due;
            _told = 0;
            Fill(_toldTo);
            return now;
        }
    }

    /// <summary>Takes one plain compound RTCP packet from the viewer.</summary>
    public void OnRtcp(ReadOnlySpan<byte> compound)
    {
        long now = Clock();
        var said = RtcpReader.Read(compound, now);
        foreach (long trip in said.RoundTrips) if (trip >= 0) _roundTrip = trip;
        if (said.Arrivals.Count > 0)
        {
            lock (_gate) (_numbered, _heardAt) = (0, now);
            Rate.OnArrivals(said.Arrivals, now);
            _wait.Wake();                                              // the line may go faster now
        }
        bool past = false;
        foreach (var (ssrc, sequence) in said.Lost) if (ssrc == _plan.VideoSsrc) past |= Resend(sequence, now);
        if (said.Lost.Count > 0)
        {
            _lastAsked = now;
            if (_line.SecondsAgain > MostRepairs) Restart(now);
            _wait.Wake();
        }
        if (past || said.KeyFrame) Renew(past, now);
        foreach (var (receiver, clock) in said.Clocks)
            lock (_gate) _path.SendRtcp(_packet, RtcpWriter.ClockEcho(_packet, _plan.VideoSsrc, receiver, clock));
    }

    /// <summary>The viewer needs a key picture. A browser asks for one of H.264 when what came behind a missing packet has taken all its places.
    /// With H.265 it does so after three seconds without a picture (libwebrtc video/video_receive_stream2.h, kMaxWaitForFrame).</summary>
    /// <param name="past">It did not ask. But what it did ask for would come too late.</param>
    private void Renew(bool past, long now)
    {
        long since = now - _lastKeyFrame;
        if (_path.Keeps > 0)
        {
            lock (_gate)
            {
                long trip = Rate.LeastTrip, late = since - trip;
                if (_sinceKey > _path.Keeps / 2 && (past || now - _lastAsked < MediaClock.Second + trip))
                    Rate.RanOut(now, late > 30 * MediaClock.Millisecond && late < MediaClock.Second);
                if (since >= KeyFrameInterval)
                {
                    // Nothing in front of the key picture is of use any more. In a browser that has emptied its places a late repair takes one of
                    // them, and the packet that comes for the same place empties them once more, with the key picture in them (packet_buffer.cc,
                    // InsertPacket).
                    _sinceKey = 0;
                    _history.Clear();
                }
            }
        }
        if (since < KeyFrameInterval) return;
        _lastKeyFrame = now;
        KeyFrameWanted?.Invoke();
    }

    /// <summary>Sends a packet again that the receiver asked for. Returns whether none of that helps any more, because a browser has no place left
    /// for it. Then it goes no more. One that only came late is asked for once, so the second request counts, and a key picture helps if none is on
    /// its way already.</summary>
    private bool Resend(ushort sequence, long now)
    {
        long least = Rate.LeastTrip;
        lock (_gate)
        {
            if (_path.Keeps > 0 && _history.IsPast(sequence, _newest, _path.Keeps, now, out bool twice)) return twice && (ushort)(_newest - sequence) < _sinceKey;
            if (!_history.TryTake(sequence, now, Math.Max(_roundTrip, least), out var lost, least * 3 / 4)) return false;
            // A far way that nobody knows yet may be a thin one, and most requests are for what is still on its way then.
            Repeat(sequence, lost, RepairOf(lost) >= 0 && (Rate.Copies || Rate.Guesses) ? 1 : RepairCopies, true);
            return false;
        }
    }

    /// <summary>The type of the repairs for that packet's codec, or -1 when the receiver has none.</summary>
    private int RepairOf(ReadOnlySpan<byte> packet) => (packet[1] & 127) == _plan.Hevc ? _plan.HevcRepair : _plan.Repair;

    /// <summary>Sends a packet that is in the history once more, or twice.</summary>
    /// <param name="asked">The receiver asked for it.</param>
    private void Repeat(ushort sequence, ReadOnlySpan<byte> sent, int copies, bool asked)
    {
        int type = RepairOf(sent);
        for (; copies > 0; copies--)
        {
            if (type >= 0)
            {
                byte[] packet = _line.Rent();
                _line.Add(packet, _repair.WriteRepair(packet, type, sent), _repair, true);
                if (asked) _history.Waits(sequence);
                continue;
            }
            sent.CopyTo(_packet);                                      // the same bytes under the same number, so nothing in it may be written again
            _path.SendRtp(_packet, sent.Length);
        }
    }

    /// <summary>More repairs wait than are worth it. Everything that waits is thrown away, and a new key picture goes on.</summary>
    private void Restart(long now)
    {
        lock (_gate)
        {
            Rate.Skipped(_line.Clear());
            _history.Clear();
            _copies.Clear();
            _pictureGoesOn = false;
            _sinceKey = 0;
        }
        _lastKeyFrame = now;
        KeyFrameWanted?.Invoke();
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
