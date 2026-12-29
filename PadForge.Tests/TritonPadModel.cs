using System;
using System.Collections.Generic;
using PadForge.Engine.Haptics;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Tests
{
    /// <summary>
    /// The grips of a 2026 Steam Controller as far as their sample stream
    /// goes, with the connection in front of them, on a clock the test
    /// moves. The rules are the pad's own (sc26re app/src/haptics.c and
    /// haptics_pwm_ibex.c, steam-controller-stuff readme.md): 512 bytes a
    /// grip, playing starts with the packet that finds 16 ms waiting, the
    /// first take is 12 ms after 4 ms of silence, then 8 ms every 8 ms, a
    /// buffer without 8 ms for a take is emptied and starts over, and a full
    /// buffer drops what comes.
    /// </summary>
    internal sealed class TritonPadModel : ITritonStreamPort
    {
        private const int BufferBytes = 512, Slots = 8;
        private const long Ms = MediaClock.Millisecond;

        private readonly record struct Report(long Arrives, byte[] Bytes);

        private readonly Queue<Report> _way = new();
        private readonly Queue<(float Left, float Right)> _buffer = new();
        private readonly double _clock;
        private long _linkFree, _now;
        private double _nextTake, _playAt;
        private bool _configured, _playing, _muLaw;
        private int _rate;
        private float _lastLeft, _lastRight;

        /// <param name="packetTime">How long the connection takes for one
        /// report.</param>
        /// <param name="clockError">How much faster the pad's clock runs
        /// than the PC's, in parts per million.</param>
        public TritonPadModel(long packetTime, double clockError = 0)
        {
            PacketTime = packetTime;
            _clock = 1 + clockError / 1e6;
        }

        public long PacketTime { get; set; }

        /// <summary>Until then nothing passes.</summary>
        public long BlockedUntil { get; set; }

        public bool RefusesConfigure { get; set; }

        public int Underruns { get; private set; }

        public int Overruns { get; private set; }

        public int Starts { get; private set; }

        /// <summary>What the grips played, at 8 kHz, with the PC's time of
        /// each sample.</summary>
        public List<(long Time, float Left, float Right)> Played { get; } = new();

        public int InFlight => _way.Count;

        public bool Configure(bool enable, byte mode)
        {
            if (RefusesConfigure) return false;
            Put(new byte[] { 0x86, (byte)(enable ? 2 : 1), 2, mode });
            return true;
        }

        public bool TrySend(ReadOnlySpan<byte> packet)
        {
            if (_way.Count >= Slots) return false;
            Put(packet.ToArray());
            return true;
        }

        private void Put(byte[] bytes)
        {
            _linkFree = Math.Max(Math.Max(_linkFree, _now), BlockedUntil) + PacketTime;
            _way.Enqueue(new Report(_linkFree, bytes));
        }

        /// <summary>Everything that happens on the connection and on the pad
        /// up to that moment.</summary>
        public void Advance(long now)
        {
            while (true)
            {
                long report = _way.Count > 0 ? _way.Peek().Arrives : long.MaxValue;
                long take = _playing ? (long)_nextTake : long.MaxValue;
                if (Math.Min(report, take) > now) break;
                if (report <= take) Arrive(_way.Dequeue());
                else Take(8);
            }
            _now = now;
        }

        /// <summary>The pad's own rumble report came with a speed of zero
        /// for its grips. It ends what they play and empties their
        /// buffers (haptics.c, handle_haptic_rumble).</summary>
        public void Empty()
        {
            _buffer.Clear();
            _playing = false;
        }

        private void Arrive(Report report)
        {
            byte[] b = report.Bytes;
            if (b[0] == 0x86)
            {
                _buffer.Clear();
                _playing = false;
                _configured = b[1] == 2;
                if (!_configured) return;
                _muLaw = b[3] >= 8;
                _rate = 8000 >> (b[3] % 4);
                return;
            }
            if (!_configured) return;
            int bytes = _muLaw ? 1 : 2, frames = b[1] / bytes;
            double waiting = _buffer.Count * 1000.0 / _rate;
            for (int i = 0; i < frames; i++)
            {
                if ((_buffer.Count + 1) * bytes > BufferBytes)
                {
                    Overruns++;
                    break;
                }
                _buffer.Enqueue(_muLaw
                    ? (FromMuLaw(b[2 + i]), FromMuLaw(b[33 + i]))
                    : (BitConverter.ToInt16(b, 2 + i * 2) / 32768f, BitConverter.ToInt16(b, 33 + i * 2) / 32768f));
            }
            if (_playing || waiting < 16) return;
            Starts++;
            _playing = true;
            _nextTake = report.Arrives;
            _playAt = report.Arrives + 4 * Ms / _clock;
            _lastLeft = _lastRight = 0;
            Take(12);
        }

        private void Take(int milliseconds)
        {
            int frames = _rate * milliseconds / 1000;
            _nextTake += 8 * Ms / _clock;
            if (_buffer.Count < frames)
            {
                Underruns++;
                _buffer.Clear();
                _playing = false;
                return;
            }
            double step = Ms / 8.0 / _clock;
            for (int i = 0; i < frames; i++)
            {
                var (left, right) = _buffer.Dequeue();
                if (_rate == 4000)
                {
                    Played.Add(((long)_playAt, (_lastLeft + left) / 2, (_lastRight + right) / 2));
                    _playAt += step;
                }
                Played.Add(((long)_playAt, left, right));
                _playAt += step;
                (_lastLeft, _lastRight) = (left, right);
            }
        }

        private static float FromMuLaw(byte value)
        {
            int u = (byte)~value, magnitude = (((u & 0x0F) << 3) + 0x84 << ((u >> 4) & 7)) - 0x84;
            return ((u & 0x80) != 0 ? -magnitude : magnitude) / 32768f;
        }
    }
}
