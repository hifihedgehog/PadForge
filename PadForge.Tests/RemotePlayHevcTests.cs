using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay.Picture;
using PadForge.Services.RemotePlay.Watch;

namespace PadForge.Tests
{
    /// <summary>Writes parameter sets and the heads of slices bit by bit, in
    /// the order and the codes of ITU-T H.265 7.3.</summary>
    internal sealed class HevcBits
    {
        private readonly List<bool> _bits = new();

        public int Count => _bits.Count;

        /// <summary>A number in so many bits.</summary>
        public HevcBits U(int count, uint value)
        {
            while (--count >= 0) _bits.Add(count < 32 && (value >> count & 1) != 0);
            return this;
        }

        /// <summary>Single bits. A space means nothing.</summary>
        public HevcBits Marks(string marks)
        {
            foreach (char mark in marks) if (mark != ' ') _bits.Add(mark == '1');
            return this;
        }

        /// <summary>Numbers without a fixed length (9.2).</summary>
        public HevcBits N(params uint[] values)
        {
            foreach (uint value in values)
            {
                int zeros = BitOperations.Log2(value + 1);
                U(zeros, 0).U(zeros + 1, value + 1);
            }
            return this;
        }

        /// <summary>The same with a sign: 1, -1, 2, -2 and so on.</summary>
        public HevcBits S(params int[] values) => N(values.Select(v => (uint)(v > 0 ? 2 * v - 1 : -2 * v)).ToArray());

        public HevcBits Add(HevcBits more)
        {
            _bits.AddRange(more._bits);
            return this;
        }

        /// <summary>The NAL unit: its two bytes in front, the mark at the end,
        /// and a 3 after two zeros that a byte of 3 or less follows.</summary>
        public byte[] Unit(int type, int temporal = 0, int layer = 0)
        {
            var bits = new List<bool>(_bits) { true };
            while (bits.Count % 8 != 0) bits.Add(false);
            var unit = new List<byte> { (byte)(type << 1 | layer >> 5), (byte)(layer << 3 | temporal + 1) };
            for (int i = 0, zeros = 0; i < bits.Count; i += 8)
            {
                byte b = 0;
                for (int k = 0; k < 8; k++) b = (byte)(b << 1 | (bits[i + k] ? 1 : 0));
                if (zeros == 2 && b <= 3)
                {
                    unit.Add(3);
                    zeros = 0;
                }
                zeros = b == 0 ? zeros + 1 : 0;
                unit.Add(b);
            }
            return unit.ToArray();
        }
    }

    /// <summary>
    /// Remote Play's picture in HEVC, as far as PadForge itself reads and writes
    /// it: the parameter sets in front of a key picture, and what the graphics
    /// card's decoder is told of each picture. The bits come from
    /// <see cref="HevcBits"/>, and what the card is told is read at the places
    /// that Windows' dxva.h gives.
    /// </summary>
    public class RemotePlayHevcTests
    {
        private const int Next = 1, Key = 19, VideoSet = 32, SequenceSet = 33, PictureSet = 34, Delimiter = 35;
        private const byte None = 0xFF;

        private static byte[] Join(params byte[][] units) => units.SelectMany(unit => (byte[])[0, 0, 0, 1, .. unit]).ToArray();

        // ─────────────────────────────────────────────
        //  The sets
        // ─────────────────────────────────────────────

        private static string[] Layers(string layers) => layers.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        /// <summary>The main profile at level 4 (7.3.3).</summary>
        /// <param name="layers">Two marks for each temporal layer over the lowest
        /// one: whether it has a profile and a level of its own.</param>
        private static HevcBits Profile(string layers = "")
        {
            static HevcBits Main() => new HevcBits().Marks("00 0 00001").U(32, 0x60000000).Marks("1001").U(44, 0);
            var bits = Main().U(8, 120);
            if (layers.Length > 0) bits.Marks(layers.Replace(" ", "").PadRight(16, '0'));
            foreach (string own in Layers(layers))
            {
                if (own[0] == '1') bits.Add(Main());
                if (own[1] == '1') bits.U(8, 93);
            }
            return bits;
        }

        /// <summary>How many pictures are kept and how many overtake another, for
        /// each temporal layer or for the highest one alone.</summary>
        private static HevcBits Needs(string layers, (uint Beside, uint Overtaking)[] needs)
        {
            var bits = new HevcBits().Marks(needs.Length > Layers(layers).Length ? "1" : "0");
            foreach (var (beside, overtaking) in needs) bits.N(beside, overtaking, 0);
            return bits;
        }

        private static byte[] Video(string layers, params (uint, uint)[] needs)
            => new HevcBits().Marks("0000 1 1 000000").U(3, (uint)Layers(layers).Length).Marks("1").U(16, 0xFFFF).Add(Profile(layers)).Add(Needs(layers, needs))
                .Marks("000000").N(0).Marks("1").U(32, 1).U(32, 60).Marks("0").N(0).Marks("0").Unit(VideoSet);

        /// <summary>One of 1920 by 1080, in 1088 lines.</summary>
        /// <param name="tools">What stands between the pictures to keep and the
        /// last part.</param>
        /// <param name="ending">The last part, and whether an extension
        /// follows.</param>
        private static byte[] Sequence(string layers, (uint, uint)[] needs, HevcBits tools, string ending)
            => new HevcBits().Marks("0000").U(3, (uint)Layers(layers).Length).Marks("1").Add(Profile(layers)).N(0, 1, 1920, 1088).Marks("1").N(0, 0, 0, 4)
                .N(0, 0, 4).Add(Needs(layers, needs)).Add(tools).Marks(ending).Unit(SequenceSet);

        /// <summary>The usual ones: blocks of 8 to 64, transforms of 4 to 32, and
        /// one set that keeps the picture before.</summary>
        private static HevcBits UsualTools() => new HevcBits().N(0, 3, 0, 3, 1, 1).Marks("0 1 1 0").N(1).N(1, 0).N(0).Marks("1").Marks("0 1 1");

        /// <summary>Every part that can be there: lists for the frequencies,
        /// blocks without a transform, sets that start from others, and distant
        /// pictures.</summary>
        private static HevcBits EveryTool() => new HevcBits().N(0, 2, 0, 3, 1, 1).Marks("1 1").Add(OwnLists()).Marks("0 0").Marks("1").U(4, 7).U(4, 7).N(0, 2).Marks("1")
            .N(3)
            .N(2, 1).N(0).Marks("1").N(1).Marks("0").N(1).Marks("1")
            .Marks("1 1").N(0).Marks("1  0 1  1  1")
            .Marks("0").N(1, 0).N(1).Marks("1")
            .Marks("1").N(2).U(8, 5).Marks("1").U(8, 9).Marks("0").Marks("0 0");

        private static byte[] Pictures(uint id = 0)
            => new HevcBits().N(id, 0).Marks("0 0 000 0 0").N(0, 0).S(0).Marks("0 0 0").S(0, 0).Marks("0 0 0 0 0 0").Marks("0 0 0 0").N(0).Marks("0 0").Unit(PictureSet);

        /// <summary>The first slice of a key picture.</summary>
        private static byte[] KeySlice(uint set = 0) => new HevcBits().Marks("1 0").N(set).N(2).U(32, 0xA5A5A5A5).Unit(Key);

        /// <summary>Two pictures as an encoder gives them.</summary>
        internal static readonly byte[] First = Join(Video("", (1, 0)), Sequence("", [(1, 0)], UsualTools(), "0 0"), Pictures(), KeySlice()),
            Second = Join(new HevcBits().Marks("1").N(0).N(1).U(8, 1).Marks("1").U(32, 0xA5A5A5A5).Unit(Next));

        /// <summary>Whatever an encoder wrote, the viewer reads that no picture
        /// overtakes another, in the video's set and in the sequence's, and that
        /// the colors are BT.709 between 16 and 235. Nothing else of the picture
        /// changes.</summary>
        [Theory]
        [InlineData("", 1)]
        [InlineData("11 01", 3)]
        [InlineData("00 10", 1)]
        public void EveryEncodersKeyPicture_SaysTheSame(string layers, int numbers)
        {
            const string Colors = "1 0 0 1 101 0 1 00000001 00000001 00000001 0 0 0 0 0 0 0 0";
            string longest = "1 1 11111111" + new string('0', 14) + "11" + new string('0', 14) + "11" + "1 1" + "1 101 1 0" + "1 1 1" + "0 0 0" + "1 1 1 1 1"
                + "1" + new string('0', 31) + "1" + new string('0', 31) + "1" + "0 0" + "0" + "0";
            (uint, uint)[] Layer(uint overtaking) => Enumerable.Range(1, numbers).Select(i => ((uint)i, overtaking * (uint)i)).ToArray();
            foreach (var tools in new Func<HevcBits>[] { UsualTools, EveryTool })
                foreach (string former in new[] { "0 0", Colors, longest })
                    foreach (uint overtaking in new uint[] { 0, 2 })
                    {
                        byte[] Of(uint most, string ending) => Join([Delimiter << 1, 1, 0x50], Video(layers, Layer(most)), Sequence(layers, Layer(most), tools(), ending), Pictures(), KeySlice());
                        byte[] picture = Of(overtaking, former);
                        Assert.True(HevcHeaders.StartWith(picture));
                        Assert.Equal(Convert.ToHexString(Of(0, Colors)), Convert.ToHexString(HevcHeaders.Complete(picture)));
                    }

            byte[] later = Join([Delimiter << 1, 1, 0x50], Second[4..]);
            Assert.False(HevcHeaders.StartWith(later));
            Assert.Equal(later, HevcHeaders.Complete(later).ToArray());
        }

        // ─────────────────────────────────────────────
        //  What the card is told
        // ─────────────────────────────────────────────

        /// <summary>DXVA_PicParams_HEVC as it goes to the driver.</summary>
        private static byte[] Told(HevcStream stream) => MemoryMarshal.AsBytes(new ReadOnlySpan<HevcParameters>(in stream.Parameters)).ToArray();

        private static int Order(byte[] told) => BinaryPrimitives.ReadInt32LittleEndian(told.AsSpan(120));

        /// <summary>The pictures that stay: their surfaces with the mark of a
        /// distant one, and their places in the order.</summary>
        private static (byte Surface, int Order)[] Kept(byte[] told)
        {
            var kept = Enumerable.Range(0, 15).Select(i => (told[124 + i], BinaryPrimitives.ReadInt32LittleEndian(told.AsSpan(140 + 4 * i)))).ToArray();
            int count = Array.FindIndex(kept, k => k.Item1 == None);
            Assert.All(kept[count..], k => Assert.Equal((None, 0), k));
            return kept[..count];
        }

        /// <summary>Which of them the picture builds on: earlier ones, later ones
        /// and distant ones.</summary>
        private static string Used(byte[] told)
            => string.Join(" | ", Enumerable.Range(0, 3).Select(row => string.Join(" ", told[(200 + 8 * row)..(208 + 8 * row)].Where(at => at != None))));

        [Fact]
        public void TheStructures_AreAsLongAsWindowsHasThem()
        {
            Assert.Equal(232, Unsafe.SizeOf<HevcParameters>());
            int Size(string name) => Marshal.SizeOf(typeof(HevcDecoder).GetNestedType(name, BindingFlags.NonPublic));
            Assert.Equal((10, 72, 24), (Size("Slice"), Size("BufferDesc"), Size("ViewDesc")));
        }

        /// <summary>Each number of the two sets has its own place, and so have
        /// the marks. This stream has tiles of three widths and two heights, of
        /// which the set leaves out the last.</summary>
        [Fact]
        public void TheSets_AreToldFieldByField()
        {
            byte[] sequence = new HevcBits().Marks("0000 000 1").Add(Profile()).N(0, 1, 1944, 1096).Marks("1").N(1, 2, 3, 4).N(0, 0, 2).Marks("1").N(4, 0, 0)
                .N(0, 2, 0, 3, 1, 2).Marks("1 0").Marks("1 0").Marks("1").U(4, 7).U(4, 6).N(1, 1).Marks("1")
                .N(1).N(1, 0).N(0).Marks("1").Marks("1").N(2).U(6, 5).Marks("1").U(6, 9).Marks("0").Marks("1 0")
                .Marks("1  1 11111111").U(16, 4).U(16, 3).Marks("1 1").Marks("1 101 1 1").U(8, 6).U(8, 6).U(8, 6).Marks("0 0 0 0 0 0 0  0").Unit(SequenceSet);
            byte[] picture = new HevcBits().N(3, 0).Marks("1 1 010 1 1").N(2, 1).S(-5).Marks("1 0 1").N(2).S(-3, 4).Marks("1 0 1 0 1 1")
                .N(2, 1).Marks("0").N(9, 19).N(14).Marks("1").Marks("0").Marks("1 1 0").S(2, -1).Marks("0 1").N(1).Marks("0 0").Unit(PictureSet);
            byte[] slice = new HevcBits().Marks("1 0").N(3).Marks("00").N(2).Marks("1").U(32, 0xA5A5A5A5).Unit(Key);
            var stream = new HevcStream();
            Assert.True(stream.Read(Join(picture, sequence, slice)));
            Assert.Equal((1944, 1096, (2, 6, 1938, 1082)), (stream.Sequence.Width, stream.Sequence.Height, stream.Sequence.Shown));
            Assert.Equal(PictureColors.Bt601 with { Whole = true }, stream.Sequence.Colors);
            Assert.Equal(6, stream.Surfaces);

            byte[] told = Told(stream), expected = new byte[232];
            Assert.InRange(told[6], 0, 5);
            void At(int place, params int[] bytes) { foreach (int b in bytes) expected[place++] = (byte)b; }
            void Short(int place, params int[] numbers) { foreach (int n in numbers) { At(place, n, n >> 8); place += 2; } }
            void Marks(int place, string marks) => BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(place), Convert.ToUInt32(new string(marks.Replace(" ", "").Reverse().ToArray()), 2));
            Short(0, 1944 / 8, 1096 / 8, 1 | 2 << 9);
            At(6, told[6], 4, 0, 2, 0, 3, 1, 2, 1, 2, 2, 1, -5);
            // From the lowest bit, and a number in several bits also from its lowest.
            Marks(24, "1 1 0 1  1110 0110  10 10 1  1 1 0  1 1 010 1 1");
            Marks(28, "1 0 1 1 0 1 0  1 1 0 1  0 1 0 1 0  1 1 1");
            At(32, -3, 4, 2, 1);
            Short(36, 9, 19, 30);
            Short(74, 14, 19);
            At(116, 2, 2, -1, 1);
            for (int i = 124; i < 139; i++) expected[i] = None;
            for (int i = 200; i < 224; i++) expected[i] = None;
            At(228, 1);
            Assert.Equal(Convert.ToHexString(expected), Convert.ToHexString(told));
        }

        /// <summary>Lists of the sequence's own, of which some repeat others, and
        /// the standard's where a set names none (tables 7-5 and 7-6). A picture
        /// parameter set has its own ahead of them.</summary>
        [Fact]
        public void TheLists_AreToldInTheirOrder()
        {
            // The tables as squares. The numbers go along the diagonals, each from its lower left (6.5.3).
            const string Intra = "16 16 16 16 17 18 21 24 16 16 16 16 17 19 22 25 16 16 17 18 20 22 25 29 16 16 18 21 24 27 31 36 "
                + "17 17 20 24 30 35 41 47 18 19 22 27 35 44 54 65 21 22 25 31 41 54 70 88 24 25 29 36 47 65 88 115";
            const string Inter = "16 16 16 16 17 18 20 24 16 16 16 17 18 20 24 25 16 16 17 18 20 24 25 28 16 17 18 20 24 25 28 33 "
                + "17 18 20 24 25 28 33 41 18 20 24 25 28 33 41 54 20 24 25 28 33 41 54 71 24 25 28 33 41 54 71 91";
            static byte[] Along(string square)
            {
                var numbers = square.Split(' ').Select(byte.Parse).ToArray();
                return Enumerable.Range(0, 15).SelectMany(d => Enumerable.Range(0, d + 1).Where(x => x < 8 && d - x < 8).Select(x => numbers[(d - x) * 8 + x])).ToArray();
            }
            static byte[] Of(int count, Func<int, int> number) => Enumerable.Range(0, count).Select(i => (byte)number(i)).ToArray();
            byte[] intra = Along(Intra), inter = Along(Inter), even = Of(16, _ => 16);
            byte[] rises = Of(16, i => 9 + i), five = Of(16, _ => 5), jumps = Of(64, i => i % 2 == 0 ? 108 : 8), climbs = Of(64, i => 14 + i), wraps = Of(64, i => i == 0 ? 255 : 1);
            byte[] standard = [.. Enumerable.Repeat(even, 6).SelectMany(l => l), .. intra, .. intra, .. intra, .. inter, .. inter, .. inter,
                .. intra, .. intra, .. intra, .. inter, .. inter, .. inter, .. intra, .. inter, 16, 16, 16, 16, 16, 16, 16, 16];
            byte[] own = [.. rises, .. rises, .. even, .. five, .. rises, .. even, .. intra, .. jumps, .. jumps, .. inter, .. inter, .. intra,
                .. climbs, .. climbs, .. intra, .. inter, .. wraps, .. climbs, .. intra, .. intra, 13, 13, 16, 16, 4, 13, 16, 16];

            Assert.Equal(1000, standard.Length);
            Assert.Equal(standard, HevcSequence.ReadLists(null));
            var bits = new SetBits(OwnLists().Unit(SequenceSet)[2..]);
            Assert.Equal(own, HevcSequence.ReadLists(bits));
            Assert.Equal(OwnLists().Count, bits.At);

            byte[] With(string lists, HevcBits numbers = null) => Sequence("", [(1, 0)], new HevcBits().N(0, 3, 0, 3, 1, 1).Marks(lists).Add(numbers ?? new HevcBits()).Marks("1 1 0").N(0).Marks("0 1 1"), "0 0");
            byte[] picture = new HevcBits().N(0, 0).Marks("0 0 000 0 0").N(0, 0).S(0).Marks("0 0 0").S(0, 0).Marks("0 0 0 0 0 0").Marks("0 0 1").Add(OwnLists()).Marks("0").N(0).Marks("0 0").Unit(PictureSet);
            byte[] Lists(byte[] sequence, byte[] pictures)
            {
                var stream = new HevcStream();
                Assert.True(stream.Read(Join(sequence, pictures, KeySlice())));
                return stream.Lists;
            }
            Assert.Null(Lists(With("0"), Pictures()));
            Assert.Null(Lists(With("0"), picture));
            Assert.Equal(standard, Lists(With("1 0"), Pictures()));
            Assert.Equal(own, Lists(With("1 1", OwnLists()), Pictures()));
            Assert.Equal(own, Lists(With("1 0"), picture));
        }

        /// <summary>For each list a mark and then either how far back the one
        /// stands that it repeats, 0 for the standard's, or its numbers as steps.
        /// From the third size on the first number stands by itself in
        /// front (7.3.4).</summary>
        private static HevcBits OwnLists()
        {
            var bits = new HevcBits();
            void Back(params uint[] lists) { foreach (uint back in lists) bits.Marks("0").N(back); }
            void Steps(params IEnumerable<int>[] steps) => bits.Marks("1").S(steps.SelectMany(s => s).ToArray());
            Steps(Enumerable.Repeat(1, 16));
            Back(1, 0);
            Steps([-3], Enumerable.Repeat(0, 15));
            Back(4, 0);

            Back(0);
            Steps(Enumerable.Range(0, 64).Select(i => i % 2 == 0 ? 100 : -100));
            Back(1, 0, 0, 5);

            Steps([5], Enumerable.Repeat(1, 64));
            Back(1, 0, 0);
            Steps([-4], [-5, 2], Enumerable.Repeat(0, 62));
            Back(5);

            Back(0, 1);
            return bits;
        }

        // ─────────────────────────────────────────────
        //  The pictures that stay
        // ─────────────────────────────────────────────

        /// <summary>A sequence of small pictures whose place in the order travels
        /// in four bits.</summary>
        /// <param name="sets">The sets of pictures to keep, with their number in
        /// front, and the same of the distant ones after a mark.</param>
        private static byte[] Small(HevcBits sets, uint beside = 4)
            => new HevcBits().Marks("0000 000 1").Add(Profile()).N(0, 1, 640, 368).Marks("0").N(0, 0, 0).Marks("1").N(beside, 0, 0)
                .N(0, 3, 0, 3, 1, 1).Marks("0 1 1 0").Add(sets).Marks("1 1  0 0").Unit(SequenceSet);

        /// <summary>One set, which keeps the picture before, and no distant
        /// ones.</summary>
        private static HevcBits Before() => new HevcBits().N(1).N(1, 0).N(0).Marks("1").Marks("0");

        private static bool Read(HevcStream stream, params byte[][] units) => stream.Read(Join(units));

        /// <summary>A stream of them after its first key picture.</summary>
        private static HevcStream Begun(HevcBits sets, uint beside = 4)
        {
            var stream = new HevcStream();
            Assert.True(Read(stream, Small(sets, beside), Pictures(), KeySlice()));
            return stream;
        }

        /// <summary>The first slice of a picture that is no key picture.</summary>
        /// <param name="stays">What it says of the pictures that stay: a mark for
        /// a set of the sequence's, or a set of its own after a 0.</param>
        private static byte[] Then(int order, HevcBits stays, int type = Next, int temporal = 0)
            => new HevcBits().Marks("1").N(0, 1).U(4, (uint)order & 15).Add(stays).U(32, 0xA5A5A5A5).Unit(type, temporal);

        /// <summary>A set in the slice, by the steps to earlier pictures and to
        /// later ones, each less one, with the mark of those it builds
        /// on.</summary>
        private static HevcBits Own(params (uint Step, bool Used)[] earlier) => Own(earlier, []);

        private static HevcBits Own((uint Step, bool Used)[] earlier, (uint Step, bool Used)[] later)
        {
            var bits = new HevcBits().Marks("0 0").N((uint)earlier.Length, (uint)later.Length);
            foreach (var (step, used) in earlier.Concat(later)) bits.N(step).Marks(used ? "1" : "0");
            return bits;
        }

        /// <summary>As the encoders here make them. A picture never goes over the
        /// one it builds on, and a key picture begins the order anew.</summary>
        [Fact]
        public void EachPicture_BuildsOnTheOneBefore()
        {
            const uint KeyMarks = 7 << 16;
            static uint Number(byte[] told, int at) => BinaryPrimitives.ReadUInt32LittleEndian(told.AsSpan(at));
            var stream = Begun(Before());
            uint number = 1;
            foreach (int pictures in new[] { 40, 3 })
            {
                byte[] told = Told(stream);
                Assert.Equal((0, 0, " |  | ", KeyMarks, number), (Order(told), Kept(told).Length, Used(told), Number(told, 28) & KeyMarks, Number(told, 228)));
                for (int n = 1; n < pictures; n++)
                {
                    byte before = told[6];
                    Assert.True(Read(stream, Then(n, new HevcBits().Marks("1"))));
                    told = Told(stream);
                    Assert.Equal((n, "0 |  | ", 0u, ++number), (Order(told), Used(told), Number(told, 28) & KeyMarks, Number(told, 228)));
                    Assert.Equal([(before, n - 1)], Kept(told));
                    Assert.NotEqual(before, told[6]);
                    Assert.Equal((0, 0), (told[19], told[20] | told[21] << 8));
                }
                Assert.True(Read(stream, KeySlice()));
                number++;
            }
        }

        /// <summary>The bits that do not travel are counted on from the last
        /// picture that others build on (8.3.1). One of an upper layer does not
        /// count, nor one that nothing builds on, nor one that belongs before its
        /// key picture. After 7 and 14, the low bits 3 mean 19 when 14 counts, and
        /// 3 when it does not.</summary>
        [Theory]
        [InlineData(1, 0, 19)]
        [InlineData(3, 0, 19)]
        [InlineData(5, 0, 19)]
        [InlineData(0, 0, 3)]
        [InlineData(1, 1, 3)]
        [InlineData(7, 0, 3)]
        [InlineData(9, 0, 3)]
        public void ThePlace_IsCountedFromPicturesThatOthersBuildOn(int type, int temporal, int order)
        {
            var stream = Begun(Before());
            Assert.True(Read(stream, Then(7, Own((6, true)))));
            Assert.True(Read(stream, Then(14, Own((6, true)), type, temporal)));
            Assert.Equal(14, Order(Told(stream)));
            Assert.True(Read(stream, Then(3, order == 19 ? Own((4, true)) : Own([], [(3, true), (6, false)]))));
            Assert.Equal(order, Order(Told(stream)));
        }

        /// <summary>A set in the slice says itself what stays, or how it differs
        /// from one of the sequence's. The card wants to know its length and how
        /// many pictures the other one names.</summary>
        [Fact]
        public void ASetInTheSlice_IsToldWithItsLength()
        {
            var stream = Begun(Before());
            void After(int order, HevcBits stays, int startsFrom, string used, params int[] kept)
            {
                Assert.True(Read(stream, Then(order, stays)));
                byte[] told = Told(stream);
                Assert.Equal((order, used), (Order(told), Used(told)));
                Assert.Equal(kept, Kept(told).Select(k => k.Order));
                Assert.Equal((startsFrom, stays.Count == 1 ? 0 : stays.Count - 1), (told[19], told[20] | told[21] << 8));
            }
            After(1, new HevcBits().Marks("1"), 0, "0 |  | ", 0);
            After(2, Own((0, true), (0, false)), 0, "0 |  | ", 1, 0);
            After(3, Own((0, true), (0, false), (0, false)), 0, "0 |  | ", 2, 1, 0);
            // The sequence's set two places on: the picture before becomes the third one back, which only stays, and the second one back is used.
            After(4, new HevcBits().Marks("0 1").N(0).Marks("1").N(1).Marks("0 1  1"), 1, "0 |  | ", 2, 1);
        }

        /// <summary>A picture that is shown before ones that came ahead of it
        /// builds on both sides, and the later ones are told in a row of their
        /// own.</summary>
        [Fact]
        public void LaterPictures_HaveTheirOwnRow()
        {
            var stream = Begun(Before());
            var surfaces = new Dictionary<int, byte> { [0] = Told(stream)[6] };
            void After(int order, HevcBits stays, string used, params int[] kept)
            {
                Assert.True(Read(stream, Then(order, stays)));
                byte[] told = Told(stream);
                Assert.Equal((order, used), (Order(told), Used(told)));
                Assert.Equal(kept.Select(k => (surfaces[k], k)), Kept(told));
                surfaces[order] = told[6];
            }
            After(4, Own((3, true)), "0 |  | ", 0);
            After(2, Own([(1, true)], [(1, true)]), "0 | 1 | ", 0, 4);
            After(1, Own([(0, true)], [(0, false), (1, true)]), "0 | 2 | ", 0, 2, 4);
        }

        /// <summary>A distant picture is named by the low bits of its place, from
        /// the sequence's list or in the slice. Where another one has the same
        /// bits, the slice also says how many rounds back it is, counted on from
        /// the one before in the same row.</summary>
        [Fact]
        public void ADistantPicture_IsFoundByTheLowBits()
        {
            const int Distant = 0x80;
            var stream = Begun(new HevcBits().N(1).N(1, 0).N(0).Marks("1").Marks("1").N(2).U(4, 5).Marks("1").U(4, 9).Marks("0"));
            var surfaces = new Dictionary<int, byte>();
            // Marked with a set of the sequence's. How many of its distant ones follow, how many others, and then each.
            void After(int order, Func<HevcBits, HevcBits> distant, string used, params int[] kept)
            {
                Assert.True(Read(stream, Then(order, distant(new HevcBits().Marks("1")))));
                byte[] told = Told(stream);
                Assert.Equal((order, used), (Order(told), Used(told)));
                Assert.Equal(kept.Select((k, i) => ((byte)(i == 0 ? surfaces[k] : surfaces[k] | Distant), k)), Kept(told));
                surfaces[order] = told[6];
            }
            surfaces[0] = Told(stream)[6];
            for (int n = 1; n < 7; n++) After(n, bits => bits.N(0, 0), "0 |  | ", n - 1);
            for (int n = 7; n < 21; n++) After(n, bits => bits.N(1, 0).U(1, 0).Marks("0"), "0 |  | 1", n - 1, 5);
            After(21, bits => bits.N(1, 0).U(1, 0).Marks("1").N(1), "0 |  | 1", 20, 5);
            After(22, bits => bits.N(1, 0).U(1, 0).Marks("1").N(1), "0 |  | 1", 21, 5);
            After(23, bits => bits.N(0, 2).U(4, 5).Marks("1 1").N(0).U(4, 5).Marks("0 1").N(1), "0 |  | 1", 22, 21, 5);
            After(24, bits => bits.N(1, 1).U(1, 0).Marks("1").N(1).U(4, 5).Marks("1 1").N(0), "0 |  | 1 2", 23, 5, 21);
        }

        // ─────────────────────────────────────────────
        //  A stream that lacks something
        // ─────────────────────────────────────────────

        /// <summary>What a picture needs may never have come. It does not go to
        /// the card then, and the next key picture makes up for all of
        /// it.</summary>
        [Fact]
        public void APictureThatLacksSomething_IsNotDecoded()
        {
            var one = new HevcBits().Marks("1");
            static void Lacks(HevcStream stream, params byte[][] units)
            {
                Assert.Throws<InvalidDataException>(() => Read(stream, units));
                Assert.True(Read(stream, Small(Before()), Pictures(), KeySlice()));
                Assert.Equal(0, Order(Told(stream)));
            }
            Lacks(new HevcStream(), Small(Before()), Pictures(), Then(1, one));   // begun in the middle
            Lacks(new HevcStream(), Pictures(), KeySlice());                      // no set for the sequence
            Lacks(new HevcStream(), Small(Before()), Pictures(), KeySlice(5));    // no such set for pictures
            Lacks(Begun(Before()), Then(2, one));                                 // the picture before is missing
            Lacks(Begun(Before()), Then(1, one), Then(2, one));                   // two at once
            Lacks(Begun(Before()), new HevcBits().Marks("0").U(32, 0xA5A5A5A5).Unit(Next)); // its first slice is missing

            // One that this picture does not build on may be missing.
            var stream = Begun(Before());
            Assert.True(Read(stream, Then(2, Own((0, false), (0, true)))));
            Assert.Equal((0, "0 |  | "), (Assert.Single(Kept(Told(stream))).Order, Used(Told(stream))));

            Assert.False(Read(stream, [39 << 1, 1, 5, 1, 0xFF, 0x80]));
            Assert.False(stream.Read([]));
        }

        /// <summary>The sequence says how many pictures stay at most, and the
        /// card has no surface for one more.</summary>
        [Fact]
        public void MorePicturesThanSaid_DoNotFit()
        {
            var stream = Begun(Before(), beside: 1);
            Assert.Equal(3, stream.Surfaces);
            Assert.True(Read(stream, Then(1, Own((0, true)))));
            Assert.True(Read(stream, Then(2, Own((0, true), (0, false)))));
            Assert.Throws<InvalidDataException>(() => Read(stream, Then(3, Own((0, true), (0, false), (0, false)))));
        }

        /// <summary>Ten bits, or a color for each pixel: the card's decoder is
        /// opened for the main profile alone.</summary>
        [Theory]
        [InlineData(1, 2, 2)]
        [InlineData(1, 0, 2)]
        [InlineData(2, 0, 0)]
        [InlineData(0, 0, 0)]
        public void AnotherProfile_IsRefused(uint format, uint light, uint color)
        {
            byte[] sequence = new HevcBits().Marks("0000 000 1").Add(Profile()).N(0, format, 640, 368).Marks("0").N(light, color, 0).Marks("1").N(1, 0, 0)
                .Add(UsualTools()).Marks("0 0").Unit(SequenceSet);
            Assert.Throws<NotSupportedException>(() => Read(new HevcStream(), sequence, Pictures(), KeySlice()));
        }

        /// <summary>All slices of a picture go to the card, however many there
        /// are. What belongs to another layer and what is no slice stays
        /// behind. A set may come again with other numbers.</summary>
        [Fact]
        public void EverySlice_GoesToTheCard()
        {
            byte[] Follows(int number) => new HevcBits().Marks("0").U(32, 0xA5A5A5A0 + (uint)number).Unit(Key);
            byte[][] units = [Small(Before()), Pictures(), [39 << 1, 1, 5, 1, 0xFF, 0x80], KeySlice(), Follows(1), new HevcBits().Marks("1 0").N(0, 2).Unit(Key, layer: 1), Follows(2), [40 << 1, 1, 0x80]];
            byte[] picture = Join(units);
            var stream = new HevcStream();
            Assert.True(stream.Read(picture));
            Assert.Equal([units[3], units[4], units[6]], stream.Slices.Select(s => picture[s.Start..(s.Start + s.Length)]));
            Assert.Equal((640, 368), (stream.Sequence.Width, stream.Sequence.Height));

            Assert.True(Read(stream, Sequence("", [(1, 0)], UsualTools(), "0 0"), KeySlice()));
            Assert.Equal((1920, 1088, (0, 0, 1920, 1080), 3), (stream.Sequence.Width, stream.Sequence.Height, stream.Sequence.Shown, stream.Surfaces));
            Assert.Single(stream.Slices);
        }

        // ─────────────────────────────────────────────
        //  Drivers
        // ─────────────────────────────────────────────

        private const uint Intel = 0x8086, Nvidia = 0x10DE, Amd = 0x1002;

        /// <summary>The drivers that Chromium does not let decode HEVC either.
        /// NVIDIA's own number is in the last five digits.</summary>
        [Theory]
        [InlineData(Nvidia, 0x1C03u, "27.21.14.5148", false)]
        [InlineData(Nvidia, 0x1C03u, "27.21.14.5147", true)]
        [InlineData(Nvidia, 0x1C03u, "26.21.14.4614", true)]
        [InlineData(Nvidia, 0x2C59u, "32.0.15.6636", false)]
        [InlineData(Amd, 0x98E4u, "27.20.1034.6", true)]
        [InlineData(Amd, 0x98E4u, "31.0.12027.9001", false)]
        [InlineData(Amd, 0x73BFu, "27.20.1034.6", false)]
        [InlineData(Intel, 0x1912u, "20.19.15.4531", true)]
        [InlineData(Intel, 0x1912u, "20.19.15.4283", false)]
        [InlineData(Intel, 0x1912u, "27.20.100.8439", false)]
        [InlineData(Intel, 0x8A56u, "27.20.100.9466", true)]
        [InlineData(Intel, 0x8A56u, "30.0.100.9864", false)]
        [InlineData(Intel, 0x9A49u, "27.20.100.8439", true)]
        [InlineData(Intel, 0x9A49u, "27.20.100.8440", false)]
        public void ADriverThatCrashes_DecodesNoHevc(uint maker, uint model, string driver, bool fails)
            => Assert.Equal(fails, HevcDecoder.Fails((maker, model, Version.Parse(driver))));

        [Theory]
        [InlineData(Intel, 0x7D55u, "32.0.101.6078", false)]
        [InlineData(Intel, 0x7D55u, "32.0.101.6079", true)]
        [InlineData(Intel, 0xB640u, "32.0.101.6971", true)]
        [InlineData(Intel, 0x7D55u, "32.0.101.6972", false)]
        [InlineData(Intel, 0x9A49u, "32.0.101.6079", false)]
        [InlineData(Nvidia, 0x7D55u, "32.0.101.6079", false)]
        public void ADriverThatShowsWrongBlocks_GetsATextureForEachPicture(uint maker, uint model, string driver, bool own)
            => Assert.Equal(own, HevcDecoder.BreaksInOneTexture((maker, model, Version.Parse(driver))));

        /// <summary>A driver whose HEVC encoder stops at another rate is told how
        /// coarse each picture becomes. Every other one keeps a constant rate, and
        /// so does H.264 on all of them.</summary>
        [Theory]
        [InlineData(PictureCodec.Hevc, Intel, "32.0.101.5761", MediaFoundation.EachPictureItsOwn)]
        [InlineData(PictureCodec.Hevc, Intel, "31.0.101.2146", MediaFoundation.EachPictureItsOwn)]
        [InlineData(PictureCodec.Hevc, Intel, "32.0.101.5762", MediaFoundation.ConstantRate)]
        [InlineData(PictureCodec.H264, Intel, "31.0.101.2146", MediaFoundation.ConstantRate)]
        [InlineData(PictureCodec.Hevc, Nvidia, "31.0.15.3623", MediaFoundation.ConstantRate)]
        [InlineData(PictureCodec.Hevc, Amd, "31.0.24002.92", MediaFoundation.ConstantRate)]
        public void ADriverThatStopsAtAnotherRate_IsToldEachPicture(PictureCodec codec, uint maker, string driver, uint mode)
            => Assert.Equal(mode, HardwareEncoder.ModeOf(codec, (maker, 0x9A49, Version.Parse(driver))));
    }
}
