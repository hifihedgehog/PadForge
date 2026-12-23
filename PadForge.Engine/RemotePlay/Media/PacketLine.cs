namespace PadForge.Engine.RemotePlay.Media;

/// <summary>
/// The line a viewer's picture packets leave through. They go out 1.25 times
/// as fast as the packets of the last pictures arrived, so the narrowest
/// place on the way always has something to send and its buffer stays nearly
/// empty. A gigabit network lets a whole picture through at once. A 100
/// Mbit/s switch port with a small buffer loses the end of one that is sent
/// at once. The factor is over 1, or the measured speed could never rise
/// again (BBR uses the same one, draft-ietf-ccwg-bbr-04 5.6.1). Packets that
/// go for the second time leave first. Sound and reports do not come here.
/// </summary>
internal sealed class PacketLine
{
    private const double Faster = 1.25;
    /// <summary>Seconds. What is due within them leaves together, because the timer is no finer.</summary>
    private const double Step = 0.0005;

    private readonly record struct Waiting(byte[] Packet, int Length, RtpStream Stream);

    private readonly object _gate = new();
    private readonly Queue<Waiting> _again = new(), _first = new();
    private readonly Stack<byte[]> _free = new();
    private readonly RateControl _rate;
    private readonly int _size;
    private readonly Action<byte[], int, RtpStream> _leave;
    private double _credit;                                            // bytes that may leave now
    private long _time, _bytes;

    /// <param name="size">Bytes of a packet's array.</param>
    /// <param name="leave">Sends one packet. Called on the thread that calls <see cref="Send"/>, without this line's lock.</param>
    public PacketLine(RateControl rate, int size, Action<byte[], int, RtpStream> leave)
    {
        _rate = rate;
        _size = size;
        _leave = leave;
    }

    /// <summary>Bytes a second. As good as no limit until the first pictures have been reported.</summary>
    private double Pace
    {
        get
        {
            double speed = _rate.Speed;
            return speed == 0 ? 1e9 : Faster * Math.Max(speed, _rate.Target) / 8;
        }
    }

    /// <summary>Seconds until the line is empty. While they are more than one picture lasts, a new picture would only wait behind the old ones.</summary>
    public double Seconds { get { lock (_gate) return _bytes / Pace; } }

    /// <summary>An array to write a packet into. It comes back here when the packet has left.</summary>
    public byte[] Rent() { lock (_gate) return _free.TryPop(out var packet) ? packet : new byte[_size]; }

    public void Add(byte[] packet, int length, RtpStream stream, bool again)
    {
        lock (_gate)
        {
            (again ? _again : _first).Enqueue(new(packet, length, stream));
            _bytes += length + RateControl.Wrapping;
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
                _credit -= next.Length + RateControl.Wrapping;
            }
            _leave(next.Packet, next.Length, next.Stream);
            lock (_gate) _free.Push(next.Packet);
        }
    }
}
