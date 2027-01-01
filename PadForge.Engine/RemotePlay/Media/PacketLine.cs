namespace PadForge.Engine.RemotePlay.Media;

/// <summary>
/// The line a viewer's picture packets leave through, at the pace that
/// <see cref="RateControl.Pace"/> names. A gigabit network lets a whole
/// picture through at once. A 100 Mbit/s switch port with a small buffer
/// loses the end of one that is sent at once. Packets that go for the second
/// time leave first. Sound and reports do not come here.
/// </summary>
internal sealed class PacketLine
{
    /// <summary>Seconds. What is due within them leaves together, because the timer is no finer.</summary>
    private const double Step = 0.0005;

    private readonly record struct Waiting(byte[] Packet, int Length, RtpStream Stream, bool Once);

    private readonly object _gate = new();
    private readonly Queue<Waiting> _again = new(), _first = new();
    private readonly Stack<byte[]> _free = new();
    private readonly RateControl _rate;
    private readonly int _size;
    private readonly Action<byte[], int, RtpStream, bool> _leave;
    private double _credit;                                            // bytes that may leave now
    private long _time, _bytes, _bytesAgain;

    /// <param name="size">Bytes of a packet's array.</param>
    /// <param name="leave">Sends one packet. Called on the thread that calls <see cref="Send"/>, without this line's lock.</param>
    public PacketLine(RateControl rate, int size, Action<byte[], int, RtpStream, bool> leave)
    {
        _rate = rate;
        _size = size;
        _leave = leave;
    }

    /// <summary>Bytes a second.</summary>
    private double Pace => _rate.Pace / 8;

    /// <summary>Seconds until the line is empty. While they are more than one picture lasts, a new picture would only wait behind the old ones.</summary>
    public double Seconds { get { lock (_gate) return _bytes / Pace; } }

    /// <summary>Seconds until the packets that go for the second time have left.</summary>
    public double SecondsAgain { get { lock (_gate) return _bytesAgain / Pace; } }

    /// <summary>Throws away all that waits. Nothing that is left of these pictures is of use then. Returns how many packets that were.</summary>
    public int Clear()
    {
        lock (_gate)
        {
            int packets = _again.Count + _first.Count;
            foreach (var waiting in _again) _free.Push(waiting.Packet);
            foreach (var waiting in _first) _free.Push(waiting.Packet);
            _again.Clear();
            _first.Clear();
            _bytes = _bytesAgain = 0;
            return packets;
        }
    }

    /// <summary>An array to write a packet into. It comes back here when the packet has left.</summary>
    public byte[] Rent() { lock (_gate) return _free.TryPop(out var packet) ? packet : new byte[_size]; }

    /// <param name="once">It never goes a second time unless somebody asks for it.</param>
    public void Add(byte[] packet, int length, RtpStream stream, bool again, bool once = false)
    {
        lock (_gate)
        {
            (again ? _again : _first).Enqueue(new(packet, length, stream, once));
            _bytes += length + RateControl.Wrapping;
            if (again) _bytesAgain += length + RateControl.Wrapping;
        }
    }

    /// <summary>Sends what is due. Returns when to call again, or long.MaxValue when the line is empty. One thread calls it.</summary>
    public long Send(long now)
    {
        while (true)
        {
            Waiting next;
            lock (_gate)
            {
                var from = _again.Count > 0 ? _again : _first;
                if (from.Count == 0) return long.MaxValue;
                double pace = Pace;
                _credit = Math.Min(2 * _size + pace * Step, _credit + (now - _time) * pace / MediaClock.Second);
                _time = now;
                if (_credit < 0) return now + (long)(-_credit * MediaClock.Second / pace) + 1;
                next = from.Dequeue();
                _bytes -= next.Length + RateControl.Wrapping;
                if (from == _again) _bytesAgain -= next.Length + RateControl.Wrapping;
                _credit -= next.Length + RateControl.Wrapping;
            }
            _leave(next.Packet, next.Length, next.Stream, next.Once);
            lock (_gate) _free.Push(next.Packet);
        }
    }
}
