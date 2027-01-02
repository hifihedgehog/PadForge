using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Picture;

namespace PadForge.Tests
{
    /// <summary>
    /// Somebody watches a game over a poor connection, in simulated time. The
    /// sender, its rate, the rules for the picture and the receiver of a linked
    /// PC are the program's own. The network, the encoder and the browser are
    /// made up. The browser asks and reports as libwebrtc does.
    /// </summary>
    internal sealed class PoorNetwork : IRtpPath
    {
        private const long Ms = MediaClock.Millisecond, Second = MediaClock.Second;
        /// <summary>Bytes the network has around a packet.</summary>
        private const int Around = 58;

        // ── What the network is like, with times in ms ──

        /// <summary>kbit/s, by the seconds since the start.</summary>
        public Func<double, double> Kbit = _ => 1000;
        /// <summary>The way there and back, by how much it is uneven, in how many ms that changes, and how often and for how long it stands
        /// still.</summary>
        public double Trip = 20, Jitter, Changes = 50, StallEvery, StallMs;
        /// <summary>What the handshake took for the way there and back, where that is another time.</summary>
        public double? FirstTrip;
        /// <summary>The share of the packets that get lost, and of what the viewer says where that is another one.</summary>
        public double Loss;
        public double? LossBack;
        /// <summary>The share of the packets that come so many ms later than they should, behind some that left after them.</summary>
        public double Late, LateMs;
        /// <summary>Bytes that may wait in front of the narrowest place.</summary>
        public int Buffer = 64_000;

        // ── Who watches what ──

        /// <summary>A PC with PadForge watches, which takes so many frames of sound
        /// in one packet. Else it is a browser.</summary>
        public bool IsPc;
        public int SoundFrames = 4;
        public int Width = 1920, Height = 1080, Fps = 60;
        public (int Lines, int Fps, int Bits) Picked;
        public PictureCodec Codec = PictureCodec.H264;
        /// <summary>How much of the screen each change makes new, by the seconds since the start, and how many changes come a second where that is
        /// not all of it. All of it is a game that keeps moving.</summary>
        public Func<double, double> New = _ => 1;
        public double ChangesASecond = 17;
        /// <summary>All of the screen is drawn again and again, however little of it is new, as in a game's menu.</summary>
        public bool Redraws { get; set; }
        /// <summary>What the display says is new of it, where that is wrong.</summary>
        public double? Told { get; set; }
        /// <summary>What an encoder made of the pictures behind a key picture, whatever it was asked for, in kbit at 1006 lines. The last 17 of them
        /// come again and again.</summary>
        public double[] Made { get; set; }
        /// <summary>The fewest bits a pixel that an encoder makes of a picture in which all is new, and of a key picture, however little it is asked
        /// for.</summary>
        public (double Each, double Key) Dear { get; set; }
        /// <summary>The most pictures a second that the PC gets done, by the seconds since the start. The game it runs may leave it time for fewer
        /// than the display draws.</summary>
        public Func<double, double> Manages = _ => double.PositiveInfinity;
        /// <summary>The browser reports so often what came.</summary>
        public int ListMs = 50;

        // ── What came of it ──

        public sealed class Picture
        {
            public long Time, Shown = -1;
            public bool Key, Ended;
            public int Width, Height, Bits, Packets;
            /// <summary>The number of its last packet, and whether a browser has put it together.</summary>
            public long Last;
            public bool Together;
            public int Lines => Math.Min(Width, Height);
        }

        public readonly List<Picture> Pictures = new();
        /// <summary>Target of the rate in bits a second, ten times a second.</summary>
        public readonly List<int> Rates = new();
        /// <summary>ms that a packet of sound came later than the way alone takes.</summary>
        public readonly List<double> Sounds = new();
        /// <summary>Packets of sound that were sent, packets of the picture that went again, and bytes of everything.</summary>
        public int SoundsSent, Repeated, LongestList;
        public long Bytes;
        public MediaSender Sender { get; }
        /// <summary>Called at every step, for a look at what goes on.</summary>
        public Action<PoorNetwork> Look;

        private readonly Random _random;
        private readonly PriorityQueue<Action, (long, long)> _events = new();
        private readonly MediaPlan _plan = new()
        {
            Video = 96, Repair = 97, Audio = 98, Hevc = 99, HevcRepair = 100,
            VideoExtensions = new RtpExtensions(1, 0, 0, null), AudioExtensions = new RtpExtensions(1, 0, 0, null),
        };
        private readonly long _start = 3600 * Second;
        private long _now = 3600 * Second, _order, _pumpAt = long.MaxValue;

        /// <param name="numberedSound">False as in Firefox, which has the number that counts all packets on the picture alone.</param>
        public PoorNetwork(int seed, bool numberedSound = true)
        {
            _random = new Random(seed);
            if (!numberedSound) _plan.AudioExtensions = default;
            Sender = new MediaSender(this, _plan, new RateControl(RateControl.FirstRate, RateControl.FirstRate)) { Clock = () => _now, KeyFrameWanted = () => _whole = true };
        }

        public int MaxPacket => 1200;
        public bool ReportsAreShort => !IsPc;
        public int Keeps => IsPc ? 0 : Places;
        public double Seconds => (_now - _start) / (double)Second;

        private void At(long time, Action what) => _events.Enqueue(what, (Math.Max(time, _now), _order++));

        public PoorNetwork Run(double seconds)
        {
            long end = _start + (long)(seconds * Second);
            _receiver = new StreamReceiver(_plan, (packet, length) => Back(packet.AsSpan(0, length).ToArray()), _now) { PictureReady = Came };
            Sender.Rate.Expect((long)((FirstTrip ?? Trip) * Ms));
            Sender.Hears(true, !IsPc ? SoundKind.Thin : SoundFrames >= 4 ? SoundKind.ThinJoined : SoundKind.ThinSingle);
            At(_now, Serve);
            At(_now, Hear);
            At(_now, Watch);
            At(_now, IsPc ? Tick : Report);
            Pump();
            while (_events.TryDequeue(out var what, out var at) && at.Item1 <= end)
            {
                _now = at.Item1;
                what();
            }
            return this;
        }

        private void Pump()
        {
            long next = Sender.Pump(_now);
            if (next >= _pumpAt && _pumpAt > _now) return;
            _pumpAt = next;
            At(next, () => { if (_pumpAt <= _now) { _pumpAt = long.MaxValue; Pump(); } });
        }

        private void Watch()
        {
            At(_now + 100 * Ms, Watch);
            Rates.Add(Sender.Rate.Target);
            Look?.Invoke(this);
        }

        // ─────────────────────────────────────────────
        //  The PC, as in StreamViewer and PcSound
        // ─────────────────────────────────────────────

        private readonly PictureLines _lines = new();
        private readonly PicturePace _pace = new();
        private readonly ScreenMotion _screen = new();
        private PictureRate _asked = new();
        private EncoderPlan _encoder, _opens;
        private long _opensAt, _lastGiven, _change, _nextChange, _busyUntil;
        private int _most;
        private bool _whole;
        /// <summary>How much of the screen is new since the last picture, and the bits that are missing until it is sharp.</summary>
        private double _new, _owes;
        /// <summary>How sharp the picture is, 0 to 1, as far as bits tell.</summary>
        public double Sharp => _encoder == null ? 0 : 1 - _owes / (1.5 * _encoder.Width * _encoder.Height);

        private EncoderPlan Plan()
        {
            var (longer, shorter) = Picked.Lines > 0 ? (int.MaxValue, Picked.Lines) : (7680, 4320);
            var wish = new StreamWish(RemotePlayQuality.Best, longer, shorter, Picked.Fps > 0 ? Picked.Fps : Fps, 1);
            (int Width, int Height) Size(int lines) => PictureSize.Fit(Width, Height, wish, lines, new LinkCodec(Codec, 16384, 16384));
            var full = Size(int.MaxValue);
            int most = Picked.Bits > 0 ? Picked.Bits : QualityLimits.Of(wish.Quality).RateOf(full, wish.Fps);
            if (most != _most) Sender.Rate.SetMost(_most = most);
            (_lines.PickedLines, _lines.PickedOften) = (Picked.Lines > 0, Picked.Fps > 0);
            _lines.Follow(Sender.Rate, Math.Min(full.Width, full.Height), n => PictureLines.Least(Size(n), 1, Codec), wish.Fps, _encoder == null ? null : _asked, _screen, _now);
            var (width, height) = _lines.PickedLines ? full : Size(_lines.Most);
            var plan = new EncoderPlan(width, height, wish.Fps, most, "", Codec);
            int largest = Sender.MostPicture;
            return HardwareEncoder.Buffer(plan) > largest ? plan with { MostPicture = largest } : plan;
        }

        private void Serve()
        {
            At(_now + 2 * Ms, Serve);
            var plan = Plan();
            if (_opens != null && _now >= _opensAt) (_encoder, _opens, _asked, _whole) = (_opens, null, new PictureRate(), true);
            if (_opens == null && _encoder != plan) (_opens, _opensAt) = (plan, _now + 80 * Ms);        // an encoder takes 50 to 150 ms to open
            double fresh = New(Seconds);
            bool all = fresh >= 1 || Redraws;
            if (all || fresh > 0 && _now >= _nextChange)
            {
                _screen.Drew(Told ?? (all ? 1 : fresh), 1, _now);
                (_change, _new, _nextChange) = (_change + 1, Math.Min(_new + (fresh < 1 && Redraws ? 0.002 * ChangesASecond : 1) * fresh, 1), _now + (long)(Second / ChangesASecond));
            }
            if (_encoder == null || _now < _busyUntil || _now < _pace.Need(_change, _whole)) return;
            int fps = _encoder.Fps;
            double often = _lines.Often(fps);
            long waits = (long)(Sender.Waiting * Second) - Second / fps;
            if (_lines.WaitsForTheWay(Sender.Rate, _now)) waits = Math.Max(waits, Ms);
            if (waits > 0)
            {
                _lines.Held(_now);
                _pace.Wait(waits, _now);
                return;
            }

            _lines.Went(_now);
            _busyUntil = _now + (long)(Second / Manages(Seconds));
            Sender.Rate.PictureTime = 1000 / often;
            bool key = _whole, isNew = _pace.IsNew(_change);
            _whole = false;
            double share = _asked.Ask(isNew ? Sender.Rate.Target : Sender.Rate.TargetOnce, fps, _lastGiven == 0 || key ? 0 : _now - _lastGiven, isNew ? often : Math.Min(often, PicturePace.Saving)) / (double)fps;
            share = Math.Min(share, 8.0 * _encoder.MostPicture);
            _lastGiven = _now;
            // The coarsest picture still takes some bits for what is new, and a key picture more of them. What was coarse gets sharper with the next ones.
            double pixels = _encoder.Width * (double)_encoder.Height, coarsest = pixels * (Codec == PictureCodec.Hevc ? 0.012 : 0.02), least = Math.Max(_new * coarsest, 400);
            // A graphics card's encoder does that in lumps, where little of the picture is new.
            double sharp = 1.5 * pixels, chance = _random.NextDouble(), part = _new > 0.2 ? 0.7 + 0.6 * chance : chance > 0.97 ? 20 : 0.1 + 0.8 * chance;
            _owes = key ? sharp : Math.Min(_owes + _new * sharp, sharp);
            int bits = (int)(key ? Math.Clamp(4 * share, 6 * coarsest, pixels) : Math.Clamp(part * share, least, Math.Max(least, Math.Min(_owes, pixels / 2))));
            bits = (int)Math.Max(bits, pixels * (key ? Dear.Key : _new * Dear.Each));
            if (Made != null)
            {
                int at = Pictures.Count - 1 - Pictures.FindLastIndex(p => p.Key);
                double made = key ? 23.9 : Made[at < Made.Length ? at : Made.Length - 17 + (at - Made.Length) % 17];
                bits = (int)Math.Max(key ? 4 * share : 0, made * 1000 * pixels / (1788 * 1006));
            }
            bits = (int)Math.Min(bits, 8.0 * HardwareEncoder.Buffer(_encoder));
            (_owes, _new) = (Math.Max(0, _owes - bits), 0);
            Pictures.Add(new Picture { Time = _now, Key = key, Width = _encoder.Width, Height = _encoder.Height, Bits = bits });
            _pictureAt[(_now - _start) / Ms] = Pictures.Count - 1;
            _asked.CameOut(bits, share, _now, key, isNew);
            Sender.SendVideo(Encoded(Pictures.Count - 1, key, Math.Max(bits / 8, 60)), _now, Codec, !isNew && !key);
            _pace.Went(Pictures.Count, _change, key, often, _encoder.Width * _encoder.Height, _now);
            _pace.CameOut(Pictures.Count, bits, share);
            Pump();
        }

        /// <summary>An encoded picture with its number in it, and no start code inside.</summary>
        private byte[] Encoded(int index, bool key, int size)
        {
            bool hevc = Codec == PictureCodec.Hevc;
            int header = hevc ? 2 : 1, sets = key ? 20 : 0;
            var b = new byte[sets + size];
            Array.Fill(b, (byte)0x55);
            void Unit(int at, int type)
            {
                b.AsSpan(at, 3).Clear();
                b[at + 3] = 1;
                b[at + 4] = (byte)(hevc ? type << 1 : 0x60 | type);
                if (hevc) b[at + 5] = 1;
            }
            if (key)
            {
                Unit(0, hevc ? 32 : 7);
                Unit(10, hevc ? 34 : 8);
            }
            Unit(sets, hevc ? key ? 19 : 1 : key ? 5 : 1);
            for (int i = 0; i < 3; i++) b[sets + 4 + header + i] = (byte)(0x80 | index >> 7 * i & 0x7F);
            return b;
        }

        private SoundKind _kind;
        private int _frames;

        private void Hear()
        {
            At(_now + 10 * Ms, Hear);
            if (_kind != Sender.Sound) (_kind, _frames) = (Sender.Sound, 0);
            if (++_frames < (_kind is SoundKind.Thin or SoundKind.ThinJoined ? 4 : 1)) return;
            _soundTime = _now - _frames * 10 * Ms;
            byte[] packet = _kind switch { SoundKind.Full => new byte[160], SoundKind.Thin => new byte[120], SoundKind.ThinJoined => [0xF7, 0x84, 40, 40, 40, .. new byte[160]], _ => new byte[40] };
            Sender.SendAudio(packet, _soundTime, _frames * RtpOpus.FrameSamples);
            _frames = 0;
            Pump();
        }

        // ─────────────────────────────────────────────
        //  The network
        // ─────────────────────────────────────────────

        private readonly Queue<(long Leaves, int Bytes)> _held = new();
        private readonly Dictionary<long, int> _pictureAt = new();     // its number, by the ms at which it was made
        private readonly Dictionary<long, Picture> _pictureOf = new(); // by the numbers of its packets
        private readonly Dictionary<ushort, long> _soundAt = new();    // when the first sample of a packet was heard
        private long _free, _waved, _lastArrival, _stillUntil, _soundTime, _sent = -1;
        private uint _firstTimestamp;
        private int _waiting;
        private double _wave;

        public void SendRtp(byte[] packet, int length)
        {
            uint ssrc = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(8));
            ushort number = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(2));
            long full = -1;
            if (ssrc == _plan.AudioSsrc) { if (_soundAt.TryAdd(number, _soundTime)) SoundsSent++; }
            else if (ssrc == _plan.RepairSsrc) Repeated++;
            else
            {
                uint timestamp = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(4));
                long time = Pictures[0].Time - _start;
                if (_sent < 0) _firstTimestamp = timestamp;
                time += (timestamp - _firstTimestamp) * 1000L / 9;
                var picture = Pictures[_pictureAt[(time + Ms / 2) / Ms]];
                full = Extend(ref _sent, number);
                if (_pictureOf.TryAdd(full, picture)) picture.Packets++;
                if ((packet[1] & 0x80) != 0) (picture.Ended, picture.Last) = (true, full);
            }
            Leaves(packet.AsSpan(0, length).ToArray(), full);
        }

        public void SendRtcp(byte[] packet, int length) => Leaves(packet.AsSpan(0, length).ToArray());

        /// <param name="full">The whole number of a packet of the picture. It carries 16 bits of it.</param>
        private void Leaves(byte[] packet, long full = -1)
        {
            int bytes = packet.Length + Around;
            Bytes += bytes;
            while (_held.TryPeek(out var first) && first.Leaves <= _now) _waiting -= _held.Dequeue().Bytes;
            if (_waiting + bytes > Buffer) return;                     // it runs over
            _free = Math.Max(_free, _now) + (long)(bytes * 8 * Ms / Kbit(Seconds));
            _held.Enqueue((_free, bytes));
            _waiting += bytes;
            if (_random.NextDouble() < Loss) return;
            // A radio hands its packets over now sooner and now later, which changes within about 50 ms. And now and then the way stands still.
            double same = Math.Exp((_waved - _free) / (Changes * Ms));
            _wave = same * _wave + Math.Sqrt((1 - same * same) * -2 * Math.Log(1 - _random.NextDouble())) * Math.Cos(2 * Math.PI * _random.NextDouble());
            _waved = _free;
            if (StallEvery > 0 && _random.NextDouble() < (_free - _lastArrival) / (double)Second / StallEvery) _stillUntil = _free + (long)(2 * StallMs * _random.NextDouble() * Ms);
            _lastArrival = Math.Max(Math.Max(_lastArrival, _stillUntil), _free + (long)((Trip / 2 + Math.Abs(_wave) * Jitter) * Ms));
            long left = _now;
            long late = Late > 0 && _random.NextDouble() < Late ? (long)(LateMs * Ms) : 0;
            At(_lastArrival + late, () => Arrive(packet, left, full));
        }

        private void Back(byte[] compound)
        {
            if (_random.NextDouble() < (LossBack ?? Loss)) return;
            At(_now + (long)(Trip / 2 * Ms), () => { Sender.OnRtcp(compound); Pump(); });
        }

        private void Arrive(byte[] packet, long left, long full)
        {
            // A browser guesses the rest of the number. After 32,768 lost packets in a row it guesses wrong, and opens none any more (RFC 3711 3.3.1,
            // libsrtp crypto/replay/rdbx.c, srtp_index_guess).
            if (!IsPc && _came >= 0 && full > _came + 32_768) return;
            bool sound = (packet[1] & 0x7F) == _plan.Audio;
            if (sound && _soundAt.TryGetValue(BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(2)), out long heard) && heard >= 0)
            {
                _soundAt[BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(2))] = -1;      // a second copy is too late
                Sounds.Add((_now - heard) / (double)Ms - Trip / 2);
            }
            if (IsPc) _receiver.OnPacket(packet, _now); else Browse(packet, sound, left);
        }

        private static long Extend(ref long highest, ushort number)
        {
            long n = highest < 0 ? 0x10000 + number : highest + (short)(number - (ushort)highest);
            highest = Math.Max(highest, n);
            return n;
        }

        // ─────────────────────────────────────────────
        //  A linked PC
        // ─────────────────────────────────────────────

        private StreamReceiver _receiver;

        private void Tick()
        {
            At(_now + 5 * Ms, Tick);
            _receiver.Tick(_now);
        }

        private void Came(LinkPicture picture)
        {
            var data = picture.Data.Span;
            int at = (picture.IsKeyFrame ? 24 : 4) + (Codec == PictureCodec.Hevc ? 2 : 1), index = 0;
            for (int i = 0; i < 3; i++) index |= (data[at + i] & 0x7F) << 7 * i;
            Pictures[index].Shown = _now;
            picture.Dispose();
        }

        // ─────────────────────────────────────────────
        //  A browser
        // ─────────────────────────────────────────────

        private readonly Dictionary<long, long> _arrived = new();      // when, by the number all streams share, for half a second
        private readonly HashSet<long> _got = new();
        private readonly SortedDictionary<long, (long Asked, int Times)> _missing = new();
        private readonly byte[] _out = new byte[1400];
        private double _trip = 100;                                    // what it takes for the round trip, with the queue in it
        private long _came = -1, _running = -1, _listNext = long.MaxValue, _seen, _lastReportAt, _keyAsked, _progress, _keyCame;
        private uint _lastReport;
        private int _next;

        private void Browse(byte[] packet, bool sound, long left)
        {
            if ((packet[1] & 0x7F) is >= 64 and <= 95)
            {
                if (packet[1] == 200) (_lastReport, _lastReportAt) = (BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(10)), _now);
                return;
            }
            if (packet[16] != 0)                                       // behind the 12 bytes of the header and the 4 of the block's
            {
                // One that came late is in the next list, and what came behind it once more (transport_sequence_number_feedback_generator.cc). The
                // second copy of a packet of sound has the number of the first and does not count.
                long running = Extend(ref _running, BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(17)));
                if (_arrived.TryAdd(running, _now)) _listNext = Math.Min(_listNext, running);
            }
            if (sound) return;
            _trip += ((_now - left) / (double)Ms + Trip / 2 - _trip) / 8;
            bool repair = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(8)) == _plan.RepairSsrc;
            long n = Extend(ref _came, repair ? RtpStream.Repaired(packet) : BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(2)));
            if (!_got.Add(n)) return;
            _missing.Remove(n);
            var picture = _pictureOf[n];
            if (picture.Key) _keyCame = _now;
            if (_seen == 0) _seen = Math.Min(n, _pictureOf.Keys.Min());
            for (; _seen <= n; _seen++) if (!_got.Contains(_seen)) _missing[_seen] = (0, 0);
            Put(n);
            Show();
            Ask();
        }

        // ── Where a browser puts the packets of a picture together (libwebrtc modules/video_coding/packet_buffer.cc, h26x_packet_buffer.cc) ──

        private const int Places = 2048;
        private readonly long[] _place = new long[Places];             // the number of the packet that lies there, or 0
        private readonly bool[] _joined = new bool[Places];            // whether all packets of its picture in front of it are there
        private readonly SortedSet<long> _holes = new();
        private long _first = -1, _newest = -1;
        private bool _begun;

        /// <summary>What comes behind a missing packet waits in the buffer until the repair is there. With H.264 a packet whose place is taken empties
        /// it, gets lost with all the others, and a key picture is asked for. What still comes of the torn picture then lies in the way 2,049
        /// packets later.</summary>
        private void Put(long n)
        {
            if (Codec == PictureCodec.Hevc) { PutHevc(n); return; }
            if (_first < 0) _first = n;
            else if (n < _first)
            {
                if (_begun) return;
                if (_first - n >= Places / 2) Empty();
                _first = n;
            }
            long there = _place[n % Places];
            if (there == n) return;
            if (there != 0)
            {
                Empty();
                AskForKey(0);
                return;
            }
            (_place[n % Places], _joined[n % Places]) = (n, false);
            if (_newest < 0) _newest = n;
            if (n > _newest)
            {
                while (_holes.Count > 0 && _holes.Min < n - 1000) _holes.Remove(_holes.Min);
                for (long hole = Math.Max(_newest + 1, n - 999); hole < n; hole++) _holes.Add(hole);
                _newest = n;
            }
            else _holes.Remove(n);

            for (; _place[n % Places] == n; n++)
            {
                var picture = _pictureOf[n];
                bool begins = !_pictureOf.TryGetValue(n - 1, out var before) || before != picture;
                if (!begins && !(_place[(n - 1) % Places] == n - 1 && _joined[(n - 1) % Places])) return;
                _joined[n % Places] = true;
                if (!picture.Ended || n != picture.Last) continue;
                long from = n;
                while (_place[(from - 1) % Places] == from - 1 && _pictureOf[from - 1] == picture) from--;
                if (!picture.Key && _holes.Count > 0 && _holes.Min <= from) return;
                for (long m = from; m <= n; m++) _place[m % Places] = 0;
                while (_holes.Count > 0 && _holes.Min <= n) _holes.Remove(_holes.Min);
                picture.Together = true;
            }
        }

        /// <summary>With H.265 a packet takes the place of an older one, and a repair that comes behind that is thrown away. No picture is put
        /// together then before the next key picture, and nobody asks for one.</summary>
        private void PutHevc(long n)
        {
            if (_place[n % Places] >= n) return;
            (_place[n % Places], _joined[n % Places]) = (n, false);
            for (; _place[n % Places] == n; n++)
            {
                var picture = _pictureOf[n];
                bool begins = picture.Key && (!_pictureOf.TryGetValue(n - 1, out var before) || before != picture);
                if (!begins && !(_place[(n - 1) % Places] == n - 1 && _joined[(n - 1) % Places])) return;
                _joined[n % Places] = true;
                if (!picture.Ended || n != picture.Last) continue;
                long from = n;
                while (_place[(from - 1) % Places] == from - 1 && _pictureOf[from - 1] == picture) from--;
                if (!(picture.Together = n - from + 1 == picture.Packets)) return;
            }
        }

        private void Empty()
        {
            Array.Clear(_place);
            _holes.Clear();
            (_first, _newest, _begun) = (-1, -1, false);
        }

        /// <summary>Nothing in front of a picture that was decoded is waited for any more.</summary>
        private void EmptyTo(long n)
        {
            if (Codec == PictureCodec.Hevc || _first < 0 || _first > n) return;
            for (int i = 0; i < Places; i++) if (_place[i] <= n) _place[i] = 0;
            while (_holes.Count > 0 && _holes.Min <= n) _holes.Remove(_holes.Min);
            (_first, _begun) = (n + 1, true);
        }

        /// <summary>Shows the next pictures that are whole, and goes on with a whole key picture when they are not.</summary>
        private void Show()
        {
            while (_next < Pictures.Count)
            {
                if (!Pictures[_next].Together)
                {
                    int key = Pictures.FindIndex(_next, p => p.Key && p.Together);
                    if (key < 0) return;
                    // A number without a picture is that of a packet which the sender gave up before it left.
                    foreach (long n in _missing.Keys.Where(n => !_pictureOf.TryGetValue(n, out var of) || of.Time < Pictures[key].Time).ToArray()) _missing.Remove(n);
                    _next = key;
                }
                EmptyTo(Pictures[_next].Last);
                Pictures[_next++].Shown = _progress = _now;
            }
        }

        /// <summary>A missing packet is asked for at once and after each round trip, ten times (nack_requester.cc).</summary>
        private void Ask()
        {
            if (_missing.Count > 1000) { _missing.Clear(); AskForKey(300); }
            var now = _missing.Where(m => m.Value.Asked == 0 || _now - m.Value.Asked >= (long)((_trip + 5) * Ms)).Take(250).ToArray();
            if (now.Length == 0) return;
            int at = RtcpWriter.ReceiverReport(_out, 1);
            BinaryPrimitives.WriteUInt32BigEndian(_out.AsSpan(at), 0x81CD0000 | (uint)(2 + now.Length));
            BinaryPrimitives.WriteUInt32BigEndian(_out.AsSpan(at + 4), 1);
            BinaryPrimitives.WriteUInt32BigEndian(_out.AsSpan(at + 8), _plan.VideoSsrc);
            at += 12;
            foreach (var (n, (_, times)) in now)
            {
                if (times == 9) _missing.Remove(n); else _missing[n] = (_now, times + 1);
                BinaryPrimitives.WriteUInt32BigEndian(_out.AsSpan(at), (uint)(ushort)n << 16);
                at += 4;
            }
            Back(_out.AsSpan(0, at).ToArray());
        }

        private void AskForKey(int every)
        {
            if (_now - _keyAsked < every * Ms) return;
            _keyAsked = _now;
            int at = RtcpWriter.ReceiverReport(_out, 1);
            BinaryPrimitives.WriteUInt32BigEndian(_out.AsSpan(at), 0x81CE0002);
            BinaryPrimitives.WriteUInt32BigEndian(_out.AsSpan(at + 4), 1);
            BinaryPrimitives.WriteUInt32BigEndian(_out.AsSpan(at + 8), _plan.VideoSsrc);
            Back(_out.AsSpan(0, at + 12).ToArray());
        }

        /// <summary>The list of what came and when, and a report. The browser asks for a key picture when there has been none for 200 ms at
        /// the start, and later after three seconds without a picture (video_receive_stream2.cc).</summary>
        private void Report()
        {
            At(_now + ListMs * Ms, Report);
            Ask();
            if (_next == 0) { if (_came >= 0 && _now - _keyCame > 200 * Ms) AskForKey(200); }
            else if (_now - _progress > 3 * Second && _next < Pictures.Count) AskForKey(3000);
            if (_listNext > _running) return;
            var list = new List<PacketArrival>();
            for (; _listNext <= _running; _listNext++) list.Add(new PacketArrival((ushort)_listNext, _arrived.TryGetValue(_listNext, out long time), (uint)(time / 2500)));
            foreach (long old in _arrived.Where(a => _now - a.Value > Second / 2).Select(a => a.Key).ToArray()) _arrived.Remove(old);
            LongestList = Math.Max(LongestList, list.Count);
            if (list.Count > 1450) return;                             // it does not fit into a datagram, and the browser sends none (rtcp_sender.cc)
            uint since = (uint)((_now - _lastReportAt) * 65536 / Second);
            int at = RtcpWriter.ReceiverReport(_out, 1, new ReceptionReport(_plan.VideoSsrc, 0, 0, (uint)_came, _lastReport, since));
            var compound = new byte[at + 24 + 3 * list.Count + 8];
            _out.AsSpan(0, at).CopyTo(compound);
            at += TransportFeedback.Write(compound.AsSpan(at), 1, _plan.VideoSsrc, 0, list.ToArray());
            Back(compound.AsSpan(0, at).ToArray());
        }

        // ─────────────────────────────────────────────
        //  How good it was
        // ─────────────────────────────────────────────

        /// <summary>What a viewer saw, from that second on.</summary>
        /// <param name="First">ms until the first picture.</param>
        /// <param name="Often">Pictures a second.</param>
        /// <param name="Delay">ms that a picture took longer than the way alone, for half of them and for 95 %.</param>
        /// <param name="Frozen">The share of the time in which the last picture stood for more than a quarter second.</param>
        /// <param name="Longest">ms of the longest time without a new picture.</param>
        /// <param name="Lines">The lines of half the pictures, and the fewest of any.</param>
        /// <param name="Kbit">Of the picture.</param>
        internal sealed record Seen(double First, double Often, (double Half, double Most) Delay, double Frozen, double Longest, (int Half, int Fewest) Lines, double Kbit, int Keys);

        public Seen From(double second = 5)
        {
            long from = _start + (long)(second * Second), last = from;
            double frozen = 0, longest = 0;
            int often = 0;
            var delays = new List<double>();
            var shown = Pictures.Where(p => p.Shown >= 0).ToList();
            foreach (var p in shown.Where(p => p.Shown >= from))
            {
                double gap = (p.Shown - last) / (double)Ms;
                longest = Math.Max(longest, gap);
                frozen += Math.Max(0, gap - 250);
                if (gap >= 4) often++;                                 // two that come together are one
                last = p.Shown;
                delays.Add((p.Shown - p.Time) / (double)Ms - Trip / 2);
            }
            double rest = (_now - last) / (double)Ms;
            (longest, frozen) = (Math.Max(longest, rest), frozen + Math.Max(0, rest - 250));
            double time = (_now - from) / (double)Second;
            var made = Pictures.Where(p => p.Time >= from).ToList();
            var lines = made.Select(p => p.Lines).Order().ToList();
            return new(shown.Count == 0 ? -1 : (shown[0].Shown - _start) / (double)Ms, often / time, (Share(delays, 0.5), Share(delays, 0.95)), frozen / 1000 / time, longest,
                lines.Count == 0 ? (0, 0) : (lines[lines.Count / 2], lines[0]), made.Sum(p => (double)p.Bits) / 1000 / time, Pictures.Count(p => p.Key));
        }

        /// <summary>The value that this share of them does not exceed.</summary>
        public static double Share(IEnumerable<double> of, double share)
        {
            var all = of.Order().ToList();
            return all.Count == 0 ? -1 : all[(int)((all.Count - 1) * share)];
        }
    }
}
