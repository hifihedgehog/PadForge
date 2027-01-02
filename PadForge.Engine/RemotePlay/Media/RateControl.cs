namespace PadForge.Engine.RemotePlay.Media;

/// <summary>
/// The bit rate the network carries without a waiting line. The receiver
/// says when each packet arrived. A packet's travel time over the least seen
/// lately is the time it stood in a queue on the way (the base delay of RFC
/// 6817 2.4.2, the standing queue of RFC 8289 4). While that is short the
/// rate goes up. When it stays long the rate falls below what arrived. This
/// class knows sizes and times, and nothing of what carries the packets.
/// </summary>
public sealed class RateControl
{
    private const int Slots = 32768;                                         // 0.6 s at 500 Mbit/s, a power of two
    /// <summary>ms of queue that count as one: the least, and the most when somebody else fills it.</summary>
    private const double QueueLeast = 12, QueueMost = 400;
    /// <summary>One list's share in the memory of how much the wait changes, about a second of lists, and the most that one change counts.</summary>
    private const double NoiseShare = 0.05, NoiseMost = 50;
    /// <summary>Seconds over which the unevenness of the way is learned, in which it is forgotten again, and the most ms of it that count. A queue
    /// from here grows much faster than this learns.</summary>
    private const double Learning = 10, Forgetting = 60, UnevenMost = 150;
    /// <summary>The wait after a fall before the next try. It doubles while the network stays as it was.</summary>
    private const long PatienceLeast = MediaClock.Second, PatienceMost = 4 * MediaClock.Second;
    private const long BaseWindow = 10 * MediaClock.Second;
    /// <summary>What a home network gets from the start. More has to be tried.</summary>
    public const int FirstRate = 8_000_000;
    private const double AgainWindow = 0.25 * MediaClock.Second;
    /// <summary>The share of the headers.</summary>
    private const double Headers = 1.05;
    /// <summary>Nearly every network carries this much. Only a queue, or the loss of most packets, shows one that does not.</summary>
    private const double Plain = 1_200_000;
    /// <summary>Below this a packet takes 10 ms or more.</summary>
    private const double Thin = 1_000_000;
    /// <summary>A home network answers within this time. What a way takes beyond it is added to every wait for an answer.</summary>
    private const double NearTrip = 50;
    /// <summary>A way that takes this long is far. A repair over it is seen, and a wrong guess about it is heard of late.</summary>
    private const double FarTrip = 60;
    /// <summary>What a far way gets until it has shown what it carries: 540 lines, with a first picture of about 14 KB.</summary>
    private const int FarRate = 1_700_000;
    /// <summary>So many packets may be on their way that nobody has reported. A browser knows a packet by 16 bits of its number, and after
    /// 32,768 lost ones in a row it opens none any more (RFC 3711 3.3.1). At 800 Mbit/s so many leave in 0.4 s.</summary>
    private const int MostUnheard = 30_000;
    /// <summary>Bits a second that leave then, 20 packets, until one of them is reported.</summary>
    private const double Trickle = 200_000;
    /// <summary>A way counts as clean after so long without a lost packet.</summary>
    private const long CleanLeast = 30 * MediaClock.Second, CleanMost = 480 * MediaClock.Second;
    /// <summary>A packet that is missing behind one which left so much later is lost. Before that it may only be late.</summary>
    private const long Overdue = 10 * MediaClock.Millisecond;
    /// <summary>The most round trips more, and how long it takes until one of them is gone again.</summary>
    private const int MostMore = 3;
    private const long MoreLasts = 60 * MediaClock.Second;
    /// <summary>For so many ms of the rate the largest picture has bits, which is a key picture or the first one of a new scene.</summary>
    private const double Large = 1000 / 30.0;
    /// <summary>Bytes on the wire around a plain packet: its protection, UDP and IP.</summary>
    internal const int Wrapping = 58;

    /// <summary>A packet with a number, and with it those without one that left since the packet before it with one.</summary>
    private struct Sent { public ushort Sequence; public bool Missed; public int Bytes, Packets; public uint Count; public long Time, Before; }
    /// <summary>What one list told. It names <c>Numbers</c> packets, which stand for <c>Packets</c> together, and <c>Lost</c> of them got lost.
    /// <c>BytesTogether</c> left together with the packet before them, and took <c>Apart</c> ms to come.</summary>
    private struct Step { public double Left, Arrived, Apart; public int Bytes, BytesArrived, BytesTogether, Packets, Numbers, Lost; }

    private readonly Sent[] _sent = new Sent[Slots];
    private readonly Step[] _steps = new Step[16];
    private readonly double[] _speeds = new double[10];
    private readonly List<(uint Time, int Delay)> _delays = new();
    // Packets that were missing in a list and may yet come.
    private readonly List<(ushort Sequence, long Time)> _missed = new();
    private readonly int _leastAsked;
    private int _mostAsked;
    private double _sound = 150_000, _least, _most, _rate, _limit = QueueLeast;
    private bool _runs;
    // The clocks: the last feedback and what it said, the least travel time.
    private long _now, _lastSent, _lastFeedback, _lastLeft, _baseTurn;
    private uint _lastArrival;
    private int _base, _baseNew, _baseBefore, _stepAt, _speedAt;
    private double _speed, _pictureTime = 1000 / 60.0;
    private long _speedTime;
    // How much the wait changes from list to list, in ms.
    private double _noise, _lastQueue;
    // The mean wait while the line has room, and how far from it the waits lie on average, in ms, and how many seconds that was watched.
    private double _uneven, _unevenBy, _watched;
    // When a queue stood last.
    private long _fullAt;
    // The least time from a packet's leaving to the list with it, in ms, over the same time as the base.
    private double _trip = double.PositiveInfinity, _tripNew = double.PositiveInfinity;
    /// <summary>Packets, each of which came right behind another one: their bytes, how long they took to come, and how long to leave.</summary>
    private struct Behind { public int Bytes, Apart, Gaps; }
    // Those that left at once, and those that only left sooner than the line carries them, over as many lists as they take to arrive. When the last
    // one left and came.
    private Behind _close, _early;
    private long _before = long.MinValue / 2;
    private uint _came;
    // The last fall. Capacity is what the network carried then, or 0 once it has carried more.
    private long _fallTime, _lastFall = long.MinValue / 2, _tryAgain, _patience = PatienceLeast;
    private double _capacity, _known, _queueAtFall, _rateAtFall, _lossAtFall;
    // All bytes that left, and what of them had left with the last packet that was reported.
    private long _all, _allReported;
    // The same in packets.
    private uint _count, _countReported;
    // What left since the last packet with a number.
    private int _bytes, _packets;
    private bool _full, _drains;
    // The ms of queue that can still be from here: what stood at the fall and what was sent since, less the time in which the network carried it off.
    private double _ours;
    private int _over;
    // A fall for lost packets alone is on trial: from when on its packets count, or 0, how many there were and how many of them got lost.
    private long _trialFrom, _lastLoss = long.MinValue / 2;
    private int _trialPackets, _trialLost;
    // The share this network loses whatever is sent.
    private double _lossHere;
    // From when on the dropouts so far are no more than a tenth of the time.
    private long _dropouts;
    // Packets a second that the way loses while nothing here is too much for it, and since when copies are of no use.
    private double _losses;
    private bool _copies;
    private long _copiesIdle;
    // When the last one got lost, and the seconds from one loss to the next.
    private long _lostAt;
    private double _lostApart;
    // When a packet got lost last, and how long none may be until the way counts as clean.
    private long _goneAt = long.MinValue / 2, _clean;
    // So many round trips more than usual have room, and since when.
    private double _more;
    private long _moreAt;
    private double _mostPicture;
    // Packets that went for the second time.
    private double _again;
    private long _againTime;

    /// <param name="most">Bits per second the encoder may use at most.</param>
    /// <param name="start">What it begins with. 8 Mbit/s is right for a home network.</param>
    /// <param name="least">What it never goes below: ten of the smallest pictures a second. With the thinnest sound and all that is around the
    /// packets a line of 100 kbit/s carries that.</param>
    public RateControl(int most, int start, int least = 30_000)
    {
        _leastAsked = least;
        SetMost(most);
        _rate = Math.Clamp(start * Headers + _sound, _least, _most);
    }

    /// <summary>Bits a second that the sound takes, without what the network puts around a packet.</summary>
    public int Sound
    {
        get { lock (_sent) return (int)_sound; }
        set
        {
            lock (_sent)
            {
                _sound = value;
                SetMost(_mostAsked);
            }
        }
    }

    /// <summary>For how many packets the viewer has places in which it puts pictures together, or 0 where that sets no limit.</summary>
    internal int Keeps { private get; set; }

    /// <summary>
    /// The most the rate may be. While the way loses packets, a browser gets no more than it has places for. What comes behind a missing packet
    /// waits there until the repair is in, a round trip later, beside the torn picture, which may be a large one. When more comes, nothing can be
    /// shown any more before the next key picture (libwebrtc modules/video_coding/packet_buffer.cc and h26x_packet_buffer.cc). Edge showed 3 pictures
    /// a second of 400 Mbit/s over a way of 50 ms there and back that lost one packet in 2,000. Where a key picture loses some of its own, there is
    /// room for a second round trip, or none would ever get through. At 60 pictures a second that makes 187 Mbit/s over such a way, and 127 with the
    /// second one. Where every packet goes twice the copies are the repairs, and only half of all packets take a place.
    /// </summary>
    private double Most(long now) => Math.Clamp(Holds(now), _least, _most);

    private double Holds(long now)
    {
        if (IsClean(now)) return double.PositiveInfinity;
        double large = Math.Max(Picture, Large), wait = Wait(now);
        return Math.Max(Places / (wait + Picture + large), (Places - wait * Line) / large);
    }

    private bool IsClean(long now) => Keeps == 0 || now - _goneAt > _clean;

    private double Places => (_copies ? 2 : 1) * Keeps * 1200 * 8000.0;

    /// <summary>The ms until the repair is in. Edge asks within 5 ms for nine of ten that are missing.</summary>
    private double Wait(long now) => (double.IsInfinity(_trip) ? NearTrip : _trip) * (1 + (_copies ? 0 : Math.Min(1, _losses * Large / 1000)) + More(now)) + 5;

    /// <summary>What the line carries. On a near way that is the most that can come beside a large picture until the repair is in.</summary>
    private double Line => _speed > 0 ? _speed : double.PositiveInfinity;

    private double More(long now) => Math.Max(0, _more - (now - _moreAt) / (double)MoreLasts);

    private double Picture => Math.Min(_pictureTime, NearTrip);

    /// <summary>Bytes that one picture may have. A browser never puts one together that has more packets than it has places. Three quarters of them
    /// leave room for others, and while the way loses packets it is what the others leave. An encoder has to open anew for another number, so this
    /// one changes only by a good part, and once the way is clean.</summary>
    internal int MostPicture(long now)
    {
        lock (_sent)
        {
            if (Keeps == 0) return int.MaxValue;
            double places = Keeps * 1200, most = 0.75 * places;
            if (!IsClean(now)) most = Math.Min(most, places - Math.Min(Holds(now) * (Wait(now) + Picture), Line * Wait(now)) / 8000 / (_copies ? 2 : 1));
            if (most < 0.85 * _mostPicture || most > 1.5 * _mostPicture || most > _mostPicture && IsClean(now)) _mostPicture = most;
            return (int)_mostPicture;
        }
    }

    /// <summary>The way loses packets, and the browser had no more places for what came behind one.</summary>
    /// <param name="again">Nor for the key picture that went then. So there has to be room for one more round trip, for a minute.</param>
    internal void RanOut(long now, bool again)
    {
        lock (_sent)
        {
            IsGone(now);
            if (again) (_more, _moreAt) = (Math.Min(More(now) + 1, MostMore), now);
            _rate = Math.Min(_rate, Most(now));
        }
    }

    /// <summary>A packet got lost. The way counts as clean when none does for half a minute, and for twice as long each time that it was not, since
    /// the first one on a fast line costs a browser the picture for a moment.</summary>
    private void IsGone(long now)
    {
        if (now - _goneAt > 2 * CleanMost) _clean = CleanLeast;
        else if (now - _goneAt > _clean) _clean = Math.Min(2 * _clean, CleanMost);
        _goneAt = now;
    }

    /// <summary>How many ms lie between two pictures now. Only the first packet of each tells of a queue, since the others wait for one
    /// another.</summary>
    public double PictureTime { set { lock (_sent) _pictureTime = value; } }

    /// <summary>Tells how long the way takes there and back, which the handshake showed, before the first packet leaves. A near way begins with
    /// what a home network carries. A far one begins with little, and the first report says how much it may be.</summary>
    public void Expect(long way)
    {
        lock (_sent)
        {
            if (_all > 0) return;
            _trip = way / (double)MediaClock.Millisecond;
            if (_trip >= FarTrip) _rate = Math.Clamp(Math.Min(_rate, FarRate * Headers + _sound), _least, _most);
        }
    }

    /// <summary>Whether it is known what the way carries.</summary>
    public bool KnowsTheWay { get { lock (_sent) return _speed > 0; } }

    /// <summary>Whether a wrong guess about the way is heard of late.</summary>
    public bool IsFar { get { lock (_sent) return _trip >= FarTrip && !double.IsInfinity(_trip); } }

    /// <summary>How long the way takes there and back at the least, as far as it is known. Else 0.</summary>
    internal long LeastTrip { get { lock (_sent) return double.IsInfinity(_trip) ? 0 : (long)(_trip * MediaClock.Millisecond); } }

    /// <summary>Whether the way is far and nobody has heard yet what it carries.</summary>
    public bool Guesses => IsFar && !KnowsTheWay;

    /// <summary>When the newest packet left of those that the receiver has reported.</summary>
    internal long HeardTo { get { lock (_sent) return _lastLeft; } }

    /// <summary>Bits per second the encoder may use now. Packets that go a second time take their share first, so a lost picture is whole again
    /// sooner. Once all of them go twice, half is theirs from the first one on.</summary>
    public int Target { get { lock (_sent) return Left(_copies ? (_rate - _sound) / 2 : _rate); } }

    /// <summary>The same for a picture whose packets go once also where others go twice.</summary>
    public int TargetOnce { get { lock (_sent) return Left(_rate); } }

    /// <summary>What pictures can have for good: half where all packets go twice. Behind a picture that was far larger than asked for, its
    /// copies leave next to nothing of <see cref="Target"/> for a moment, though the network carries as much as before.</summary>
    public int Steady { get { lock (_sent) return _copies ? (int)((Math.Max(_rate, _least) - _sound) / 2 / Headers) : Left(_rate); } }

    private int Left(double most)
    {
        double again = Again(_now) * 8 * MediaClock.Second / AgainWindow;
        return (int)(Math.Max(Math.Min(_rate - again - _sound, most), (_least - _sound) / 2) / Headers);
    }

    /// <summary>Bits a second that one large picture can count on: what the network carried last, also where the rate has not come back to it
    /// yet.</summary>
    public int Carries { get { lock (_sent) return (int)Math.Max(0, Math.Max(_rate, _capacity) - _sound); } }

    /// <summary>Another most, for another quality, for pictures of another size, or one that was picked by hand. That one may lie below the
    /// least, which goes down with it.</summary>
    public void SetMost(int most)
    {
        lock (_sent)
        {
            _mostAsked = most;
            _most = most * Headers + _sound;
            _least = Math.Min(_leastAsked, most) * Headers + _sound;
            _rate = Math.Min(_rate, _most);
        }
    }

    /// <summary>
    /// Bits per second at which packets that left together arrived: how fast the narrowest place on the way is. The best
    /// of the last ten lists counts, about half a second at 60 pictures. 0 until a list has told (libwebrtc measures its
    /// probes the same way, modules/congestion_controller/goog_cc/probe_bitrate_estimator.cc).
    /// </summary>
    public double Speed { get { lock (_sent) return _speed; } }

    /// <summary>
    /// Bits a second at which packets may leave now. 1.25 times as fast as the packets of the last pictures arrived, so the narrowest place on
    /// the way always has something to send and its buffer stays nearly empty. The factor is over 1, or the measured speed could never rise
    /// again (BBR uses the same one, draft-ietf-ccwg-bbr-04 5.6.1). While a queue stands they leave more slowly than the line carried the last
    /// ones, so that it drains. Packets that go again for those that a full buffer threw away would keep it full otherwise. As good as no limit
    /// until the first pictures have been reported. Next to nothing while the way there seems to be closed.
    /// </summary>
    internal double Pace
    {
        get
        {
            lock (_sent) return IsUnheard ? Trickle : _speed == 0 ? 8e9 : _full ? Math.Max(Math.Max(_rate, Below(_capacity, _lastQueue)) - _sound, _least / 2) : 1.25 * Math.Max(_speed, _rate);
        }
    }

    /// <summary>Whether so much left without a report that the way there may be closed.</summary>
    internal bool Unheard { get { lock (_sent) return IsUnheard; } }

    private bool IsUnheard => _runs && _count - _countReported > MostUnheard;

    /// <summary>Notes packets that are thrown away before they leave. They have their numbers, so the receiver takes them for lost ones.</summary>
    internal void Skipped(int packets) { lock (_sent) _count += (uint)packets; }

    /// <summary>
    /// Seconds for which no new picture should leave, because a long queue stands on the way and it would only come late. 0 while the queue is
    /// short. The wait of a packet that left now is the last one that was reported, and what left since, less the time in which the network
    /// carried it off. From a quarter second on the queue drains until a tenth is left.
    /// </summary>
    internal double Drains(long now)
    {
        lock (_sent)
        {
            double ahead = !_full || _capacity <= 0 ? 0
                : _lastQueue + (_all - _allReported) * 8000.0 / _capacity - (now - _lastLeft) / (double)MediaClock.Millisecond;
            if (ahead > Math.Max(250, 1.5 * _limit)) _drains = true;
            else if (ahead < 100) _drains = false;
            return _drains ? (ahead - 100) / 1000 : 0;
        }
    }

    /// <summary>
    /// Whether every packet of a picture goes twice from the start. A lost packet holds the picture up for a whole round trip, until the
    /// receiver has asked and been answered. Where that takes more than a tenth of the time, half the bits for a picture that keeps moving
    /// are well spent.
    /// </summary>
    public bool Copies { get { lock (_sent) return _copies; } }

    /// <summary>Notes a packet as it leaves, and whether it goes for the second time.</summary>
    /// <param name="sequence">Its number, or null when the receiver will not report it. The next one with a number stands for it then.</param>
    internal void OnSent(ushort? sequence, int bytes, bool again, long now)
    {
        lock (_sent)
        {
            _now = now;
            if (again) (_again, _againTime) = (Again(now) + bytes, now);
            _all += bytes;
            (_bytes, _packets, _count) = (_bytes + bytes, _packets + 1, _count + 1);
            if (sequence is { } number)
            {
                _sent[number & Slots - 1] = new Sent { Sequence = number, Bytes = _bytes, Packets = _packets, Count = _count, Time = now, Before = _all };
                (_bytes, _packets) = (0, 0);
            }
            // After a quarter second in which nothing was sent there was nothing to hear about. The second below starts with this packet.
            if (now - _lastSent > MediaClock.Second / 4) _lastFeedback = now;
            _lastSent = now;
            // Nothing heard for a second: the way there or back is closed. Send less until it opens (RFC 8083 4.1).
            if (_runs && now - _lastFeedback > MediaClock.Second + Farther) { _rate = Lowered(Math.Max(_least, _rate / 2)); _lastFeedback = now; }
        }
    }

    /// <summary>Takes one feedback packet's list.</summary>
    internal void OnArrivals(List<PacketArrival> arrivals, long now)
    {
        lock (_sent)
        {
            var step = new Step();
            uint last = 0;
            long left = 0;
            int gone = 0, goneOnTrial = 0, goneAt = 0;                       // packets lost in a row
            long goneFrom = 0, goneUntil = 0;
            for (int i = 0; i < arrivals.Count; i++)
            {
                var a = arrivals[i];
                ref var s = ref _sent[a.Sequence & Slots - 1];
                if (s.Bytes == 0 || s.Sequence != a.Sequence) continue;
                step.Numbers++;
                step.Packets += s.Packets;
                step.Bytes += s.Bytes;
                if (_trialFrom != 0 && s.Time > _trialFrom) { _trialPackets++; if (!a.Received) { _trialLost++; goneOnTrial++; } }
                if (!a.Received)
                {
                    step.Lost++;
                    if (gone++ == 0) (goneFrom, goneAt) = (s.Time, _missed.Count);
                    goneUntil = s.Time;
                    if (!s.Missed) _missed.Add((a.Sequence, s.Time));
                    s.Missed = true;
                    continue;
                }
                if (IsDropout(goneUntil - goneFrom, now))
                {
                    step.Lost -= gone;
                    _trialLost -= goneOnTrial;
                    _missed.RemoveRange(goneAt, _missed.Count - goneAt);
                    IsGone(now);
                }
                (gone, goneOnTrial, goneFrom, goneUntil) = (0, 0, 0, 0);
                step.BytesArrived += s.Bytes;
                int delay = (int)(a.Time - (uint)(s.Time / 2500));           // two clocks: only its changes mean something
                if (left == 0 || (int)(a.Time - last) > 0) last = a.Time;
                left = Math.Max(left, s.Time);
                _allReported = Math.Max(_allReported, s.Before);
                if ((int)(s.Count - _countReported) > 0) _countReported = s.Count;
                _delays.Add((a.Time, delay));
                // Packets that left sooner than the line carries them count as together too, and so do those behind a queue: they left before the one
                // in front of them had come, and that one was later than this way is uneven. When one came behind the next one, its time tells nothing
                // of the line. It was held up, or it is the second copy of a packet of sound (libwebrtc leaves such a one out as well,
                // modules/congestion_controller/goog_cc/inter_arrival_delta.cc). But its bytes went over the line with the others. They count as long
                // as nothing is known of the way, because the first picture has few of them.
                int next = arrivals.FindIndex(i + 1, b => b.Received);
                bool late = next >= 0 && (int)(arrivals[next].Time - a.Time) < 0;
                int apart = (int)(a.Time - _came), all = s.Bytes + s.Packets * Wrapping;
                long gap = s.Time - _before;
                bool close = gap < MediaClock.Millisecond, early = _speed > 0 && gap * _speed < all * 8.0 * MediaClock.Second,
                    behind = _speed is > 0 and < Thin && ((int)(_came - (uint)(s.Time / 2500)) - _base) / 4.0 > _limit;
                if (!late && apart >= 0 && (close || early || behind))
                {
                    ref var run = ref close ? ref _close : ref _early;
                    (run.Bytes, run.Apart, run.Gaps) = (run.Bytes + all, run.Apart + apart, run.Gaps + (behind ? 0 : (int)(gap / 2500)));
                    (step.BytesTogether, step.Apart) = (step.BytesTogether + s.Bytes, step.Apart + apart / 4.0);
                }
                else if (late && close && _speed == 0) _close.Bytes += all;
                if (!late) (_before, _came) = (s.Time, a.Time);
                Base(delay, now);
                s.Bytes = 0;
            }
            if (left == 0) return;
            _missed.RemoveAll(m => _sent[m.Sequence & Slots - 1] is { Bytes: 0 } s && s.Sequence == m.Sequence);       // they came in this list
            long overdue = left - Overdue;
            int lost = _missed.RemoveAll(m => m.Time < overdue);
            Measure(now);
            Trip((now - left) / (double)MediaClock.Millisecond);
            double since = Math.Min((now - _lastFeedback) / (double)MediaClock.Second, 0.25);
            _lastFeedback = now;
            step.Arrived = (int)(last - _lastArrival) / 4.0;
            step.Left = (left - _lastLeft) / (double)MediaClock.Millisecond;
            (_lastArrival, _lastLeft) = (last, left);
            if (!_runs) { _runs = true; return; }                            // the first one is where time starts
            _steps[_stepAt++ % _steps.Length] = step;
            if (_capacity > 0) _ours += step.Bytes * 8000.0 / _capacity - step.Left;

            // The least wait of the last 35 ms, which hold the first packet of a picture at 30 a second, or of longer where pictures come slower.
            // A stall that is over leaves no such wait. A queue leaves it in every packet.
            int least = int.MaxValue, window = (int)(4 * Math.Clamp(1.1 * _pictureTime, 35, 150));
            _delays.RemoveAll(d => (int)(last - d.Time) > window);
            foreach (var (_, delay) in _delays) least = Math.Min(least, delay - _base);
            double queue = least / 4.0, stood = Math.Max(queue, _lastQueue);
            _noise += (Math.Min(Math.Abs(queue - _lastQueue), NoiseMost) - _noise) * NoiseShare;
            _lastQueue = queue;
            _limit = Math.Max(_limit, Unavoidable);
            // Where a queue stands, or stood when they were missing in the last list, a full buffer threw them away. A lower rate ends that.
            if (lost > 0 && stood <= _limit) IsGone(now);

            bool sudden = queue > 3 * _limit;                                // needs the newest numbers, a slow change the calmer ones
            var (_, sent, loss, share) = Sum(4);
            double arrived = Sum(sudden ? 2 : 4).Arrived, drained = 0;
            // Packets that left together came more than twice as fast as they are sent now: the line has room for more.
            bool room = Lately > 2 * sent / share && now - _speedTime < MediaClock.Second;
            _over = queue > _limit ? _over + 1 : 0;
            bool full = _over >= (room ? 4 : 2) || sudden;
            _full = full;
            if (full)
            {
                _fullAt = now;
                var (speed, lasted) = Drained(4);
                arrived = Math.Max(arrived, Math.Min(speed, share * Lately));
                if (lasted >= 100) drained = arrived;
            }
            Learn(room && now - _fullAt > MediaClock.Second, queue, since);
            if (full) _trialFrom = 0;
            else if (_trialFrom != 0 && now - _trialFrom > 300 * MediaClock.Millisecond && _trialPackets >= 100) Judge(now);
            if (full || loss > _lossHere + 0.10) Fall(full, queue, arrived, drained, sent, loss, now);
            else
            {
                Rise(queue, sent, loss, share, since, now);
                if (now - _lastFall > 400 * MediaClock.Millisecond + Farther) Losses(lost * (double)step.Packets / step.Numbers, since, now);
            }
            _rate = Math.Min(_rate, Most(now));
        }
    }

    /// <summary>Counts what the way loses whatever is sent, over about three seconds, and decides on the copies. They end when one in thirty
    /// of the pictures would have to wait, and when none got lost for ten times as long as there was from one to the next.</summary>
    private void Losses(double lost, double since, long now)
    {
        if (since <= 0) return;
        _losses += (lost / since - _losses) * Math.Min(1, since / 3);
        if (lost > 0)
        {
            _lostApart += (Math.Min((now - _lostAt) / (double)MediaClock.Second, 5) - _lostApart) * 0.2;
            _lostAt = now;
        }
        double held = _trip >= FarTrip ? _losses * _trip / 1000 : 0;         // the share of the time in which a picture waits for a packet
        if (held > 0.1) _copies = true;
        if (held > 0.03) _copiesIdle = now;
        if (now - _copiesIdle > 10 * MediaClock.Second) _copies = false;
        else if (_copies && now - _lostAt > Math.Clamp(10 * _lostApart, 3, 10) * MediaClock.Second) (_copies, _losses) = (false, 0);
    }

    /// <summary>How fast the line is now: the middle one of the last three speeds, since each of them is as uneven as the way. Before there
    /// are three it is the first one.</summary>
    private double Lately
    {
        get
        {
            if (_speedAt < 3) return _speedAt > 0 ? _speeds[0] : 0;
            double a = _speeds[(_speedAt - 1) % _speeds.Length], b = _speeds[(_speedAt - 2) % _speeds.Length], c = _speeds[(_speedAt - 3) % _speeds.Length];
            return Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), c));
        }
    }

    /// <summary>Learns how uneven the way is while its line has room and no queue stood for a second. Near the speed of the line the two cannot
    /// be told apart any more, so it is slowly forgotten.</summary>
    private void Learn(bool calm, double queue, double since)
    {
        if (since <= 0) return;                                              // a list in the moment in which a packet leaves after a rest
        if (!calm)
        {
            double kept = 1 - since / Forgetting;
            (_uneven, _unevenBy) = (_uneven * kept, _unevenBy * kept);
            return;
        }
        queue = Math.Max(queue - Packet, 0);
        _watched = Math.Min(_watched + since, Learning);
        double share = Math.Min(1, since / _watched);
        _unevenBy += (Math.Abs(queue - _uneven) - _unevenBy) * share;
        _uneven += (queue - _uneven) * share;
    }

    /// <summary>The rate goes just below what the network carried, and lower while a long queue drains.</summary>
    /// <param name="full">Whether a queue stands. Otherwise packets got lost.</param>
    /// <param name="drained">How fast a queue came out that stood for long enough to tell. Else 0.</param>
    private void Fall(bool full, double queue, double arrived, double drained, double sent, double loss, long now)
    {
        // A radio link loses its share whatever is sent. What arrives is not less than what was sent for that.
        double usual = _lossHere + 0.10;
        bool whole = loss < 0.02, carried = arrived > 0.9 * sent * (1 - Math.Min(loss, usual));
        if (sent < 0.7 * _rate)
        {
            // A still picture sends less than it may and fills no queue. One that stands is not from here.
            if (whole && (carried || _over < 2)) return;
            if (!full)
            {
                // Its losses say little about the rate, so that gives way slowly (pion-interceptor pkg/gcc/loss_based_bwe.go).
                if (now - _lastLoss > 300 * MediaClock.Millisecond) (_lastLoss, _rate) = (now, Lowered(Math.Max(_least, _rate * (1 - loss / 2))));
                return;
            }
        }
        double lower = Below(arrived, queue);
        if (!full && loss < 0.5) lower = Lowered(lower);
        if (now - _lastFall > 400 * MediaClock.Millisecond + Farther)
        {
            // Full again at the same rate: the network is as it was, so wait longer before the next try.
            _patience = arrived > 0.8 * _known && arrived < 1.25 * _known ? Math.Min(2 * _patience, PatienceMost) : PatienceLeast;
            (_fallTime, _queueAtFall, _rateAtFall, _ours) = (now, queue, _rate, queue);
            _known = _capacity = arrived;
            _rate = Math.Min(_rate, lower);
            if (!full) Try(loss, now);
        }
        else if (now - _fallTime < 200 * MediaClock.Millisecond + Farther || full && !carried && queue > _queueAtFall)
        {
            // What was under way still arrives, or this is still more than the network carries.
            if (queue > _queueAtFall) _ours = _queueAtFall = queue;
            _known = _capacity = drained > 0 ? drained : Math.Min(_capacity, arrived);
            _rate = Math.Min(_rate, lower);
            if (!full) Try(Math.Max(_lossAtFall, loss), now);
        }
        else if (loss <= usual && _ours < 0 && queue > _queueAtFall / 2)
        {
            // All that came from here would be gone by now. So somebody else fills it, or the way takes now more and now less time. Live with it.
            _limit = Math.Min(1.25 * queue, QueueMost);
            _rate = Math.Max(_rate, 0.7 * _rateAtFall);
            _capacity = 0;
        }
        _lastFall = now;
        _tryAgain = now + _patience;
        _rate = Math.Clamp(_rate, _least, _most);
    }

    /// <summary>What lets a queue drain, the sooner the longer it is.</summary>
    private static double Below(double carried, double queue) => carried * Math.Clamp(1 - queue / 400, 0.5, 0.9);

    /// <summary>
    /// Whether packets lost in a row tell of a network that was gone for a moment, which is not from the rate. A buffer
    /// that runs over takes a packet in each time one leaves it, so it never loses everything for long. A limiter that
    /// hands out its share in steps does, so dropouts may take a tenth of the time, and half a second at once.
    /// </summary>
    private bool IsDropout(long lasted, long now)
    {
        if (lasted <= 15 * MediaClock.Millisecond) return false;
        long until = Math.Max(_dropouts, now) + 10 * lasted;
        if (until - now > 5 * MediaClock.Second) return false;
        _dropouts = until;
        return true;
    }

    /// <summary>A fall that no queue asked for ends at what nearly every network carries. A radio link that loses much would only get a worse picture below that.</summary>
    private double Lowered(double to) => Math.Max(to, Math.Min(_rate, Plain));

    /// <summary>The rate fell because this share got lost. The packets that leave from now on show whether that helps.</summary>
    private void Try(double loss, long now)
        => (_lossAtFall, _trialFrom, _trialPackets, _trialLost) = (loss, now + 50 * MediaClock.Millisecond, 0, 0);

    /// <summary>
    /// Packets got lost and no queue stood. Either a short buffer on the way
    /// ran over, which a lower rate ends, or a radio link loses them whatever
    /// is sent. When as many got lost since, the rate goes back to where it
    /// was, and this share counts no more.
    /// </summary>
    private void Judge(long now)
    {
        double loss = _trialLost / (double)_trialPackets;
        _trialFrom = 0;
        _lastFall = now - MediaClock.Second;                                 // the next one is a new one
        if (loss < _lossAtFall / 2 || loss > 0.15) return;
        (_lossHere, _capacity) = (loss, 0);
        _rate = Math.Max(_rate, _rateAtFall);
    }

    /// <summary>
    /// The rate goes up while no queue stands: more than twofold in a second
    /// up to what the network carried last, and at the start on a near way much
    /// faster up to a quarter of its speed. Then it waits and goes on. It goes on
    /// slowly when the last try found the network as it was before. Slowly
    /// means by the same number of bits for every viewer, so two that share a
    /// line come to share it evenly (the additive increase of libwebrtc
    /// modules/remote_bitrate_estimator/aimd_rate_control.cc). On a fast line
    /// that is 3 % of its speed in a second, or a line that was slower for a
    /// while would take a minute to be used again. It never goes
    /// beyond the speed at which packets that left together arrived just now.
    /// On a far way it would be past that long before the queue is heard of.
    /// </summary>
    private void Rise(double queue, double sent, double loss, double share, double since, long now)
    {
        double before = _rate;
        if (queue < _limit / 2)
        {
            if (now - _lastFall < MediaClock.Second) _rate = Math.Max(_rate, 0.9 * _capacity);       // drained
            _limit -= (_limit - QueueLeast) * 0.2 * since;
        }
        if (sent > 0.7 * (_rate - _sound))                                   // a still picture proves nothing, and Firefox's sound has no number to count it by
        {
            if (loss < _lossHere / 2) _lossHere -= _lossHere * 0.2 * since;  // it loses less than it did
            if (loss <= _lossHere + 0.05)
            {
                // What is sent now is heard of a round trip later. Until then the rate may grow by a third, and by a tenth beyond what was carried last.
                // A near way that has shown four times as much is not searched for its end yet.
                double heard = (_trip + NearTrip) / 1000, quick = _capacity == 0 && _trip < FarTrip && _rate < 0.25 * _speed ? 3 : 1;
                if (_capacity == 0 || _rate < 0.89 * _capacity) _rate *= 1 + since * Math.Min(quick, 0.3 / heard);
                else if (now >= _tryAgain) _rate += (_patience > PatienceLeast ? Math.Min(_rate, Math.Max(1_500_000, Math.Min(0.1 * _rate, 0.03 * _speed))) : _rate) * since * Math.Min(1, 0.1 / heard);
                if (_rate > (1.15 + Math.Min(0.35, Farther / (double)MediaClock.Second)) * _capacity) _capacity = 0;
                if (_speed > 0 && now - _speedTime < 3 * MediaClock.Second + Farther) _rate = Math.Max(before, Math.Min(_rate, share * _speed));
            }
        }
        _rate = Math.Clamp(_rate, _least, _most);
    }

    /// <summary>
    /// The least travel time of the last 10 to 20 s. It moves along with the
    /// drift of the two clocks, and starts anew after a rest in which they
    /// drifted unseen.
    /// </summary>
    private void Base(int delay, long now)
    {
        if (!_runs && _delays.Count == 1) { _base = _baseBefore = _baseNew = delay; _baseTurn = now; }
        if (now - _baseTurn > BaseWindow)
        {
            _baseBefore = now - _baseTurn > 2 * BaseWindow ? delay : _baseNew;
            (_baseNew, _baseTurn) = (delay, now);
            (_trip, _tripNew) = (_tripNew, double.PositiveInfinity);
        }
        if (delay - _baseNew < 0) _baseNew = delay;
        _base = _baseNew - _baseBefore < 0 ? _baseNew : _baseBefore;
    }

    /// <summary>The same for the round trip, with the wait for the list in it.</summary>
    private void Trip(double ms)
    {
        _tripNew = Math.Min(_tripNew, ms);
        _trip = Math.Min(_trip, ms);
    }

    /// <summary>What a far way takes longer to answer than a home network.</summary>
    private long Farther => _trip < NearTrip || double.IsInfinity(_trip) ? 0 : (long)((_trip - NearTrip) * MediaClock.Millisecond);

    /// <summary>
    /// The ms of waiting that are no queue. On a thin line one packet takes its time, and the next one waits for half of it on average. And a
    /// mobile network hands packets over now sooner and now later, by 10 to 50 ms, which shows in how much the wait changes from one list to
    /// the next, and in the waits while the line has room. A quarter of what the way takes anyway is not worth a fall either. Over a far way
    /// each one is heard of late, and each false one costs seconds.
    /// </summary>
    private double Unavoidable
    {
        get
        {
            double far = _trip >= FarTrip && !double.IsInfinity(_trip) ? Math.Min(_trip / 4, 60) : 0;
            return Math.Max(Math.Max(far, 2.5 * _noise), Packet + Math.Min(_uneven + 3 * _unevenBy, UnevenMost));
        }
    }

    /// <summary>The ms that one packet takes on the line, and half of them again for the one in front of it.</summary>
    private double Packet => _speed > 0 ? 1.5 * 1000 * 8 * (1200 + Wrapping) / _speed : 0;

    /// <summary>
    /// How fast packets that left at once arrived. They tell once they are 12 KB or took 0.2 s. On a thin line they come with several lists.
    /// The first time is also the first that is known of the way, and the rate goes there. Packets that came with the gaps they had left with
    /// found the line free. They say nothing of its speed.
    /// </summary>
    private void Measure(long now)
    {
        bool free = _early.Apart < 1.1 * _early.Gaps;
        int bytes = _close.Bytes + (free ? 0 : _early.Bytes), apart = _close.Apart + (free ? 0 : _early.Apart);
        if (free && _early.Bytes > 12_000) _early = default;
        if (bytes <= 12_000 && apart < (_speed == 0 ? 200 : 800)) return;
        bool first = _speed == 0;
        _speedTime = now;
        _speeds[_speedAt++ % _speeds.Length] = apart == 0 ? 1e10 : bytes * 8.0 * 4000 / apart;
        _speed = _speeds.Max();
        _close = _early = default;
        if (first) _rate = Math.Clamp(0.8 * _speed, _least, Math.Max(_rate, Math.Min(_most, FirstRate * Headers + _sound)));
    }

    /// <summary>Over the last steps, and over more of them until they name six packets each: bits per second that arrived, that left, the lost
    /// share, and the share of the bits that are not around the packets. Fewer than five lost packets prove nothing.</summary>
    private (double Arrived, double Sent, double Loss, double Share) Sum(int steps)
    {
        double left = 0, arrived = 0; int bytes = 0, got = 0, packets = 0, numbers = 0, lost = 0;
        for (int i = 1; i <= Math.Min(_steps.Length, _stepAt) && (i <= steps || numbers < 6 * steps); i++)
        {
            ref var s = ref _steps[(_stepAt - i) % _steps.Length];
            left += s.Left; arrived += s.Arrived; bytes += s.Bytes; got += s.BytesArrived; packets += s.Packets; numbers += s.Numbers; lost += s.Lost;
        }
        return (got * 8000.0 / Math.Max(arrived, 1), bytes * 8000.0 / Math.Max(left, 1), lost >= 5 ? lost / (double)numbers : 0,
            bytes / Math.Max(bytes + (double)packets * Wrapping, 1));
    }

    /// <summary>Over the last steps, bits per second at which packets that left together arrived, and for how many ms they did. After a large
    /// picture on a quiet screen this is what the line carries, and what arrived on the whole has the quiet time in it. 0 where it was too short
    /// to tell.</summary>
    private (double Bits, double Ms) Drained(int steps)
    {
        double apart = 0; int bytes = 0;
        for (int i = 1; i <= Math.Min(steps, _stepAt); i++)
        {
            ref var s = ref _steps[(_stepAt - i) % _steps.Length];
            (apart, bytes) = (apart + s.Apart, bytes + s.BytesTogether);
        }
        return (apart < 30 ? 0 : bytes * 8000.0 / apart, apart);
    }

    /// <summary>Bytes that went for the second time lately, the older ones counting less.</summary>
    private double Again(long now) => _again * Math.Exp((_againTime - now) / AgainWindow);
}
