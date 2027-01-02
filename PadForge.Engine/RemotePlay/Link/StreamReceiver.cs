using System.Buffers;
using System.Buffers.Binary;
using Concentus.Structs;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Engine.RemotePlay.Link;

/// <summary>
/// The receiving half of a stream: plain RTP in, whole pictures and Opus
/// packets out, RTCP back. It does what a browser's receiver does for the
/// same sender (<see cref="MediaSender"/>).
///
/// <para>It has no thread and no socket. The network thread gives it the
/// packets, and whoever shows the picture calls <see cref="Tick"/> every
/// 5 ms while pictures come. One lock covers both, and the handlers are called
/// under it, so they put what they get into a queue and return.</para>
///
/// <para>No picture waits here for an even pace. Each one goes out as soon as
/// it and all before it are whole. The bytes come from another PC, so every
/// length is checked before anything is copied.</para>
/// </summary>
internal sealed class StreamReceiver
{
    /// <summary>Packets that are remembered: 10 MB, or 0.8 s at 100 Mbit/s. A power of two. When they run out before the time to wait for a
    /// missing packet does, as at 400 Mbit/s, they double, up to what the 16 bits of a sequence number tell apart.</summary>
    private const int Slots = 8192, MostSlots = 32768;
    /// <summary>Packets that may be missing at once: as many as the last key picture had, between these two. When more are, a new key frame
    /// takes fewer than their repairs.</summary>
    private const int LeastMissing = 512, MostMissing = 4096;
    private const int MostPicture = 16 << 20;
    /// <summary>How many packets may have gone out before the first one that came. Asking for them costs one request, and a new key frame a third of a second.</summary>
    private const int BeforeTheFirst = 16;

    /// <summary>A round trip nobody has measured yet (libwebrtc's nack_requester.cc begins with 100 ms).</summary>
    private const long UnknownTrip = 50 * MediaClock.Millisecond;
    private const long LeastPatience = 5 * MediaClock.Millisecond;
    /// <summary>
    /// A packet that is missing for so long is given up. The pictures after it
    /// build on it, so none is shown before a key frame, which takes a round
    /// trip too. On a long way the packet has time to come twice, and nobody
    /// knows at the beginning how long the way is.
    /// </summary>
    private long GiveUpAfter => _trip < 0 ? 2 * MediaClock.Second : Math.Max(250 * MediaClock.Millisecond, 2 * Patience);
    /// <summary>The sender takes two requests within this time for one.</summary>
    private const long KeyFrameInterval = 300 * MediaClock.Millisecond;
    /// <summary>A browser sends its arrival list every 50 to 250 ms, and below 220 kbit/s less often than every 50, so that the lists take no more
    /// than a twentieth of what comes (libwebrtc transport_sequence_number_feedback_generator.cc).</summary>
    private const long ListInterval = 50 * MediaClock.Millisecond;
    /// <summary>A twentieth of this is a report with a short list, sealed, in a datagram.</summary>
    private const int EnoughForAList = 20 * 140;
    /// <summary>While little or nothing comes, a report still tells the streaming PC that somebody watches.</summary>
    private const long QuietInterval = 250 * MediaClock.Millisecond;

    private const int MostInOneList = 400;                             // 116 bytes of marks and 800 of times at most
    private const int MostInOneRequest = 199;
    private const uint Self = 1;                                       // the number of this side in RTCP. It sends no stream, so any will do.
    private const byte RtpFeedback = 205, PayloadFeedback = 206;

    private struct Slot { public long Number; public int Length; public bool Marker; public PictureCodec Codec; }
    private struct Miss { public long Number, Since, Next; }

    private readonly object _gate = new();
    private readonly uint _video, _repair, _audio;
    private readonly int _audio51, _audio71;
    private readonly int _hevc, _hevcRepair;
    private readonly byte _runningId;
    private readonly Action<byte[], int> _sendRtcp;
    private readonly byte[] _out = new byte[LinkCarrier.MaxPacket + IRtpPath.Tail];
    private bool _closed;

    // The picture's packets, by sequence number.
    private Slot[] _slots = NoSlots(Slots);
    private byte[] _bytes = new byte[Slots * LinkCarrier.MaxPacket];
    private long _first, _highest = -1;
    /// <summary>Where the next picture begins, and the first packet from there on that is not known to be there.</summary>
    private long _next, _upTo;
    /// <summary>The same for the newest key picture, or -1.</summary>
    private long _key = -1, _keyUpTo;
    private bool _needKey = true;
    /// <summary>The codec of the last picture that went out.</summary>
    private PictureCodec _codec;
    private long _highestAt, _endAsked, _keyAsked;
    /// <summary>The usual time from one packet of a picture to the next. On a thin line that is many times <see cref="LeastPatience"/>. It counts
    /// as long until two of them have come.</summary>
    private double _between = 100 * MediaClock.Millisecond;
    private bool _paced;

    // The packets that are missing, in the order of their numbers.
    private Miss[] _missing = new Miss[LeastMissing];
    private int _missingCount, _mostMissing = LeastMissing;
    private double _trip = -1, _tripVariation;

    // When packets came, by the number that all streams share. The next list begins with _runNext. That goes back to a packet that was overtaken, and
    // as far as _runBefore at most, where what was new in the last report began. What is new in the next one begins with _runEnd.
    private readonly (long Number, uint Time)[] _arrivals = new (long, uint)[Slots];
    private readonly PacketArrival[] _list = new PacketArrival[MostInOneList];
    private long _runNext, _runBefore, _runEnd, _runHighest = -1;
    private byte _listNumber;

    private long _nextList, _nextQuiet, _listedBytes;
    private long _came, _reportedExpected, _reportedCame, _lastReportAt;
    private uint _lastReport;

    // What the packet of sound after the newest one would be: its number, the one of its first frame, and its time. And how many frames the newest
    // one had, or 0 before the first.
    private ushort _soundPacket, _soundFrame;
    private uint _soundTime;
    private int _soundFrames;

    private long _packets, _byteCount, _pictures, _lost, _repaired, _keyFramesAsked;

    /// <summary>One whole picture, in order.</summary>
    public Action<LinkPicture> PictureReady;
    /// <summary>10 ms of sound, as they came. Several times for a packet that has more.</summary>
    public Action<LinkSound> SoundReady;

    /// <param name="sendRtcp">Sends one compound RTCP packet to the streaming PC. It may change the bytes.</param>
    public StreamReceiver(MediaPlan plan, Action<byte[], int> sendRtcp, long now)
    {
        _video = plan.VideoSsrc;
        _repair = plan.RepairSsrc;
        _audio = plan.AudioSsrc;
        (_audio51, _audio71) = (plan.Audio51, plan.Audio71);
        _hevc = plan.Hevc;
        _hevcRepair = plan.HevcRepair;
        _runningId = plan.VideoExtensions.Sequence;
        _sendRtcp = sendRtcp;
        _keyAsked = now;
        for (int i = 0; i < Slots; i++) _arrivals[i].Number = -1;
    }

    public LinkWatchNumbers Numbers
    {
        get { lock (_gate) return new(_trip < 0 ? -1 : (long)_trip, _packets, _byteCount, _pictures, _lost, _repaired, _keyFramesAsked); }
    }

    /// <summary>Takes one plain RTP packet or compound RTCP packet.</summary>
    public void OnPacket(ReadOnlySpan<byte> p, long now)
    {
        if (p.Length is < 8 or > LinkCarrier.MaxPacket || p[0] >> 6 != 2) return;
        lock (_gate)
        {
            if (_closed) return;
            _packets++;
            _byteCount += p.Length;
            if ((p[1] & 0x7F) is >= 64 and <= 95) OnRtcp(p, now);      // RFC 5761 4
            else OnRtp(p, now);
        }
    }

    /// <summary>Asks again for what is still missing, and reports what came.</summary>
    public void Tick(long now)
    {
        lock (_gate)
        {
            if (_closed) return;
            GiveUp(now);
            AskForMissing(now);
            AskForTheEnd(now);
            if (_needKey) AskForKey(now);
            Report(now);
        }
    }

    /// <summary>The decoder has to start anew. Nothing goes out before the next key frame.</summary>
    public void NeedKeyFrame(long now)
    {
        lock (_gate)
        {
            if (_closed) return;
            _needKey = true;
            AskForKey(now);
        }
    }

    /// <summary>No handler is called once this has returned.</summary>
    public void Close()
    {
        lock (_gate)
        {
            _closed = true;
            PictureReady = null;
            SoundReady = null;
        }
    }

    private void OnRtp(ReadOnlySpan<byte> p, long now)
    {
        if (p.Length < 12) return;
        int header = 12 + 4 * (p[0] & 15), end = p.Length;
        if ((p[0] & 0x20) != 0) end -= p[^1];                          // padding, and its last byte says how much (RFC 3550 5.1)
        if ((p[0] & 0x10) != 0)
        {
            if (end < header + 4) return;
            int body = header + 4, length = 4 * BinaryPrimitives.ReadUInt16BigEndian(p[(header + 2)..]);
            if (end < body + length) return;
            if (BinaryPrimitives.ReadUInt16BigEndian(p[header..]) == 0xBEDE) NoteArrival(p.Slice(body, length), now);
            header = body + length;
        }
        if (end < header) return;
        var payload = p[header..end];
        ushort sequence = BinaryPrimitives.ReadUInt16BigEndian(p[2..]);
        uint ssrc = BinaryPrimitives.ReadUInt32BigEndian(p[8..]);
        bool marker = (p[1] & 0x80) != 0;
        int type = p[1] & 0x7F;
        var codec = type == _hevc || type == _hevcRepair ? PictureCodec.Hevc : PictureCodec.H264;
        if (ssrc == _video) OnVideo(payload, codec, sequence, marker, false, now);
        // A repair has the lost packet's number in front of its payload (RFC 4588 4).
        else if (ssrc == _repair && payload.Length >= 2) OnVideo(payload[2..], codec, BinaryPrimitives.ReadUInt16BigEndian(payload), marker, true, now);
        else if (ssrc == _audio && payload.Length > 0)
            OnSound(payload, type == _audio51 ? 6 : type == _audio71 ? 8 : RtpOpus.Channels, sequence, BinaryPrimitives.ReadUInt32BigEndian(p[4..]));
    }

    /// <summary>
    /// Takes a packet of sound apart into frames of 10 ms, each a packet of its
    /// own (RFC 6716 3.2), and numbers them. A lost packet leaves as many
    /// numbers out as it had frames. Its neighbors say how many that were, and
    /// where one of them had more than the other, the time does. The time alone
    /// would not do: the sender sets it by its clock now and then, and no sound
    /// is missing there. A packet of 5.1 or 7.1 sound has one frame, and its
    /// first byte speaks of its first stream alone.
    /// </summary>
    private void OnSound(ReadOnlySpan<byte> opus, int channels, ushort packet, uint time)
    {
        IList<byte[]> frames = null;
        if (channels == RtpOpus.Channels && (opus[0] & 3) != 0)
        {
            try { frames = OpusPacketInfo.ParseOpusPacket(opus).Frames; }
            catch (Exception) { return; }                              // the bytes come from another PC
        }
        int count = frames?.Count ?? 1;
        bool first = _soundFrames == 0;
        if (first) (_soundPacket, _soundFrame, _soundTime, _soundFrames) = (packet, packet, time, count);
        int ahead = (short)(packet - _soundPacket), by = (int)(time - _soundTime) / RtpOpus.FrameSamples;
        int least = Math.Min(count, _soundFrames), most = Math.Max(count, _soundFrames);
        // One that was overtaken, or a second copy, has those after it between itself and the next.
        by = ahead >= 0 ? Math.Clamp(by, ahead * least, ahead * most) : Math.Clamp(by, (ahead + 1) * most - count, (ahead + 1) * least - count);
        var number = (ushort)(_soundFrame + by);
        if (ahead >= 0) (_soundPacket, _soundFrame, _soundTime, _soundFrames) = ((ushort)(packet + 1), (ushort)(number + count), time + (uint)(count * RtpOpus.FrameSamples), count);
        if (frames == null) SoundReady?.Invoke(new LinkSound(number, opus.ToArray(), first, channels));
        else for (int i = 0; i < count; i++) SoundReady?.Invoke(new LinkSound((ushort)(number + i), [(byte)(opus[0] & ~3), .. frames[i]], first && i == 0));
    }

    /// <summary>Notes when the packet with this running number came (one-byte extensions, RFC 8285 4.2).</summary>
    private void NoteArrival(ReadOnlySpan<byte> extensions, long now)
    {
        for (int at = 0; at < extensions.Length;)
        {
            if (extensions[at] == 0) { at++; continue; }
            int id = extensions[at] >> 4, length = (extensions[at] & 15) + 1;
            if (id == _runningId && length == 2 && at + 3 <= extensions.Length)
            {
                long n = Extend(_runHighest, BinaryPrimitives.ReadUInt16BigEndian(extensions[(at + 1)..]));
                ref var arrival = ref _arrivals[n & Slots - 1];
                // Its sender has made up for it by now, or it is the second copy of a packet of sound, where the first one counts.
                if (n < _runBefore || arrival.Number >= n) return;
                // The next list goes back to one that was overtaken and names what came behind it once more, as a browser's does
                // (libwebrtc modules/remote_bitrate_estimator/transport_sequence_number_feedback_generator.cc).
                _runNext = _runHighest < 0 ? n : Math.Min(_runNext, n);
                _runHighest = Math.Max(_runHighest, n);
                arrival = (n, (uint)(now / 2500));                     // in units of 250 microseconds
                return;
            }
            at += 1 + length;
        }
    }

    /// <summary>A sequence number with the count of its wraps in front of its 16 bits. The count begins at 1, so nothing falls below 0.</summary>
    private static long Extend(long highest, ushort number)
    {
        if (highest < 0) return 0x10000 + number;
        long n = highest & ~0xFFFFL | number;
        return n - highest > 0x8000 ? n - 0x10000 : highest - n > 0x8000 ? n + 0x10000 : n;
    }

    private ref Slot SlotOf(long n) => ref _slots[n & _slots.Length - 1];
    private Span<byte> BytesOf(long n) => _bytes.AsSpan((int)(n & _slots.Length - 1) * LinkCarrier.MaxPacket, SlotOf(n).Length);

    private static Slot[] NoSlots(int count)
    {
        var slots = new Slot[count];
        foreach (ref var slot in slots.AsSpan()) slot.Number = -1;
        return slots;
    }

    /// <summary>Room for twice as many packets, with the ones that wait in it. False when there is no more.</summary>
    private bool Grow()
    {
        int count = _slots.Length;
        if (count == MostSlots) return false;
        var (slots, bytes) = (_slots, _bytes);
        _slots = NoSlots(2 * count);
        _bytes = GC.AllocateUninitializedArray<byte>(2 * count * LinkCarrier.MaxPacket);
        for (long n = _next; n <= _highest; n++)
        {
            int at = (int)(n & count - 1);
            if (slots[at].Number != n) continue;
            SlotOf(n) = slots[at];
            bytes.AsSpan(at * LinkCarrier.MaxPacket, slots[at].Length).CopyTo(BytesOf(n));
        }
        return true;
    }

    private void OnVideo(ReadOnlySpan<byte> payload, PictureCodec codec, ushort sequence, bool marker, bool repair, long now)
    {
        long n = Extend(_highest, sequence);
        bool startsKey = StartsKey(payload, codec);
        if (_highest < 0)
        {
            _first = _next = _upTo = n;
            _highest = n - 1;
            _keyAsked = now;                                           // a stream begins with a key frame, so the first request can wait
            if (!startsKey)
            {
                _next = _upTo = n - BeforeTheFirst;
                for (long before = _next; before < n; before++) AddMissing(before, now);
            }
        }
        if (!repair && n >= _first) _came++;
        if (n < _next || SlotOf(n).Number == n) return;                // too late, or the second copy

        int at = FindMissing(n);
        if (at >= 0)
        {
            if (n < _first) _lost += repair ? 1 : 0;
            else if (!repair) _lost--;                                 // it was only overtaken
            if (repair) _repaired++;                                   // asked for or not: on a far way the sender sends a copy before it is asked
            RemoveMissing(at);
        }
        else if (n > _highest)
        {
            long gap = n - _highest - 1;
            _lost += gap;
            if (repair) { _lost++; _repaired++; }                      // the copy is here before anything showed the loss
            if (gap == 0 && SlotOf(_highest) is { Marker: false } last && last.Number == _highest)
            {
                _between = _paced ? _between + (now - _highestAt - _between) / 8 : now - _highestAt;
                _paced = true;
            }
            bool fits = _missingCount + gap <= _mostMissing;
            while (fits && n - _next >= _slots.Length) fits = Grow();
            if (!fits)
            {
                // More is missing than can be asked for. It goes on with the next key frame.
                _needKey = true;
                MoveTo(n);
            }
            else for (long lost = n - gap; lost < n; lost++) AddMissing(lost, now);
            _highest = n;
            _highestAt = now;
            _endAsked = 0;
        }

        SlotOf(n) = new Slot { Number = n, Length = payload.Length, Marker = marker, Codec = codec };
        payload.CopyTo(BytesOf(n));
        if (startsKey && n > _key) _key = _keyUpTo = n;
        if (_needKey && !KeyStartsAt(_next))
        {
            // Without a key frame nothing in front of the next one is of use.
            if (_key > _next) MoveTo(_key);
            else if (_highest - _next >= _slots.Length / 2) MoveTo(_highest - _slots.Length / 4);
        }

        Deliver(now);
        GiveUp(now);
        AskForMissing(now);
        if (_needKey) AskForKey(now);
    }

    /// <summary>A key picture begins with its first parameter set, alone or first in a packet of several units: the sequence parameter set of
    /// H.264 (7, in a STAP-A 24), the video parameter set of HEVC (32, in an aggregation packet 48).</summary>
    private static bool StartsKey(ReadOnlySpan<byte> payload, PictureCodec codec)
    {
        if (payload.Length == 0) return false;
        if (codec == PictureCodec.Hevc) return HevcType(payload[0]) == 32 || HevcType(payload[0]) == 48 && payload.Length > 4 && HevcType(payload[4]) == 32;
        return (payload[0] & 31) == 7 || (payload[0] & 31) == 24 && payload.Length > 3 && (payload[3] & 31) == 7;
    }

    /// <summary>The kind of a NAL unit or packet of HEVC, from the first of the two bytes of its header.</summary>
    private static int HevcType(byte header) => header >> 1 & 63;

    private bool KeyStartsAt(long n) => SlotOf(n).Number == n && StartsKey(BytesOf(n), SlotOf(n).Codec);

    /// <summary>Forgets everything in front of this packet.</summary>
    private void MoveTo(long n)
    {
        _next = n;
        _upTo = Math.Max(_upTo, n);
        int gone = 0;
        while (gone < _missingCount && _missing[gone].Number < n) gone++;
        _missingCount -= gone;
        if (gone > 0) Array.Copy(_missing, gone, _missing, 0, _missingCount);
    }

    /// <summary>Goes on over the packets that are there, up to the end of the picture. False when one is missing.</summary>
    private bool IsWhole(ref long upTo)
    {
        for (; ; upTo++)
        {
            ref var s = ref SlotOf(upTo);
            if (s.Number != upTo) return false;
            if (s.Marker) return true;
        }
    }

    private void Deliver(long now)
    {
        while (true)
        {
            if (!IsWhole(ref _upTo))
            {
                // A newer key picture that is whole ends the wait for an older one that is not.
                if (_key <= _next || !IsWhole(ref _keyUpTo)) return;
                MoveTo(_key);
                _upTo = _keyUpTo;
            }
            long from = _next, to = _upTo;
            _next = _upTo = to + 1;
            bool key = KeyStartsAt(from);
            // No picture builds on one of the other codec.
            _needKey |= !key && SlotOf(from).Codec != _codec;
            if (_needKey && !key) continue;
            var picture = Join(from, to, key, now);
            _needKey = picture == null;
            if (picture == null) continue;
            _codec = picture.Codec;
            if (key) _mostMissing = (int)Math.Clamp(to - from + 1, LeastMissing, MostMissing);
            _pictures++;
            if (PictureReady is { } ready) ready(picture);
            else picture.Dispose();
        }
    }

    /// <summary>Puts the packets of one picture together. Null when they do not fit together, which no loss can cause.</summary>
    private LinkPicture Join(long from, long to, bool key, long now)
    {
        var count = new Units(default);
        if (!Join(from, to, ref count) || count.Length is 0 or > MostPicture) return null;
        byte[] data = ArrayPool<byte>.Shared.Rent(count.Length);
        var units = new Units(data);
        Join(from, to, ref units);
        return new LinkPicture(data, units.Length, key, now, SlotOf(from).Codec);
    }

    private bool Join(long from, long to, ref Units units)
    {
        var codec = SlotOf(from).Codec;
        bool open = false;                                             // a unit that came in pieces is not finished
        for (long n = from; n <= to; n++)
        {
            ReadOnlySpan<byte> p = BytesOf(n);
            if (p.Length == 0) continue;
            if (SlotOf(n).Codec != codec) return false;
            if (!(codec == PictureCodec.Hevc ? AddHevc(p, ref open, ref units) : AddH264(p, ref open, ref units))) return false;
        }
        return !open;
    }

    private static bool AddH264(ReadOnlySpan<byte> p, ref bool open, ref Units units)
    {
        int type = p[0] & 31;
        bool piece = type == 28 && p.Length >= 2;                      // FU-A, RFC 6184 5.8
        if (open != (piece && (p[1] & 0x80) == 0)) return false;
        if (type is >= 1 and <= 23) units.Add(p);                      // a single NAL unit, 5.6
        else if (piece)
        {
            if (!open) units.Add([(byte)(p[0] & 0xE0 | p[1] & 31)]);
            units.Continue(p[2..]);
            open = (p[1] & 0x40) == 0;
        }
        else return type == 24 && AddEach(p[1..], 1, ref units);       // STAP-A, 5.7.1
        return true;
    }

    /// <summary>HEVC without the numbers for another order of decoding (RFC 7798), which no sender here uses.</summary>
    private static bool AddHevc(ReadOnlySpan<byte> p, ref bool open, ref Units units)
    {
        int type = HevcType(p[0]);
        bool piece = type == 49 && p.Length >= 3;                      // a fragmentation unit, 4.4.3
        if (open != (piece && (p[2] & 0x80) == 0)) return false;
        if (type < 48 && p.Length >= 2) units.Add(p);                  // a single NAL unit, 4.4.1
        else if (piece)
        {
            // The unit's own header has its kind in place of the packet's.
            if (!open) units.Add([(byte)(p[0] & 0x81 | (p[2] & 63) << 1), p[1]]);
            units.Continue(p[3..]);
            open = (p[2] & 0x40) == 0;
        }
        else return type == 48 && p.Length >= 2 && AddEach(p[2..], 2, ref units);      // an aggregation packet, 4.4.2
        return true;
    }

    /// <summary>Units one behind the other, each with its length in two bytes in front. A unit has at least its header.</summary>
    private static bool AddEach(ReadOnlySpan<byte> rest, int header, ref Units units)
    {
        while (rest.Length > 0)
        {
            int length = rest.Length >= 2 ? BinaryPrimitives.ReadUInt16BigEndian(rest) : 0;
            if (length < header || length > rest.Length - 2) return false;
            units.Add(rest.Slice(2, length));
            rest = rest[(2 + length)..];
        }
        return true;
    }

    /// <summary>NAL units one behind the other, each with a start code of four bytes. Without a place to put them it only counts.</summary>
    private ref struct Units(Span<byte> into)
    {
        private readonly Span<byte> _into = into;
        public int Length;

        public void Add(scoped ReadOnlySpan<byte> unit)
        {
            Continue([0, 0, 0, 1]);
            Continue(unit);
        }

        public void Continue(scoped ReadOnlySpan<byte> bytes)
        {
            if (_into.Length > 0) bytes.CopyTo(_into[Length..]);
            Length += bytes.Length;
        }
    }

    private void AddMissing(long n, long now)
    {
        if (_missingCount == _missing.Length) Array.Resize(ref _missing, 2 * _missingCount);
        _missing[_missingCount++] = new Miss { Number = n, Since = now, Next = now };
    }

    private int FindMissing(long n)
    {
        int low = 0, high = _missingCount - 1;
        while (low <= high)
        {
            int middle = low + high >> 1;
            long number = _missing[middle].Number;
            if (number == n) return middle;
            if (number < n) low = middle + 1; else high = middle - 1;
        }
        return -1;
    }

    private void RemoveMissing(int at) => Array.Copy(_missing, at + 1, _missing, at, --_missingCount - at);

    /// <summary>How long an answer may take before the question goes out again: the round trip and four times its variation (RFC 6298 2.3).</summary>
    private long Patience => _trip < 0 ? UnknownTrip : (long)(_trip + Math.Max(4 * _tripVariation, LeastPatience));

    private void Learn(long trip)
    {
        if (_trip < 0) { _trip = trip; _tripVariation = trip / 2.0; return; }
        _tripVariation += (Math.Abs(trip - _trip) - _tripVariation) / 4;
        _trip += (trip - _trip) / 8;
    }

    /// <summary>Stops waiting for what has been missing for too long, and for everything that builds on it.</summary>
    private void GiveUp(long now)
    {
        while (_missingCount > 0 && now - _missing[0].Since > GiveUpAfter)
        {
            long lost = _missing[0].Number;
            _needKey = true;
            MoveTo(_key > lost ? _key : lost + 1);
        }
        if (_highest < _next || SlotOf(_highest).Marker || now - _highestAt <= GiveUpAfter) return;
        _needKey = true;                                               // the end of a picture never came
        MoveTo(_highest + 1);
    }

    /// <summary>Asks for the packets that are missing (generic NACK, RFC 4585 6.2.1): at once when a later one shows the gap, and again when no answer came.</summary>
    private void AskForMissing(long now)
    {
        var body = _out.AsSpan(20);
        int entries = 0;
        long first = 0;
        int more = 0;
        for (int i = 0; i < _missingCount; i++)
        {
            ref var miss = ref _missing[i];
            if (now < miss.Next) continue;
            if (entries > 0 && miss.Number - first <= 16) more |= 1 << (int)(miss.Number - first - 1);
            else
            {
                if (entries == MostInOneRequest) break;                // the others are due at the next tick
                entries++;
                first = miss.Number;
                more = 0;
            }
            BinaryPrimitives.WriteUInt16BigEndian(body[(4 * entries - 4)..], (ushort)first);
            BinaryPrimitives.WriteUInt16BigEndian(body[(4 * entries - 2)..], (ushort)more);
            miss.Next = now + (_trip < 0 ? Math.Max(Patience, now - miss.Since) : Patience);       // twice as long each time, until it is known
        }
        if (entries > 0) Request(RtpFeedback, 1, 4 * entries);
    }

    /// <summary>
    /// A picture stopped before its last packet. The next picture would show
    /// the gap, and that is 17 ms away. So this asks for the next three
    /// packets as soon as nothing came for 5 ms, or on a thin line for three
    /// times as long as a packet takes there. The sender leaves out numbers it
    /// has not sent yet, and what is on its way would only go again.
    /// </summary>
    private void AskForTheEnd(long now)
    {
        if (_trip < 0 || _highest < _next || SlotOf(_highest).Marker || _needKey && !KeyStartsAt(_next)) return;
        if (now - _highestAt < Math.Max(LeastPatience, (long)(3 * _between)) + (long)(2 * _tripVariation) || _endAsked != 0 && now - _endAsked < Patience) return;
        _endAsked = now;
        BinaryPrimitives.WriteUInt16BigEndian(_out.AsSpan(20), (ushort)(_highest + 1));
        BinaryPrimitives.WriteUInt16BigEndian(_out.AsSpan(22), 3);
        Request(RtpFeedback, 1, 4);
    }

    /// <summary>Asks for a key frame (picture loss indication, RFC 4585 6.3.1), again after a while in case the request or the picture got lost.</summary>
    private void AskForKey(long now)
    {
        if (KeyStartsAt(_next)) return;                                // one is on its way, and its gaps are asked for
        long wait = _highest < 0 ? MediaClock.Second : Math.Max(KeyFrameInterval, (long)(2 * _trip));
        if (now - _keyAsked < wait) return;
        _keyAsked = now;
        _keyFramesAsked++;
        Request(PayloadFeedback, 1, 0);
    }

    /// <summary>Sends one feedback message about the picture (RFC 4585 6.1). Its body is in the buffer already, behind the 20 bytes written here.</summary>
    private void Request(byte type, int format, int body)
    {
        var b = _out.AsSpan(RtcpWriter.ReceiverReport(_out, Self));
        b[0] = (byte)(0x80 | format);
        b[1] = type;
        BinaryPrimitives.WriteUInt16BigEndian(b[2..], (ushort)(2 + body / 4));
        BinaryPrimitives.WriteUInt32BigEndian(b[4..], Self);
        BinaryPrimitives.WriteUInt32BigEndian(b[8..], _video);
        _sendRtcp(_out, 20 + body);
    }

    /// <summary>What came, every 50 ms while packets arrive, and a sign of life four times a second while few or none do.</summary>
    private void Report(long now)
    {
        bool arrived = _runNext <= _runHighest;
        if (now < (arrived && _byteCount - _listedBytes >= EnoughForAList ? _nextList : _nextQuiet)) return;
        _listedBytes = _byteCount;
        _nextList = now + ListInterval;
        _nextQuiet = now + QuietInterval;
        _runNext = Math.Max(_runNext, _runHighest - Slots + 1);        // what is older is not remembered
        if (arrived) (_runBefore, _runEnd) = (_runEnd, _runHighest + 1);
        do
        {
            int o = _highest < 0 ? RtcpWriter.ReceiverReport(_out, Self) : RtcpWriter.ReceiverReport(_out, Self, AboutThePicture(now));
            o += WriteClock(_out.AsSpan(o), now);
            if (arrived)
            {
                int n = 0;
                for (; n < MostInOneList && _runNext <= _runHighest; n++, _runNext++)
                {
                    var (number, time) = _arrivals[_runNext & Slots - 1];
                    _list[n] = new PacketArrival((ushort)_runNext, number == _runNext, time);
                }
                o += TransportFeedback.Write(_out.AsSpan(o), Self, _video, _listNumber++, _list.AsSpan(0, n));
            }
            _sendRtcp(_out, o);
        }
        while (_runNext <= _runHighest);
    }

    private ReceptionReport AboutThePicture(long now)
    {
        long expected = _highest - _first + 1;
        long newly = expected - _reportedExpected, lost = newly - (_came - _reportedCame);
        _reportedExpected = expected;
        _reportedCame = _came;
        return new ReceptionReport(_video, (byte)(lost <= 0 ? 0 : Math.Min(255, lost * 256 / newly)), (int)(expected - _came), (uint)(_highest - 0x10000),
            _lastReport, _lastReport == 0 ? 0 : (uint)((now - _lastReportAt) * 65536 / MediaClock.Second));
    }

    /// <summary>This side's clock (receiver reference time, RFC 3611 4.4). The sender gives it back at once, so the round trip is known before the first packet is lost.</summary>
    private static int WriteClock(Span<byte> b, long now)
    {
        BinaryPrimitives.WriteUInt32BigEndian(b, 0x80CF0004);
        BinaryPrimitives.WriteUInt32BigEndian(b[4..], Self);
        BinaryPrimitives.WriteUInt32BigEndian(b[8..], 0x04000002);
        BinaryPrimitives.WriteUInt64BigEndian(b[12..], MediaClock.Ntp(now));
        return 20;
    }

    private void OnRtcp(ReadOnlySpan<byte> compound, long now)
    {
        while (compound.Length >= 8)
        {
            int length = 4 + 4 * BinaryPrimitives.ReadUInt16BigEndian(compound[2..]);
            if (compound[0] >> 6 != 2 || length > compound.Length) return;
            var p = compound[..length];
            if (p[1] == 200 && length >= 28 && BinaryPrimitives.ReadUInt32BigEndian(p[4..]) == _video)
            {
                _lastReport = BinaryPrimitives.ReadUInt32BigEndian(p[10..]);         // the middle of the NTP time, for the next report (RFC 3550 6.4.1)
                _lastReportAt = now;
            }
            else if (p[1] == 207) ReadClock(p, now);
            compound = compound[length..];
        }
    }

    /// <summary>This side's own clock on its way back (DLRR, RFC 3611 4.5).</summary>
    private void ReadClock(ReadOnlySpan<byte> p, long now)
    {
        for (int o = 8; o + 16 <= p.Length; o += 4 + 4 * BinaryPrimitives.ReadUInt16BigEndian(p[(o + 2)..]))
        {
            if (p[o] != 5 || BinaryPrimitives.ReadUInt32BigEndian(p[(o + 4)..]) != Self) continue;
            uint sent = BinaryPrimitives.ReadUInt32BigEndian(p[(o + 8)..]), held = BinaryPrimitives.ReadUInt32BigEndian(p[(o + 12)..]);
            long trip = (int)(MediaClock.NtpMiddle(now) - sent - held) * MediaClock.Second / 65536;
            if (trip >= 0 && trip < 10 * MediaClock.Second) Learn(trip);
        }
    }
}
