using System.IO;
using System.Runtime.InteropServices;

namespace PadForge.Services.RemotePlay.Picture
{
    /// <summary>What the graphics card's HEVC decoder is told of one picture:
    /// DXVA_PicParams_HEVC (dxva.h), which has no gaps between its fields. Most
    /// of it stands in the two parameter sets.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal unsafe struct HevcParameters
    {
        public const int MostKept = 15, MostUsed = 8, WidthsRoom = 19, HeightsRoom = 21;

        /// <summary>The size in the smallest coding blocks.</summary>
        public ushort Width, Height;
        /// <summary>From the lowest bit: the color format in 2, one plane for
        /// each color, the bits of the brightness over 8 in 3, those of a color
        /// in 3, the bits of the low part of a picture's order over 4 in
        /// 4.</summary>
        public ushort Format;
        /// <summary>The surface the picture goes to.</summary>
        public byte Surface;
        /// <summary>How many pictures are kept at most beside this one.</summary>
        public byte MostBeside;
        /// <summary>The smallest coding block as a power of 2 over 3, and the
        /// steps from there to the largest one. The same of the transform
        /// blocks, over 2.</summary>
        public byte Block, BlockSteps, Transform, TransformSteps;
        public byte DepthInter, DepthIntra;
        /// <summary>How many sets of pictures to keep the sequence names, and
        /// how many distant pictures.</summary>
        public byte Sets, Distant;
        /// <summary>The usual length of the two lists of pictures to build on,
        /// less one.</summary>
        public byte First, Second;
        public sbyte Quantizer;
        /// <summary>When the slice has a set of its own that starts from one of
        /// the sequence's: how many pictures that one names.</summary>
        public byte StartsFrom;
        /// <summary>The bits of the slice's own set.</summary>
        public ushort OwnSetBits;
        private ushort _reserved1;
        public uint Tools, Properties;
        public sbyte BlueQuantizer, RedQuantizer;
        /// <summary>Less one, as the widths and the heights are.</summary>
        public byte Columns, Rows;
        public fixed ushort Widths[WidthsRoom];
        public fixed ushort Heights[HeightsRoom];
        public byte QuantizerDepth;
        public sbyte Beta, Tc;
        public byte Merge;
        /// <summary>The picture's place in the order.</summary>
        public int Order;
        /// <summary>The surfaces of the pictures to keep, the highest bit for a
        /// distant one, and 255 where there is none. Then the place of each in
        /// the order.</summary>
        public fixed byte Kept[MostKept];
        private byte _reserved2;
        public fixed int Orders[MostKept];
        /// <summary>Those of them that this picture builds on, by their place in
        /// <see cref="Kept"/>: room for eight before it, for eight after it and
        /// for eight distant ones, and 255 where there is none.</summary>
        public fixed byte Used[3 * MostUsed];
        private uint _reserved3;
        /// <summary>Counts the pictures.</summary>
        public uint Number;

        // Bits of Tools and of Properties that something here sets or reads by name.
        public const uint ScalingLists = 1, DistantPictures = 1 << 17, OutputFlag = 1 << 21;
        public const uint KeyPicture = 1 << 16, Resets = 1 << 17, UsesNone = 1 << 18;

        public readonly int ExtraBits => (int)(Tools >> 22 & 7);
    }

    /// <summary>A picture that stays for this one or for a later one (ITU-T
    /// H.265, 7.4.8).</summary>
    /// <param name="Step">Its place in the order from the picture's own, below 0
    /// for an earlier one.</param>
    /// <param name="Used">The picture itself builds on it.</param>
    internal readonly record struct HevcKept(int Step, bool Used)
    {
        /// <summary>Reads one set of them (7.3.7), the nearest first, the
        /// earlier ones ahead of the later ones.</summary>
        /// <param name="sets">Those of the sequence read so far.</param>
        /// <param name="inSlice">It stands in the head of a slice.</param>
        /// <param name="startsFrom">How many pictures the set names that this
        /// one starts from.</param>
        public static HevcKept[] Read(SetBits bits, List<HevcKept[]> sets, bool inSlice, out int startsFrom)
        {
            startsFrom = 0;
            if (sets.Count > 0 && bits.Take(1) != 0)
            {
                var from = sets[^(inSlice ? (int)bits.Number() + 1 : 1)];
                int back = (int)bits.Take(1), shift = (int)bits.Number() + 1;
                if (back != 0) shift = -shift;
                startsFrom = from.Length;
                var moved = new List<HevcKept>();
                for (int i = 0; i <= from.Length; i++)
                {
                    bool used = bits.Take(1) != 0;
                    int step = (i < from.Length ? from[i].Step : 0) + shift;
                    if ((used || bits.Take(1) != 0) && step != 0) moved.Add(new HevcKept(step, used));
                }
                return moved.OrderBy(k => k.Step > 0).ThenBy(k => Math.Abs(k.Step)).ToArray();
            }
            int earlier = (int)bits.Number(), count = earlier + (int)bits.Number(), at = 0;
            if (count > HevcParameters.MostKept + 1) throw new InvalidDataException($"{count} pictures to keep");
            var set = new HevcKept[count];
            for (int i = 0; i < count; i++)
            {
                if (i == earlier) at = 0;
                at += i < earlier ? -1 - (int)bits.Number() : 1 + (int)bits.Number();
                set[i] = new HevcKept(at, bits.Take(1) != 0);
            }
            return set;
        }
    }

    /// <summary>
    /// A sequence parameter set of HEVC (ITU-T H.265, 7.3.2.2). It is read as
    /// far as its last part, which names the colors and which a decoder can do
    /// without. The order of the fields is also that of Chromium's
    /// media/parsers/h265_parser.cc.
    /// </summary>
    internal sealed class HevcSequence
    {
        /// <summary>The sequence's share.</summary>
        public readonly HevcParameters Parameters;
        public readonly int Id, Width, Height;
        /// <summary>The part of it that is the picture.</summary>
        public readonly (int X, int Y, int Width, int Height) Shown;
        /// <summary>A picture's order travels in so many bits, without the ones
        /// above them.</summary>
        public readonly int OrderBits;
        public readonly List<HevcKept[]> Sets = new();
        public readonly List<(int Order, bool Used)> Distant = new();
        /// <summary>DXVA_Qmatrix_HEVC, or null when every frequency counts the
        /// same.</summary>
        public readonly byte[] Lists;
        /// <summary>See <see cref="ReadNeeds"/>.</summary>
        public readonly List<(int At, int Count)> Overtaking = new();

        /// <summary>BT.709 until <see cref="ReadColors"/> finds
        /// others.</summary>
        public PictureColors Colors { get; private set; } = PictureColors.Bt709;

        public HevcSequence(SetBits bits)
        {
            ref var p = ref Parameters;
            bits.Take(16 + 4);
            int layers = (int)bits.Take(3);
            bits.Take(1);
            PassProfile(bits, layers);
            Id = (int)bits.Number();
            uint format = bits.Number(), planes = format == 3 ? bits.Take(1) : 0;
            (Width, Height) = ((int)bits.Number(), (int)bits.Number());
            Shown = (0, 0, Width, Height);
            if (bits.Take(1) != 0)
            {
                // In colors, of which there is one for two pixels each way.
                long left = 2L * bits.Number(), right = 2L * bits.Number(), top = 2L * bits.Number(), bottom = 2L * bits.Number();
                if (left + right >= Width || top + bottom >= Height) throw new InvalidDataException("nothing of the picture is shown");
                Shown = ((int)left, (int)top, (int)(Width - left - right), (int)(Height - top - bottom));
            }
            uint light = bits.Number(), color = bits.Number(), order = bits.Number();
            OrderBits = 4 + (int)order;
            p.Format = (ushort)(format | planes << 2 | light << 3 | color << 6 | order << 9);
            p.MostBeside = ReadNeeds(bits, layers, Overtaking);
            (p.Block, p.BlockSteps) = ((byte)bits.Number(), (byte)bits.Number());
            (p.Width, p.Height) = ((ushort)(Width >> 3 + p.Block), (ushort)(Height >> 3 + p.Block));
            (p.Transform, p.TransformSteps) = ((byte)bits.Number(), (byte)bits.Number());
            (p.DepthInter, p.DepthIntra) = ((byte)bits.Number(), (byte)bits.Number());
            if (bits.Take(1) != 0)
            {
                p.Tools |= HevcParameters.ScalingLists;
                Lists = ReadLists(bits.Take(1) != 0 ? bits : null);
            }
            p.Tools |= bits.Take(1) << 1 | bits.Take(1) << 2;
            if (bits.Take(1) != 0) p.Tools |= 1u << 3 | bits.Take(4) << 4 | bits.Take(4) << 8 | bits.Number() << 12 | bits.Number() << 14 | bits.Take(1) << 16;
            p.Sets = (byte)bits.Number();
            while (Sets.Count < p.Sets) Sets.Add(HevcKept.Read(bits, Sets, false, out _));
            if (bits.Take(1) != 0)
            {
                p.Tools |= HevcParameters.DistantPictures;
                p.Distant = (byte)bits.Number();
                while (Distant.Count < p.Distant) Distant.Add(((int)bits.Take(OrderBits), bits.Take(1) != 0));
            }
            p.Tools |= bits.Take(1) << 18 | bits.Take(1) << 19;
        }

        /// <summary>Passes over the profile and the level (7.3.3), which the
        /// video parameter set has too.</summary>
        /// <param name="layers">The temporal layers over the lowest
        /// one.</param>
        public static void PassProfile(SetBits bits, int layers)
        {
            const int Profile = 88, Level = 8, MostLayers = 8;
            bits.Take(Profile + Level);
            uint said = layers == 0 ? 0 : bits.Take(2 * MostLayers);
            for (int i = 0; i < layers; i++)
            {
                uint both = said >> 2 * (MostLayers - 1 - i);
                bits.Take(((both & 2) != 0 ? Profile : 0) + ((both & 1) != 0 ? Level : 0));
            }
        }

        /// <summary>Reads what a decoder has to keep, which the video parameter
        /// set says too.</summary>
        /// <param name="overtaking">Gets the place of each number that says how
        /// many pictures may overtake another. There is one for each temporal
        /// layer, or one for all.</param>
        /// <returns>How many pictures are kept at most beside the one being
        /// decoded.</returns>
        public static byte ReadNeeds(SetBits bits, int layers, List<(int At, int Count)> overtaking)
        {
            byte beside = 0;
            for (int i = bits.Take(1) != 0 ? 0 : layers; i <= layers; i++)
            {
                uint kept = bits.Number();
                if (kept > HevcParameters.MostKept) throw new InvalidDataException($"{kept} pictures to keep");
                beside = (byte)kept;
                int at = bits.At;
                bits.Number();
                overtaking.Add((at, bits.At - at));
                bits.Number();
            }
            return beside;
        }

        /// <summary>Reads on, from the set's last part up to the colors
        /// (E.2.1).</summary>
        public void ReadColors(SetBits bits)
        {
            const uint OwnShape = 255, Pal = 5, Ntsc = 6, Bt2020 = 9, Pq = 16;
            if (bits.Take(1) == 0) return;
            if (bits.Take(1) != 0 && bits.Take(8) == OwnShape) bits.Take(32);
            if (bits.Take(1) != 0) bits.Take(1);
            if (bits.Take(1) == 0) return;
            bits.Take(3);
            bool whole = bits.Take(1) != 0;
            uint named = bits.Take(1) != 0 ? bits.Take(24) : 0; // the primaries, the curve and the matrix, a byte each
            Colors = ((named & 0xFF) switch { Pal or Ntsc => PictureColors.Bt601, Bt2020 => PictureColors.Bt2020, _ => PictureColors.Bt709 })
                with { Whole = whole, Pq = (named >> 8 & 0xFF) == Pq };
        }

        /// <summary>How much each frequency counts (7.3.4), in the order of
        /// DXVA_Qmatrix_HEVC: six lists of 16 numbers, six of 64 for blocks of 8,
        /// six for blocks of 16, two for blocks of 32, and then the first number
        /// by itself for each of the last eight.</summary>
        /// <param name="bits">Null for the lists that the standard gives.</param>
        public static byte[] ReadLists(SetBits bits)
        {
            const int Usual = 8, Even = 16;
            var lists = new byte[1000];
            for (int size = 0, start = 0; size < 4; size++)
            {
                int count = size == 3 ? 2 : 6, length = size == 0 ? 16 : 64, alone = 992 + (size == 3 ? 6 : 0);
                for (int i = 0; i < count; i++)
                {
                    var list = lists.AsSpan(start + i * length, length);
                    if (bits != null && bits.Take(1) != 0)
                    {
                        int last = Usual;
                        if (size >= 2) lists[alone + i] = (byte)(last += bits.Signed());
                        foreach (ref byte b in list) b = (byte)(last += bits.Signed());
                        continue;
                    }
                    int back = bits == null ? 0 : (int)bits.Number();
                    if (back > 0) lists.AsSpan(start + (i - back) * length, length).CopyTo(list);
                    else if (size == 0) list.Fill(Even);
                    else (i < count / 2 ? Intra : Inter).CopyTo(list);
                    if (size >= 2) lists[alone + i] = back > 0 ? lists[alone + i - back] : (byte)Even;
                }
                start += count * length;
            }
            return lists;
        }

        /// <summary>Table 7-6.</summary>
        private static ReadOnlySpan<byte> Intra =>
        [
            16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 17, 16, 17, 16, 17, 18, 17, 18, 18, 17, 18, 21, 19, 20, 21, 20, 19, 21, 24, 22, 22, 24,
            24, 22, 22, 24, 25, 25, 27, 30, 27, 25, 25, 29, 31, 35, 35, 31, 29, 36, 41, 44, 41, 36, 47, 54, 54, 47, 65, 70, 65, 88, 88, 115,
        ];

        private static ReadOnlySpan<byte> Inter =>
        [
            16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 17, 17, 17, 17, 17, 18, 18, 18, 18, 18, 18, 20, 20, 20, 20, 20, 20, 20, 24, 24, 24, 24,
            24, 24, 24, 24, 25, 25, 25, 25, 25, 25, 25, 28, 28, 28, 28, 28, 28, 33, 33, 33, 33, 33, 41, 41, 41, 41, 54, 54, 54, 71, 71, 91,
        ];
    }

    /// <summary>A picture parameter set of HEVC (7.3.2.3) and the sequence
    /// parameter set it belongs to.</summary>
    internal sealed unsafe class HevcPicture
    {
        public readonly HevcSequence Sequence;
        /// <summary>The share of both.</summary>
        public readonly HevcParameters Parameters;
        /// <summary>DXVA_Qmatrix_HEVC, or null when every frequency counts the
        /// same.</summary>
        public readonly byte[] Lists;

        /// <param name="sequences">The sequence parameter sets by their
        /// number.</param>
        public HevcPicture(SetBits bits, HevcSequence[] sequences)
        {
            bits.Take(16);
            bits.Number();
            Sequence = sequences[bits.Number()] ?? throw new InvalidDataException("a sequence parameter set is missing");
            Parameters = Sequence.Parameters;
            ref var p = ref Parameters;
            p.Tools |= bits.Take(1) << 20 | bits.Take(1) << 21 | bits.Take(3) << 22 | bits.Take(1) << 25 | bits.Take(1) << 26;
            (p.First, p.Second) = ((byte)bits.Number(), (byte)bits.Number());
            p.Quantizer = (sbyte)bits.Signed();
            p.Properties = bits.Take(1) | bits.Take(1) << 1;
            if (bits.Take(1) != 0)
            {
                p.Properties |= 1 << 2;
                p.QuantizerDepth = (byte)bits.Number();
            }
            (p.BlueQuantizer, p.RedQuantizer) = ((sbyte)bits.Signed(), (sbyte)bits.Signed());
            p.Properties |= bits.Take(1) << 3 | bits.Take(1) << 4 | bits.Take(1) << 5 | bits.Take(1) << 6;
            uint tiles = bits.Take(1), even = 1;
            p.Properties |= tiles << 7 | bits.Take(1) << 8;
            if (tiles != 0)
            {
                (p.Columns, p.Rows) = ((byte)bits.Number(), (byte)bits.Number());
                if (p.Columns > HevcParameters.WidthsRoom || p.Rows > HevcParameters.HeightsRoom) throw new InvalidDataException("too many tiles");
                even = bits.Take(1);
                if (even == 0)
                {
                    int block = 3 + p.Block + p.BlockSteps, round = (1 << block) - 1;
                    fixed (ushort* widths = p.Widths, heights = p.Heights)
                    {
                        ReadSizes(bits, new Span<ushort>(widths, HevcParameters.WidthsRoom), p.Columns, Sequence.Width + round >> block);
                        ReadSizes(bits, new Span<ushort>(heights, HevcParameters.HeightsRoom), p.Rows, Sequence.Height + round >> block);
                    }
                }
                p.Properties |= bits.Take(1) << 10;
            }
            p.Properties |= even << 9 | bits.Take(1) << 11;
            if (bits.Take(1) != 0)
            {
                p.Properties |= bits.Take(1) << 12;
                if (bits.Take(1) != 0) p.Properties |= 1 << 13;
                else (p.Beta, p.Tc) = ((sbyte)bits.Signed(), (sbyte)bits.Signed());
            }
            byte[] own = bits.Take(1) != 0 ? HevcSequence.ReadLists(bits) : null;
            if (Sequence.Lists != null) Lists = own ?? Sequence.Lists;
            p.Properties |= bits.Take(1) << 14;
            p.Merge = (byte)bits.Number();
            p.Properties |= bits.Take(1) << 15;
        }

        /// <summary>The widths of the tiles in their largest coding blocks, or
        /// their heights. The set does not say the last one, which is what is
        /// left.</summary>
        private static void ReadSizes(SetBits bits, Span<ushort> sizes, int last, int left)
        {
            for (int i = 0; i <= last && i < sizes.Length; i++)
            {
                sizes[i] = (ushort)(i < last ? bits.Number() : (uint)left - 1);
                left -= sizes[i] + 1;
            }
        }
    }
}
