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
    private const int Slots = 8192;                                          // 1.5 s at 50 Mbit/s, a power of two
    /// <summary>ms of queue that count as one: the least, and the most when somebody else fills it.</summary>
    private const double QueueLeast = 12, QueueMost = 400;
    /// <summary>The wait after a fall before the next try. It doubles while the network stays as it was.</summary>
    private const long PatienceLeast = MediaClock.Second, PatienceMost = 8 * MediaClock.Second;
    private const long BaseWindow = 10 * MediaClock.Second;
    private const double AgainWindow = 0.25 * MediaClock.Second;
    /// <summary>What the sound takes, and the share of the headers.</summary>
    private const double Sound = 150_000, Headers = 1.05;
    /// <summary>Bytes on the wire around a plain packet: its protection, UDP and IP.</summary>
    internal const int Wrapping = 58;

    private struct Sent { public ushort Sequence; public int Bytes; public long Time; }
    private struct Step { public double Left, Arrived; public int Bytes, BytesArrived, Packets, Lost; }

    private readonly Sent[] _sent = new Sent[Slots];
    private readonly Step[] _steps = new Step[4];
    private readonly double[] _speeds = new double[10];
    private readonly List<(uint Time, int Delay)> _delays = new();
    private readonly double _least;
    private double _most, _rate, _limit = QueueLeast;
    private bool _runs;
    // The clocks: the last feedback and what it said, the least travel time.
    private long _now, _lastSent, _lastFeedback, _lastLeft, _baseTurn;
    private uint _lastArrival;
    private int _base, _baseNew, _baseBefore, _stepAt, _speedAt;
    private double _speed;
    // The last fall. Capacity is what the network carried then, or 0 once it has carried more.
    private long _fallTime, _lastFall = long.MinValue / 2, _tryAgain, _patience = PatienceLeast;
    private double _capacity, _known, _queueAtFall, _rateAtFall;
    private int _over;
    // Packets that went for the second time.
    private double _again;
    private long _againTime;

    /// <param name="most">Bits per second the encoder may use at most.</param>
    /// <param name="start">What it begins with. 8 Mbit/s is right for a home network.</param>
    public RateControl(int most, int start, int least = 1_000_000)
    {
        _most = most * Headers + Sound;
        _least = Math.Min(least, most) * Headers + Sound;
        _rate = Math.Clamp(start * Headers + Sound, _least, _most);
    }

    /// <summary>Bits per second the encoder may use now. Packets that go a second time take their share first, so a lost picture is whole again sooner.</summary>
    public int Target
    {
        get
        {
            lock (_sent)
            {
                double again = Again(_now) * 8 * MediaClock.Second / AgainWindow;
                return (int)Math.Max(0, (Math.Max(_rate - again, _least / 2) - Sound) / Headers);
            }
        }
    }

    /// <summary>Another most, when the viewer picks another quality.</summary>
    public void SetMost(int most)
    {
        lock (_sent)
        {
            _most = most * Headers + Sound;
            _rate = Math.Min(_rate, _most);
        }
    }

    /// <summary>
    /// Bits per second at which packets that left together arrived: how fast the narrowest place on the way is. The best
    /// of the last ten lists counts, about half a second at 60 pictures. 0 until a list has told (libwebrtc measures its
    /// probes the same way, modules/congestion_controller/goog_cc/probe_bitrate_estimator.cc).
    /// </summary>
    public double Speed { get { lock (_sent) return _speed; } }

    /// <summary>Notes a packet as it leaves, and whether it goes for the second time.</summary>
    internal void OnSent(ushort sequence, int bytes, bool again, long now)
    {
        lock (_sent)
        {
            _now = now;
            if (again) (_again, _againTime) = (Again(now) + bytes, now);
            _sent[sequence & Slots - 1] = new Sent { Sequence = sequence, Bytes = bytes, Time = now };
            // After a quarter second in which nothing was sent there was nothing to hear about. The second below starts with this packet.
            if (now - _lastSent > MediaClock.Second / 4) _lastFeedback = now;
            _lastSent = now;
            // Nothing heard for a second: the way there or back is closed. Send less until it opens (RFC 8083 4.1).
            if (_runs && now - _lastFeedback > MediaClock.Second) { _rate = Math.Max(_least, _rate / 2); _lastFeedback = now; }
        }
    }

    /// <summary>Takes one feedback packet's list.</summary>
    internal void OnArrivals(List<PacketArrival> arrivals, long now)
    {
        lock (_sent)
        {
            var step = new Step();
            _delays.Clear();
            uint last = 0, came = 0;
            long left = 0, before = long.MinValue / 2;
            int together = 0, apart = 0;                                     // bytes that left at once, and how long they took to arrive
            foreach (var a in arrivals)
            {
                ref var s = ref _sent[a.Sequence & Slots - 1];
                if (s.Bytes == 0 || s.Sequence != a.Sequence) continue;
                step.Packets++;
                step.Bytes += s.Bytes;
                if (!a.Received) { step.Lost++; continue; }
                step.BytesArrived += s.Bytes;
                int delay = (int)(a.Time - (uint)(s.Time / 2500));           // two clocks: only its changes mean something
                if (_delays.Count == 0 || (int)(a.Time - last) > 0) last = a.Time;
                left = Math.Max(left, s.Time);
                _delays.Add((a.Time, delay));
                if (s.Time - before < MediaClock.Millisecond && (int)(a.Time - came) >= 0)
                {
                    together += s.Bytes + Wrapping;
                    apart += (int)(a.Time - came);
                }
                (before, came) = (s.Time, a.Time);
                Base(delay, now);
                s.Bytes = 0;
            }
            if (_delays.Count == 0) return;
            if (together > 12_000)
            {
                _speeds[_speedAt++ % _speeds.Length] = apart == 0 ? 1e10 : together * 8.0 * 4000 / apart;
                _speed = _speeds.Max();
            }
            double since = Math.Min((now - _lastFeedback) / (double)MediaClock.Second, 0.25);
            _lastFeedback = now;
            step.Arrived = (int)(last - _lastArrival) / 4.0;
            step.Left = (left - _lastLeft) / (double)MediaClock.Millisecond;
            (_lastArrival, _lastLeft) = (last, left);
            if (!_runs) { _runs = true; return; }                            // the first one is where time starts
            _steps[_stepAt++ & 3] = step;

            // The least wait of the last 35 ms, which hold the first packet of a picture at 30 a second.
            // A stall that is over leaves no such wait. A queue leaves it in every packet.
            int least = int.MaxValue;
            foreach (var (time, delay) in _delays) if ((int)(last - time) <= 140) least = Math.Min(least, delay - _base);
            double queue = least / 4.0;

            bool sudden = queue > 3 * _limit;                                // needs the newest numbers, a slow change the calmer ones
            double arrived = Sum(sudden ? 2 : 4).Arrived;
            var (_, sent, loss) = Sum(4);
            _over = queue > _limit ? _over + 1 : 0;
            if (_over >= 2 || sudden || loss > 0.10) Fall(queue, arrived, sent, loss, now);
            else Rise(queue, sent, loss, since, now);
        }
    }

    /// <summary>The rate goes just below what the network carried, and lower while a long queue drains.</summary>
    private void Fall(double queue, double arrived, double sent, double loss, long now)
    {
        bool whole = loss < 0.02, carried = arrived > 0.9 * sent;
        if (whole && carried && sent < 0.7 * _rate) return;                  // a still picture fills no queue: this one is not from here
        double lower = arrived * Math.Clamp(1 - queue / 400, 0.5, 0.9);
        if (now - _lastFall > 400 * MediaClock.Millisecond)
        {
            // Full again at the same rate: the network is as it was, so wait longer before the next try.
            _patience = arrived > 0.8 * _known && arrived < 1.25 * _known ? Math.Min(2 * _patience, PatienceMost) : PatienceLeast;
            (_fallTime, _queueAtFall, _rateAtFall) = (now, queue, _rate);
            _known = _capacity = arrived;
            _rate = Math.Min(_rate, lower);
        }
        else if (now - _fallTime < 200 * MediaClock.Millisecond || !carried)
        {
            // What was under way still arrives, or this is still more than the network carries.
            _queueAtFall = Math.Max(_queueAtFall, queue);
            _known = _capacity = Math.Min(_capacity, arrived);
            _rate = Math.Min(_rate, lower);
        }
        else if (whole && now - _fallTime > 700 * MediaClock.Millisecond && queue > _queueAtFall - 20)
        {
            // Half a second of sending less did not shorten the queue, so somebody else fills it. Live with it.
            _limit = Math.Min(1.25 * queue, QueueMost);
            _rate = Math.Max(_rate, 0.7 * _rateAtFall);
            _capacity = 0;
        }
        _lastFall = now;
        _tryAgain = now + _patience;
        _rate = Math.Clamp(_rate, _least, _most);
    }

    /// <summary>
    /// The rate goes up while no queue stands: more than twofold in a second
    /// up to what the network carried last, then on after a wait. It goes on
    /// slowly when the last try found the network as it was before.
    /// </summary>
    private void Rise(double queue, double sent, double loss, double since, long now)
    {
        if (queue < _limit / 2)
        {
            if (now - _lastFall < MediaClock.Second) _rate = Math.Max(_rate, 0.9 * _capacity);       // drained
            _limit -= (_limit - QueueLeast) * 0.2 * since;
        }
        if (loss <= 0.05 && sent > 0.7 * _rate)                              // a still picture proves nothing
        {
            if (_capacity == 0 || _rate < 0.89 * _capacity) _rate *= 1 + since;
            else if (now >= _tryAgain) _rate *= 1 + (_patience > PatienceLeast ? 0.15 : 1) * since;
            if (_rate > 1.15 * _capacity) _capacity = 0;
        }
        _rate = Math.Clamp(_rate, _least, _most);
    }

    /// <summary>The least travel time of the last 10 to 20 s. It moves along with the drift of the two clocks.</summary>
    private void Base(int delay, long now)
    {
        if (!_runs && _delays.Count == 1) { _base = _baseBefore = _baseNew = delay; _baseTurn = now; }
        if (now - _baseTurn > BaseWindow) { _baseBefore = _baseNew; _baseNew = delay; _baseTurn = now; }
        if (delay - _baseNew < 0) _baseNew = delay;
        _base = _baseNew - _baseBefore < 0 ? _baseNew : _baseBefore;
    }

    /// <summary>Over the last steps: bits per second that arrived, that left, and the lost share.</summary>
    private (double Arrived, double Sent, double Loss) Sum(int steps)
    {
        double left = 0, arrived = 0; int bytes = 0, got = 0, packets = 0, lost = 0;
        for (int i = 1; i <= Math.Min(steps, _stepAt); i++)
        {
            ref var s = ref _steps[_stepAt - i & 3];
            left += s.Left; arrived += s.Arrived; bytes += s.Bytes; got += s.BytesArrived; packets += s.Packets; lost += s.Lost;
        }
        return (got * 8000.0 / Math.Max(arrived, 1), bytes * 8000.0 / Math.Max(left, 1), packets >= 20 ? lost / (double)packets : 0);
    }

    /// <summary>Bytes that went for the second time lately, the older ones counting less.</summary>
    private double Again(long now) => _again * Math.Exp((_againTime - now) / AgainWindow);
}
