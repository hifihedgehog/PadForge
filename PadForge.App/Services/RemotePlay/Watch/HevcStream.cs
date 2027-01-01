using System.IO;
using System.Numerics;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay.Picture;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>
    /// Reads an HEVC stream picture by picture, as far as the graphics card's
    /// decoder leaves that to the program: the parameter sets, a picture's place
    /// in the order (ITU-T H.265, 8.3.1), the pictures it builds on, and those
    /// that stay for a later one (8.3.2). FFmpeg works them out the same way in
    /// libavcodec/hevc, the order in ps.c and the rest in refs.c, and Chromium
    /// in media/gpu/h265_decoder.cc.
    /// </summary>
    internal sealed unsafe class HevcStream
    {
        /// <summary>What a slice belongs to (table 7-1). The first and the last
        /// kind of key picture, and between them the two that end the order and
        /// begin it anew at 0.</summary>
        private const int FirstKey = 16, FirstReset = 19, LastReset = 20, LastKey = 23;

        /// <summary>Messages ahead of a picture's slices (7.3.5).</summary>
        private const int Messages = 39;

        private const int Earlier = 0, Later = 1, Distant = 2, All = 3, NotUsed = -1;

        private readonly HevcSequence[] _sequences = new HevcSequence[16];
        private readonly byte[][] _pictures = new byte[64][];
        private HevcPicture _sets;
        private int _setsId;
        private PictureLight _light;

        /// <summary>What each surface holds: a picture's place in the order, and
        /// whether the stream may still need it.</summary>
        private (int Order, bool Kept)[] _surfaces = [];
        private int _surface;
        private bool _begun;

        /// <summary>The place in the order that the next one is counted from: the
        /// low bits, which travel, and the rest.</summary>
        private int _low, _high;
        private uint _number;
        private HevcParameters _parameters;

        /// <summary>What the card is told of the picture read last.</summary>
        public ref readonly HevcParameters Parameters => ref _parameters;

        public HevcSequence Sequence => _sets.Sequence;

        /// <summary>The numbers of the picture read last have 10 bits and not
        /// 8.</summary>
        public bool Ten => _sets != null && (_sets.Parameters.Format & Format) == Main10;

        /// <summary>What the last key picture came with. It goes for the pictures
        /// that follow it too.</summary>
        public PictureLight Light { get; private set; }

        /// <summary>DXVA_Qmatrix_HEVC, or null when every frequency counts the
        /// same.</summary>
        public byte[] Lists => _sets.Lists;

        /// <summary>So many it needs: for the pictures that stay, for the one
        /// being decoded, and for the one before it, which may still be on its
        /// way out.</summary>
        public int Surfaces => _surfaces.Length;

        /// <summary>The slices of the picture read last.</summary>
        public readonly List<(int Start, int Length)> Slices = new();

        /// <summary>Reads the stream's next picture. False when the bytes hold
        /// none.</summary>
        /// <exception cref="InvalidDataException">Something is missing, and the
        /// stream has to begin anew.</exception>
        /// <exception cref="NotSupportedException">It is not of the main
        /// profile, nor of the one with 10 bits.</exception>
        public bool Read(ReadOnlySpan<byte> bytes)
        {
            const byte IsFirst = 0x80;
            Slices.Clear();
            _light = default;
            foreach (var (start, length) in AnnexB.Units(bytes))
            {
                var unit = bytes.Slice(start, length);
                if (length < 3 || (unit[0] & 1) != 0 || unit[1] >> 3 != 0) continue; // another layer
                int type = HevcHeaders.TypeOf(unit[0]);
                if (type == HevcHeaders.SequenceSet)
                {
                    var bits = new SetBits(unit);
                    var sequence = new HevcSequence(bits);
                    sequence.ReadColors(bits);
                    _sequences[sequence.Id] = sequence;
                    _sets = null;
                }
                else if (type == HevcHeaders.PictureSet)
                {
                    var bits = new SetBits(unit);
                    bits.Take(16);
                    _pictures[bits.Number()] = unit.ToArray(); // read when a slice names it, since it may come ahead of the sequence's
                    _sets = null;
                }
                else if (type == Messages) _light.Read(unit);
                else if (type <= HevcHeaders.LastSlice)
                {
                    bool first = (unit[2] & IsFirst) != 0;
                    if (first != (Slices.Count == 0)) throw new InvalidDataException("a picture without its first slice, or two at once");
                    if (first) Begin(unit, type);
                    Slices.Add((start, length));
                }
            }
            return Slices.Count > 0;
        }

        /// <summary>The part of <see cref="HevcParameters.Format"/> that a profile
        /// settles. Both have half the colors each way. One has 8 bits for the
        /// brightness and for the colors, and the other one 10 (A.3).</summary>
        private const int Format = 0x1FF, Main = 1, Main10 = 1 | 2 << 3 | 2 << 6;

        private void Use(int id)
        {
            if (_sets != null && _setsId == id) return;
            byte[] set = _pictures[id] ?? throw new InvalidDataException("a picture parameter set is missing");
            (_sets, _setsId) = (new HevcPicture(new SetBits(set), _sequences), id);
            if ((_sets.Parameters.Format & Format) is not (Main or Main10)) throw new NotSupportedException("the stream is not of the main profile");
        }

        /// <summary>Reads the head of a picture's first slice (7.3.6.1), up to
        /// the pictures that stay. What comes after them the card reads
        /// itself.</summary>
        private void Begin(ReadOnlySpan<byte> unit, int type)
        {
            const int LongestHead = 256;
            const byte None = 0xFF;
            bool key = type is >= FirstKey and <= LastKey, reset = type is FirstReset or LastReset;
            if (!key && !_begun) throw new InvalidDataException("the stream begins in the middle");
            bool anew = key && (type <= LastReset || !_begun); // it needs nothing from before it, whatever its head says

            var bits = new SetBits(unit[..Math.Min(unit.Length, LongestHead)]);
            bits.Take(16 + 1);
            if (key) bits.Take(1);
            Use((int)bits.Number());
            _parameters = _sets.Parameters;
            ref var p = ref _parameters;
            if (key) Light = _light;
            if (key) p.Properties |= HevcParameters.KeyPicture | HevcParameters.UsesNone;
            if (reset) p.Properties |= HevcParameters.Resets;
            for (int i = 0; i < HevcParameters.MostKept; i++) p.Kept[i] = None;
            for (int i = 0; i < 3 * HevcParameters.MostUsed; i++) p.Used[i] = None;
            if (_surfaces.Length != p.MostBeside + 2) _surfaces = new (int, bool)[p.MostBeside + 2];

            bits.Take(p.ExtraBits);
            bits.Number(); // whether it builds on one picture at a time, on two or on none
            if ((p.Tools & HevcParameters.OutputFlag) != 0) bits.Take(1);
            int range = 1 << Sequence.OrderBits, low = reset ? 0 : (int)bits.Take(Sequence.OrderBits), high = anew ? 0 : _high;
            if (!anew && low < _low && _low - low >= range / 2) high += range;
            else if (!anew && low > _low && low - _low > range / 2) high -= range;
            p.Order = high + low;
            // Counted from is only a picture of the lowest layer that others of that layer build on, and none that belongs before its key picture.
            if ((unit[1] & 7) == 1 && type is 1 or 3 or 5 or >= FirstKey) (_low, _high) = (low, high);

            Span<bool> stays = stackalloc bool[_surfaces.Length];
            if (!reset) ReadKept(bits, anew, range, stays);
            for (int i = 0; i < stays.Length; i++) _surfaces[i].Kept = stays[i];
            int tried = 0;
            do
            {
                if (tried++ == _surfaces.Length) throw new InvalidDataException("more pictures stay than the stream has said");
                _surface = (_surface + 1) % _surfaces.Length;
            }
            while (stays[_surface]);
            _surfaces[_surface] = (p.Order, true);
            (p.Surface, p.Number) = ((byte)_surface, ++_number);
            _begun = true;
        }

        /// <summary>The pictures that stay. A near one is named by its distance
        /// in the order, a distant one by its own place, and often by the low
        /// bits of that alone.</summary>
        /// <param name="range">So many places the low bits tell apart.</param>
        private void ReadKept(SetBits bits, bool anew, int range, Span<bool> stays)
        {
            ref var p = ref _parameters;
            HevcKept[] near;
            if (bits.Take(1) == 0)
            {
                int from = bits.At;
                near = HevcKept.Read(bits, Sequence.Sets, true, out int startsFrom);
                (p.OwnSetBits, p.StartsFrom) = ((ushort)(bits.At - from), (byte)startsFrom);
            }
            else near = Sequence.Sets[(int)bits.Take(BitsFor(Sequence.Sets.Count))];
            if (anew) return;

            Span<int> counts = stackalloc int[All + 1];
            foreach (var (step, used) in near) Keep(p.Order + step, -1, !used ? NotUsed : step < 0 ? Earlier : Later, false, counts, stays);
            if ((p.Tools & HevcParameters.DistantPictures) == 0) return;
            int named = Sequence.Distant.Count > 0 ? (int)bits.Number() : 0, count = named + (int)bits.Number(), rounds = 0;
            for (int i = 0; i < count; i++)
            {
                var (order, used) = i < named ? Sequence.Distant[(int)bits.Take(BitsFor(Sequence.Distant.Count))] : ((int)bits.Take(Sequence.OrderBits), bits.Take(1) != 0);
                bool whole = bits.Take(1) != 0;
                if (i == named) rounds = 0; // each of the two rows counts on from the one before
                if (whole)
                {
                    rounds += (int)bits.Number();
                    order += (p.Order & -range) - rounds * range;
                }
                Keep(order, whole ? -1 : range - 1, used ? Distant : NotUsed, true, counts, stays);
            }
        }

        /// <summary>As many bits as a number below this one has.</summary>
        private static int BitsFor(int count) => 32 - BitOperations.LeadingZeroCount((uint)count - 1);

        /// <summary>A picture stays, unless it never came. It goes into the
        /// card's list of them, and into the one of those that are
        /// used.</summary>
        /// <param name="mask">The bits of its order that are known.</param>
        private void Keep(int order, int mask, int use, bool distant, Span<int> counts, Span<bool> stays)
        {
            const int IsDistant = 0x80;
            int surface = _surfaces.Length - 1;
            while (surface >= 0 && !(_surfaces[surface].Kept && (_surfaces[surface].Order & mask) == order)) surface--;
            if (surface < 0)
            {
                if (use != NotUsed) throw new InvalidDataException("a picture is missing that this one builds on");
                return;
            }
            if (counts[All] == HevcParameters.MostKept || use != NotUsed && counts[use] == HevcParameters.MostUsed) throw new InvalidDataException("more pictures stay than a card can be told");
            ref var p = ref _parameters;
            if (use != NotUsed) p.Used[use * HevcParameters.MostUsed + counts[use]++] = (byte)counts[All];
            p.Kept[counts[All]] = (byte)(distant ? surface | IsDistant : surface);
            p.Orders[counts[All]++] = _surfaces[surface].Order;
            stays[surface] = true;
        }
    }
}
