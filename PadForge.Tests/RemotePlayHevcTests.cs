using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using PadForge.Engine;
using PadForge.Engine.RemotePlay.Link;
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

        /// <param name="hides">Some of the picture's signs do not travel, which the
        /// card is told.</param>
        /// <param name="across">How many tiles lie side by side. All are of one
        /// size.</param>
        private static byte[] Pictures(uint id = 0, bool hides = false, uint across = 1, uint down = 1)
        {
            bool tiles = across * down > 1;
            var bits = new HevcBits().N(id, 0).Marks("0 0 000").Marks(hides ? "1" : "0").Marks("0").N(0, 0).S(0).Marks("0 0 0").S(0, 0).Marks("0 0 0 0").Marks(tiles ? "1 0" : "0 0");
            if (tiles) bits.N(across - 1, down - 1).Marks("1 0");
            return bits.Marks("0 0 0 0").N(0).Marks("0 0").Unit(PictureSet);
        }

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
            // The highest layer keeps five pictures, the most of level 4 at this size (A.4.2), and each one below it one less. All of them overtake another, or none.
            (uint, uint)[] Layer(uint overtaking) => Enumerable.Range(6 - numbers, numbers).Select(i => ((uint)i, overtaking * (uint)i)).ToArray();
            foreach (var tools in new Func<HevcBits>[] { UsualTools, EveryTool })
                foreach (string former in new[] { "0 0", Colors, longest })
                    foreach (uint overtaking in new uint[] { 0, 1 })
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
        /// <param name="cut">What is cut off the picture on the left, on the right,
        /// at the top and at the bottom, in colors.</param>
        private static byte[] Small(HevcBits sets, uint beside = 4, params uint[] cut)
            => new HevcBits().Marks("0000 000 1").Add(Profile()).N(0, 1, 640, 368).Marks(cut.Length > 0 ? "1" : "0").N(cut).N(0, 0, 0).Marks("1").N(beside, 0, 0)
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
        /// 3 when it does not. The types and the layer are taken for their numbers
        /// alone: an encoder gives 3 and 5 to upper layers, and this sequence has
        /// none.</summary>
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

        /// <summary>Pictures may go by sets of their own. Each of the sets may come
        /// again alone and with other numbers.</summary>
        [Fact]
        public void EachPicture_GoesByTheSetItNames()
        {
            const uint SignsHidden = 1 << 25;
            var stream = new HevcStream();
            void Goes(bool hides, params byte[][] units)
            {
                Assert.True(Read(stream, units));
                Assert.Equal(hides, (BinaryPrimitives.ReadUInt32LittleEndian(Told(stream).AsSpan(24)) & SignsHidden) != 0);
            }
            Goes(false, Small(Before()), Pictures(), Pictures(1, hides: true), KeySlice());
            Goes(true, KeySlice(1));
            Goes(false, KeySlice());
            Goes(true, Pictures(hides: true), KeySlice());
        }

        /// <summary>The card is told of 15 pictures that stay, and of eight in a row
        /// that this one builds on. There is no room for more, so such a picture does
        /// not go to the card.</summary>
        [Theory]
        [InlineData(true, 8)]
        [InlineData(false, 15)]
        public void MorePicturesThanTheCardIsToldOf_AreRefused(bool used, int most)
        {
            var stream = Begun(Before(), beside: 15);
            byte[] AllBefore(int n) => Then(n, Own(Enumerable.Repeat((0u, used), n).ToArray()));
            for (int n = 1; n <= most; n++) Assert.True(Read(stream, AllBefore(n)));
            Assert.Throws<InvalidDataException>(() => Read(stream, AllBefore(most + 1)));
        }

        /// <summary>A sequence's set of pictures to keep has 16 at most, and a
        /// picture has 20 tiles side by side and 22 one below the other. The card's
        /// structure has no room for more.</summary>
        [Theory]
        [InlineData(16, 20, 22, true)]
        [InlineData(17, 1, 1, false)]
        [InlineData(1, 21, 1, false)]
        [InlineData(1, 1, 23, false)]
        public void SetsWithoutRoom_AreRefused(uint kept, uint across, uint down, bool taken)
        {
            var set = new HevcBits().N(1).N(kept, 0);
            for (uint i = 0; i < kept; i++) set.N(0).Marks("1");
            byte[][] units = [Small(set.Marks("0")), Pictures(across: across, down: down), KeySlice()];
            var stream = new HevcStream();
            if (taken) Assert.True(Read(stream, units));
            else Assert.Throws<InvalidDataException>(() => Read(stream, units));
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

        /// <summary>A sequence says how many pictures stay, which are 15 at most, and
        /// what is cut off each one, which leaves something of it. The card's memory
        /// goes by the first and the copy out of its surface by the second, so other
        /// numbers are refused.</summary>
        [Theory]
        [InlineData(15, 0, 0, 0, 0, true)]
        [InlineData(16, 0, 0, 0, 0, false)]
        [InlineData(200, 0, 0, 0, 0, false)]
        [InlineData(4, 159, 160, 91, 92, true)]
        [InlineData(4, 160, 160, 0, 0, false)]
        [InlineData(4, 0, 0, 92, 92, false)]
        [InlineData(4, 32, 0x7FFFFFE0, 0, 0, false)]
        [InlineData(4, 0, 0, 32, 0x7FFFFFE0, false)]
        public void TheNumbersOfASequence_StayInTheirRange(uint beside, uint left, uint right, uint top, uint bottom, bool taken)
        {
            byte[][] units = [Small(Before(), beside, left, right, top, bottom), Pictures(), KeySlice()];
            var stream = new HevcStream();
            if (!taken)
            {
                Assert.Throws<InvalidDataException>(() => Read(stream, units));
                return;
            }
            Assert.True(Read(stream, units));
            Assert.Equal((int)beside + 2, stream.Surfaces);
            Assert.Equal((2 * (int)left, 2 * (int)top, 640 - 2 * (int)(left + right), 368 - 2 * (int)(top + bottom)), stream.Sequence.Shown);
        }

        /// <param name="format">How many colors there are. 1 is one for two pixels
        /// each way.</param>
        /// <param name="light">So many bits the brightness has over 8, and the
        /// colors have the other number.</param>
        private static byte[] Deep(uint light, uint color, uint format = 1, HevcBits tools = null, string ending = "0 0")
            => new HevcBits().Marks("0000 000 1").Add(Profile()).N(0, format, 640, 368).Marks("0").N(light, color, 0).Marks("1").N(1, 0, 0)
                .Add(tools ?? UsualTools()).Marks(ending).Unit(SequenceSet);

        /// <summary>Other bits for the brightness than for the colors, 12 bits, or
        /// more colors: the card's decoder is opened for the main profile and for
        /// the one with 10 bits alone.</summary>
        [Theory]
        [InlineData(1, 2, 0)]
        [InlineData(1, 0, 2)]
        [InlineData(1, 4, 4)]
        [InlineData(2, 0, 0)]
        [InlineData(2, 2, 2)]
        [InlineData(0, 0, 0)]
        public void AnotherProfile_IsRefused(uint format, uint light, uint color)
            => Assert.Throws<NotSupportedException>(() => Read(new HevcStream(), Deep(light, color, format), Pictures(), KeySlice()));

        /// <summary>HDR comes in 10 bits. The card hears of them where the numbers
        /// of both planes have their place, and the blocks without a transform say
        /// their own. The quantizer begins 12 lower there than with 8 bits
        /// (7.4.3.3.1), which still fits in its byte. The stream may go over to 8 bits
        /// and back at each key picture.</summary>
        [Fact]
        public void TenBits_AreToldToTheCard()
        {
            const int LowestQuantizer = -26 - 12;
            var unpacked = new HevcBits().N(0, 3, 0, 3, 1, 1).Marks("0 1 1").Marks("1").U(4, 9).U(4, 9).N(0, 2).Marks("1").N(1).N(1, 0).N(0).Marks("1").Marks("0 1 1");
            byte[] coarse = new HevcBits().N(0, 0).Marks("0 0 000 0 0").N(0, 0).S(LowestQuantizer).Marks("0 0 0").S(0, 0).Marks("0 0 0 0 0 0").Marks("0 0 0 0").N(0).Marks("0 0").Unit(PictureSet);
            var stream = new HevcStream();
            foreach (bool ten in new[] { true, false, true })
            {
                Assert.True(ten ? Read(stream, Deep(2, 2, tools: unpacked), coarse, KeySlice()) : Read(stream, Deep(0, 0), Pictures(), KeySlice()));
                byte[] told = Told(stream);
                Assert.Equal(ten, stream.Ten);
                Assert.Equal(ten ? 1 | 2 << 3 | 2 << 6 : 1, told[4] | told[5] << 8);
                Assert.Equal(ten ? LowestQuantizer : 0, (sbyte)told[18]);
                Assert.Equal(ten ? 9 | 9 << 4 : 0, told[24] >> 4 | (told[25] & 15) << 4);
            }
        }

        /// <summary>The header of an HDR stream says 9, 16 and 9: the colors of
        /// BT.2020, and a curve that stands for light. Ordinary pictures in 10 bits
        /// say what those in 8 do.</summary>
        [Theory]
        [InlineData("00001001 00010000 00001001", true)]
        [InlineData("00000001 00000001 00000001", false)]
        public void TheHeader_SaysThatItIsHdr(string named, bool hdr)
        {
            var stream = new HevcStream();
            Assert.True(Read(stream, Deep(2, 2, ending: $"1 0 0 1 101 0 1 {named} 0 0 0 0 0 0 0 0"), Pictures(), KeySlice()));
            Assert.Equal(hdr ? PictureColors.Bt2020 with { Pq = true } : PictureColors.Bt709, stream.Sequence.Colors);
        }

        /// <summary>A unit of messages: the number of each, how many bytes it has,
        /// and those.</summary>
        private static byte[] Messages(params (int Type, byte[] Bytes)[] messages)
        {
            var bits = new HevcBits();
            void Number(int value)
            {
                for (; value >= 255; value -= 255) bits.U(8, 255);
                bits.U(8, (uint)value);
            }
            foreach (var (type, bytes) in messages)
            {
                Number(type);
                Number(bytes.Length);
                foreach (byte b in bytes) bits.U(8, b);
            }
            return bits.Unit(39);
        }

        /// <summary>Numbers of two bytes each, the higher one first.</summary>
        private static byte[] Pairs(params int[] numbers) => numbers.SelectMany(n => new[] { (byte)(n >> 8), (byte)n }).ToArray();

        /// <summary>An HDR stream names the display it was made on, green ahead of
        /// blue and red, and how bright its pictures get. Windows takes the same
        /// numbers in another order, and the brightest light in nits. A 0 in them is
        /// followed by another one, where the stream has a 3 that does not count. The
        /// messages may stand in one unit or in two, among others, of which one is
        /// longer than what is read.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TheLight_IsReadInWindowsOrder(bool together)
        {
            (int, byte[]) display = (137, Pairs(8500, 39850, 6550, 2300, 35400, 14600, 15635, 16450, 10_000_000 >> 16, 10_000_000 & 0xFFFF, 0, 1)), content = (144, Pairs(1000, 400)),
                other = (5, Enumerable.Repeat((byte)0, 20).ToArray()), longer = (4, Enumerable.Repeat((byte)0xB5, 300).ToArray());
            var stream = new HevcStream();
            byte[][] messages = together ? [Messages(other, display, content, longer)] : [Messages(longer), Messages(content), Messages(display)];
            Assert.True(Read(stream, [Deep(2, 2), Pictures(), .. messages, KeySlice()]));
            var light = stream.Light;
            var expected = new PictureLight
            {
                RedX = 35400, RedY = 14600, GreenX = 8500, GreenY = 39850, BlueX = 6550, BlueY = 2300, WhiteX = 15635, WhiteY = 16450,
                Brightest = 1000, Darkest = 1, MostInPixel = 1000, MostInPicture = 400,
            };
            Assert.Equal(expected, light);
            // The places that Windows' dxgi1_5.h gives the fields of DXGI_HDR_METADATA_HDR10.
            byte[] windows = MemoryMarshal.AsBytes(new ReadOnlySpan<PictureLight>(in light)).ToArray();
            Assert.Equal(28, windows.Length);
            Assert.Equal([35400, 14600, 8500, 39850, 6550, 2300, 15635, 16450], Enumerable.Range(0, 8).Select(i => (int)BinaryPrimitives.ReadUInt16LittleEndian(windows.AsSpan(2 * i))));
            Assert.Equal((1000u, 1u), (BinaryPrimitives.ReadUInt32LittleEndian(windows.AsSpan(16)), BinaryPrimitives.ReadUInt32LittleEndian(windows.AsSpan(20))));
            Assert.Equal((1000, 400), (BinaryPrimitives.ReadUInt16LittleEndian(windows.AsSpan(24)), BinaryPrimitives.ReadUInt16LittleEndian(windows.AsSpan(26))));

            // It goes for the pictures that follow, and not past the next key picture.
            Assert.True(Read(stream, Then(1, new HevcBits().Marks("1"))));
            Assert.Equal(expected, stream.Light);
            Assert.True(Read(stream, KeySlice()));
            Assert.Equal(default, stream.Light);
        }

        /// <summary>A message that ends too soon says nothing, and the picture is
        /// decoded all the same. How bright the pictures get then is taken from what
        /// is there.</summary>
        [Fact]
        public void ABrokenMessage_HarmsNothing()
        {
            byte[] whole = Messages((137, Pairs(8500, 39850, 6550, 2300, 35400, 14600, 15635, 16450, 600 * 10000 >> 16, 600 * 10000 & 0xFFFF, 0, 50)));
            for (int length = 3; length < whole.Length - 1; length++)
            {
                var stream = new HevcStream();
                Assert.True(Read(stream, Deep(2, 2), Pictures(), whole[..length], KeySlice()));
                Assert.Equal((default(PictureLight), 1000f), (stream.Light, stream.Light.Peak));
            }
            var light = new PictureLight();
            light.Read(Messages((144, Pairs(450, 0))));
            Assert.Equal((450, false), (light.Peak, light.HasDisplay));
            light = default;
            light.Read(whole);
            Assert.Equal((600, true), (light.Peak, light.HasDisplay));
            light.Read(Messages((144, Pairs(450, 0))));
            Assert.Equal(450, light.Peak);
        }

        /// <summary>All slices of a picture go to the card, however many there
        /// are. What belongs to another layer, whose number has a bit in the first
        /// byte, and what is no slice stays behind. A set may come again with other
        /// numbers.</summary>
        [Fact]
        public void EverySlice_GoesToTheCard()
        {
            byte[] Follows(int number) => new HevcBits().Marks("0").U(32, 0xA5A5A5A0 + (uint)number).Unit(Key);
            byte[] Other(int layer) => new HevcBits().Marks("1 0").N(0, 2).Unit(Key, layer: layer);
            byte[][] units = [Small(Before()), Pictures(), [39 << 1, 1, 5, 1, 0xFF, 0x80], KeySlice(), Follows(1), Other(1), Other(32), Follows(2), [40 << 1, 1, 0x80]];
            byte[] picture = Join(units);
            var stream = new HevcStream();
            Assert.True(stream.Read(picture));
            Assert.Equal([units[3], units[4], units[7]], stream.Slices.Select(s => picture[s.Start..(s.Start + s.Length)]));
            Assert.Equal((640, 368), (stream.Sequence.Width, stream.Sequence.Height));

            Assert.True(Read(stream, Sequence("", [(1, 0)], UsualTools(), "0 0"), KeySlice()));
            Assert.Equal((1920, 1088, (0, 0, 1920, 1080), 3), (stream.Sequence.Width, stream.Sequence.Height, stream.Sequence.Shown, stream.Surfaces));
            Assert.Single(stream.Slices);
        }

        // ─────────────────────────────────────────────
        //  The card's decoder
        // ─────────────────────────────────────────────

        /// <summary>A graphics card that decodes what the test says. Its device has
        /// a video device, and that one answers what is asked ahead of a
        /// decoder.</summary>
        private sealed class DecodingCard : IDisposable
        {
            private delegate int Query(nint self, in Guid iid, out nint found);
            private delegate int ProfileAt(nint self, uint index, out Guid profile);
            private delegate int Knows(nint self, in Guid profile, uint format, out int knows);
            private delegate int CountWays(nint self, in DecoderDesc desc, out uint count);
            private delegate int WayAt(nint self, in DecoderDesc desc, uint index, nint way);
            private delegate int MakeDecoder(nint self, in DecoderDesc desc, nint way, out nint made);
            private delegate int BeginFrame(nint self, nint decoder, nint view, uint length, nint key);

            private static readonly Guid s_main = new("5b11d51b-2f4c-4452-bcc3-09f2a1160cc0"); // DXVA_ModeHEVC_VLD_Main
            private static readonly Guid s_main10 = new("107af0e0-ef1a-4d19-aba8-67a163073d13"); // DXVA_ModeHEVC_VLD_Main10
            private static readonly Guid s_videoContext = new("61F21C45-3C0E-4a74-9CEA-67100D9AD5E4"); // IID_ID3D11VideoContext
            private readonly RemotePlayViewerTests.MadeUpCom _device = new(), _video = new(), _context = new(), _videoContext = new();
            private readonly StreamGpu _gpu = (StreamGpu)RuntimeHelpers.GetUninitializedObject(typeof(StreamGpu));

            /// <summary>What it says to its profile for HEVC and to NV12.</summary>
            public bool Hevc = true, Nv12 = true;
            /// <summary>The same in 10 bits.</summary>
            public bool Hevc10, P010 = true;
            /// <summary>The largest picture, by its width and its height, and the
            /// largest one in 10 bits.</summary>
            public (int Width, int Height) Takes = (8192, 8192), Takes10 = (8192, 8192);
            /// <summary>The ways to decode (D3D11_VIDEO_DECODER_CONFIG).</summary>
            public byte[][] Ways = [new byte[HevcDecoder.ConfigSize]];
            /// <summary>How often it was asked for its video device.</summary>
            public int Asked;
            /// <summary>How many hold that one. The test itself is one.</summary>
            public int Held => _video.Held;
            /// <summary>How many hold its context for video.</summary>
            public int HeldContext => _videoContext.Held;
            public nint Video => _video.At;
            /// <summary>How often a decoder was made.</summary>
            public int Made;
            /// <summary>The views on which a picture was begun, all of which it
            /// refuses.</summary>
            public readonly List<nint> Begun = new();

            public DecodingCard()
            {
                _device.Has(0, (Query)((nint _, in Guid iid, out nint found) =>
                {
                    Asked++;
                    bool video = iid == HevcDecoder.IID_ID3D11VideoDevice;
                    found = video ? _video.At : 0;
                    if (video) _video.Held++;
                    return video ? 0 : unchecked((int)0x80004002);
                }));
                _video.Has(11, (RemotePlayViewerTests.MadeUpCom.Counts)(_ => 3));
                _video.Has(12, (ProfileAt)((nint _, uint index, out Guid profile) =>
                {
                    profile = index == 1 && Hevc ? s_main : index == 2 && Hevc10 ? s_main10 : new Guid((int)index + 1, 0, 0, new byte[8]);
                    return 0;
                }));
                _video.Has(13, (Knows)((nint _, in Guid profile, uint format, out int knows) =>
                {
                    knows = Nv12 && profile == s_main && format == 103 || P010 && profile == s_main10 && format == 104 ? 1 : 0; // DXGI_FORMAT_NV12 and DXGI_FORMAT_P010
                    return 0;
                }));
                _video.Has(14, (CountWays)((nint _, in DecoderDesc desc, out uint count) =>
                {
                    var (width, height) = desc.Profile == s_main && desc.Format == 103 ? Takes : desc.Profile == s_main10 && desc.Format == 104 ? Takes10 : default;
                    count = desc.Width <= width && desc.Height <= height ? (uint)Ways.Length : 0;
                    return 0;
                }));
                _video.Has(15, (WayAt)((nint _, in DecoderDesc _, uint index, nint way) =>
                {
                    Marshal.Copy(Ways[index], 0, way, HevcDecoder.ConfigSize);
                    return 0;
                }));
                _video.Has(3, (MakeDecoder)((nint _, in DecoderDesc _, nint _, out nint made) =>
                {
                    Made++;
                    made = 0;
                    return unchecked((int)0x80004005);
                }));
                _context.Has(0, (Query)((nint _, in Guid iid, out nint found) =>
                {
                    bool video = iid == s_videoContext;
                    found = video ? _videoContext.At : 0;
                    if (video) _videoContext.Held++;
                    return video ? 0 : unchecked((int)0x80004002);
                }));
                _videoContext.Has(9, (BeginFrame)((_, _, view, _, _) =>
                {
                    Begun.Add(view);
                    return unchecked((int)0x80004005);
                }));
            }

            /// <summary>Its device.</summary>
            public StreamGpu Gpu(uint maker, uint model, string driver)
            {
                foreach (var (name, com) in new[] { ("_device", _device), ("_context", _context) })
                    typeof(StreamGpu).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(_gpu, com.At);
                RemotePlayPictureTests.Make(_gpu, (maker, model, Version.Parse(driver)));
                return _gpu;
            }

            public void Dispose()
            {
                foreach (var com in new[] { _device, _video, _context, _videoContext }) com.Dispose();
            }
        }

        /// <summary>The other PC hears of the largest picture that the card decodes.
        /// Its display may stand upright, so it also hears when the card does not
        /// take that size turned.</summary>
        [Theory]
        [InlineData(8192, 8192, 8192, 8192, false)]
        [InlineData(8192, 4352, 8192, 4352, true)]
        [InlineData(4096, 4096, 4096, 4096, false)]
        [InlineData(4096, 2304, 4096, 2304, true)]
        [InlineData(4096, 1080, 0, 0, false)]
        public void TheLargestPicture_ComesWithWhetherItMayBeTurned(int width, int height, int most, int lines, bool asIs)
        {
            using var card = new DecodingCard { Takes = (width, height) };
            Assert.Equal(most > 0 ? new LinkCodec(PictureCodec.Hevc, most, lines) { AsIs = asIs } : default, HevcDecoder.Most(card.Gpu(Nvidia, 0x2C59, "32.0.15.6636")));
            Assert.Equal(1, card.Held);
        }

        /// <summary>HDR is possible when the card decodes 10 bits at the size that the
        /// other PC hears of, and turned too where it may turn that. The card has a
        /// profile and a format of its own for them.</summary>
        [Theory]
        [InlineData(8192, 8192, 8192, 8192, true, true, true)]
        [InlineData(8192, 8192, 8192, 8192, true, false, false)]
        [InlineData(8192, 8192, 8192, 8192, false, true, false)]
        [InlineData(8192, 8192, 4096, 4096, true, true, false)]
        [InlineData(4096, 4096, 4096, 2304, true, true, false)]
        [InlineData(4096, 2304, 4096, 2304, true, true, true)]
        [InlineData(4096, 2304, 8192, 8192, true, true, true)]
        public void TenBits_AreTakenAtTheSizeThatIsSaid(int width, int height, int width10, int height10, bool profile, bool format, bool hdr)
        {
            using var card = new DecodingCard { Takes = (width, height), Takes10 = (width10, height10), Hevc10 = profile, P010 = format };
            var most = HevcDecoder.Most(card.Gpu(Nvidia, 0x2C59, "32.0.15.6636"));
            Assert.Equal((width, height, hdr), (most.Width, most.Height, most.Hdr));
            Assert.Equal(1, card.Held);
        }

        /// <summary>An older card says that it decodes 10 bits, and its shaders do it,
        /// which takes too long. HDR is not asked for there, and ordinary pictures are
        /// as before.</summary>
        [Theory]
        [InlineData(Intel, 0x1912, false)] // HD Graphics 530
        [InlineData(Intel, 0x5912, true)]  // HD Graphics 630
        [InlineData(Nvidia, 0x13C0, false)] // GTX 980
        [InlineData(Nvidia, 0x1401, true)]  // GTX 960
        [InlineData(Amd, 0x1900, true)]
        public void TenBitsFromShaders_AreNotSaid(uint maker, uint model, bool hdr)
        {
            using var card = new DecodingCard { Hevc10 = true };
            var most = HevcDecoder.Most(card.Gpu(maker, model, "32.0.15.6636"));
            Assert.Equal((8192, 8192, hdr), (most.Width, most.Height, most.Hdr));
        }

        /// <summary>A card without HEVC, or without it in the one format that is
        /// used here, takes none. One whose driver crashes at it is not even
        /// asked.</summary>
        [Theory]
        [InlineData(false, true, "32.0.15.6636", 1)]
        [InlineData(true, false, "32.0.15.6636", 1)]
        [InlineData(true, true, "26.21.14.4614", 0)]
        public void ACardWithoutHevc_TakesNone(bool hevc, bool nv12, string driver, int asked)
        {
            using var card = new DecodingCard { Hevc = hevc, Nv12 = nv12 };
            Assert.Equal(default, HevcDecoder.Most(card.Gpu(Nvidia, 0x1C03, driver)));
            Assert.Equal((asked, 1), (card.Asked, card.Held));
        }

        /// <summary>One of the card's ways to decode.</summary>
        /// <param name="plain">It does not decrypt.</param>
        /// <param name="slices">How it takes the slices. 1 is as they
        /// are.</param>
        private static byte[] Way(bool plain, uint slices, ushort surfaces = 0, ushort special = 0, byte mark = 0)
        {
            const int Slices = 48, Mark = 52, Surfaces = 96, Special = 98;
            var way = new byte[HevcDecoder.ConfigSize];
            (plain ? new Guid("1b81bed0-a0c7-11d3-b984-00c04f2e73c5") : new Guid(1, 2, 3, new byte[8])).TryWriteBytes(way); // DXVA_NoEncrypt, or any other one
            BinaryPrimitives.WriteUInt32LittleEndian(way.AsSpan(Slices), slices);
            BinaryPrimitives.WriteUInt16LittleEndian(way.AsSpan(Surfaces), surfaces);
            BinaryPrimitives.WriteUInt16LittleEndian(way.AsSpan(Special), special);
            way[Mark] = mark;
            return way;
        }

        /// <summary>The slices go to the card as they are in the stream, so only a
        /// way that takes them so fits. Of those the first one that does not decrypt
        /// is taken, and otherwise the first.</summary>
        /// <param name="ways">Two marks for each: whether it does not decrypt, and
        /// how it takes the slices.</param>
        /// <param name="chosen">The place of the one that is taken, or
        /// -1.</param>
        [Theory]
        [InlineData("01 11 11", 1)]
        [InlineData("12 01", 1)]
        [InlineData("01 01", 0)]
        [InlineData("12 02", -1)]
        [InlineData("", -1)]
        public void TheWayToDecode_TakesTheSlicesAsTheyAre(string ways, int chosen)
        {
            using var card = new DecodingCard();
            card.Ways = ways.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select((way, i) => Way(way[0] == '1', (uint)(way[1] - '0'), mark: (byte)i)).ToArray();
            byte[] expected = chosen < 0 ? null : card.Ways[chosen];
            Assert.Equal(expected, HevcDecoder.Choose(card.Video, 1920, 1088));
        }

        /// <summary>The decoder has as many surfaces as the stream needs, and more
        /// where the driver wants them. Each one is a texture of its own where the
        /// driver says so, and for the drivers that show wrong blocks
        /// otherwise.</summary>
        [Theory]
        [InlineData(0, 0, "32.0.101.6078", 6, false)]
        [InlineData(20, 0, "32.0.101.6078", 20, false)]
        [InlineData(4, 0x4000, "32.0.101.6078", 6, true)]
        [InlineData(4, 0xBFFF, "32.0.101.6078", 6, false)]
        [InlineData(0, 0, "32.0.101.6079", 6, true)]
        public void TheSurfaces_AreAsManyAsStreamAndDriverNeed(ushort least, ushort special, string driver, int count, bool own)
            => Assert.Equal((count, own), HevcDecoder.RoomFor(Way(true, 1, least, special), 6, (Intel, 0x7D55, Version.Parse(driver))));

        /// <summary>In the card's buffer each slice stands behind a start code. The
        /// card is told where that begins and how long both are. The bytes end on a
        /// multiple of 128, or where the buffer does, and what fills them up counts
        /// as the last slice's.</summary>
        [Theory]
        [InlineData(1000, 384)]
        [InlineData(350, 350)]
        public void TheSlices_LieBehindStartCodes(int size, int all)
        {
            byte[] one = Enumerable.Repeat((byte)7, 100).ToArray(), two = Enumerable.Repeat((byte)9, 200).ToArray(), room = Enumerable.Repeat((byte)0xEE, size).ToArray();
            byte[] picture = [1, 2, 3, .. one, 4, 5, .. two, 6], expected = [0, 0, 1, .. one, 0, 0, 1, .. two, .. new byte[all - 306], .. Enumerable.Repeat((byte)0xEE, size - all)];
            var places = new HevcDecoder.Slice[2];
            Assert.Equal(all, HevcDecoder.Lay(picture, [(3, 100), (105, 200)], room, places));
            Assert.Equal([(0, 103, 0), (103, all - 103, 0)], places.Select(place => (place.At, place.Bytes, (int)place.Cut)));
            Assert.Equal(expected, room);
        }

        /// <summary>A decoder that gets this in place of the card's own when it opens
        /// one.</summary>
        private static HevcDecoder Decoder(DecodingCard card, Action<HevcDecoder, (int Width, int Height, int Surfaces, bool Ten)> open)
        {
            var decoder = (HevcDecoder)RuntimeHelpers.GetUninitializedObject(typeof(HevcDecoder));
            Action<int, int, int, bool> opens = (width, height, surfaces, ten) => open(decoder, (width, height, surfaces, ten));
            typeof(HevcDecoder).GetConstructors().Single().Invoke(decoder, new object[] { card.Gpu(Nvidia, 0x2C59, "32.0.15.6636"), opens });
            return decoder;
        }

        /// <summary>What opening makes, for 1920 by 1088 unless something else is said:
        /// the card's decoder, a texture, and a view of it for each
        /// surface.</summary>
        private static void Give(HevcDecoder decoder, RemotePlayViewerTests.MadeUpCom[] made, int width = 1920, int height = 1088, bool ten = false)
        {
            foreach (var (name, value) in new (string, object)[] { ("_decoder", made[0].At), ("_textures", new[] { made[1].At }), ("_views", made[2..].Select(com => com.At).ToArray()), ("_size", (width, height, ten)) })
                typeof(HevcDecoder).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(decoder, value);
        }

        private static RemotePlayViewerTests.MadeUpCom[] MadeUp(int count) => Enumerable.Range(0, count).Select(_ => new RemotePlayViewerTests.MadeUpCom()).ToArray();

        /// <summary>The first decoder of a device takes its driver some time. It is open
        /// before the first picture is there, and a stream as the encoders here make it
        /// goes on with that one. Another size opens another. The log names the decoder
        /// once, with the first picture, because one that was only opened ahead has
        /// decoded nothing.</summary>
        [Fact]
        public void TheFirstPicture_FindsTheDecoderOpen()
        {
            const string Named = "HEVC on the graphics card, 1920x1088, 7 surfaces"; // no other test has seven
            using var card = new DecodingCard();
            using var picture = new WatchPicture();
            var made = MadeUp(2 + 7);
            var opened = new List<(int, int, int, bool)>();
            var decoder = Decoder(card, (decoder, what) =>
            {
                opened.Add(what);
                if (opened.Count > 1) throw new NotSupportedException("none");
                Give(decoder, made);
            });
            Assert.Equal([(1920, 1088, 3, false)], opened);
            Assert.DoesNotContain(Named, SdlDiagLog.Snapshot());
            for (int n = 0; n < 2; n++) Assert.Throws<InvalidOperationException>(() => decoder.Decode(First, picture)); // this card begins no picture
            Assert.Equal((1, 2, made[3].At), (opened.Count, card.Begun.Count, card.Begun[0]));
            Assert.Equal(2, SdlDiagLog.Snapshot().Split(Named).Length);

            Assert.Throws<NotSupportedException>(() => decoder.Decode(Join(Small(Before(), beside: 1), Pictures(), KeySlice()), picture));
            Assert.Equal([(1920, 1088, 3, false), (640, 368, 3, false)], opened);
            decoder.Dispose();
            foreach (var com in made) com.Dispose();
        }

        /// <summary>The other PC's display goes into HDR, and its next key picture has
        /// 10 bits at the same size, or 8 again when it leaves HDR. The card has
        /// another decoder for each, and the pictures in between go on with the one
        /// that is open.</summary>
        [Fact]
        public void OtherBits_OpenAnotherDecoder()
        {
            using var card = new DecodingCard();
            using var picture = new WatchPicture();
            var made = MadeUp(2 + 3);
            var opened = new List<(int, int, int, bool)>();
            var decoder = Decoder(card, (decoder, what) =>
            {
                opened.Add(what);
                Give(decoder, made, what.Width, what.Height, what.Ten);
            });
            byte[] Key(uint deeper) => Join(Deep(deeper, deeper), Pictures(), KeySlice());
            byte[] next = Join(new HevcBits().Marks("1").N(0, 1).U(4, 1).Marks("1").U(32, 0xA5A5A5A5).Unit(Next));
            foreach (var bytes in new[] { Key(0), next, Key(2), next, Key(2), Key(0) }) Assert.Throws<InvalidOperationException>(() => decoder.Decode(bytes, picture)); // this card begins no picture
            Assert.Equal([(1920, 1088, 3, false), (640, 368, 3, false), (640, 368, 3, true), (640, 368, 3, false)], opened);
            Assert.Equal(6, card.Begun.Count);
            foreach (var com in made) com.Held = 1000; // opening gave the same ones again and again
            decoder.Dispose();
            foreach (var com in made) com.Dispose();
        }

        /// <summary>The other PC may send H.264. Then the decoder goes without a picture,
        /// and with all that was opened for it. A card that cannot open it ahead goes
        /// without. What was made until then goes at once, and the first picture asks
        /// again.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void WhatWasOpenedAhead_IsLetGo(bool opens)
        {
            using var card = new DecodingCard();
            using var picture = new WatchPicture();
            var made = MadeUp(2 + 3);
            int asked = 0;
            var decoder = Decoder(card, (decoder, _) =>
            {
                if (++asked > 1) throw new NotSupportedException("none");
                Give(decoder, made);
                if (!opens) throw new InvalidOperationException("CreateTexture2D 0x8007000E");
            });
            Assert.All(made, com => Assert.Equal(opens ? 1 : 0, com.Held));
            if (!opens) Assert.Throws<NotSupportedException>(() => decoder.Decode(First, picture));
            Assert.Equal(opens ? 1 : 2, asked);
            decoder.Dispose();
            Assert.All(made, com => Assert.Equal(0, com.Held));
            Assert.Equal((1, 1), (card.Held, card.HeldContext));
            foreach (var com in made) com.Dispose();
        }

        /// <summary>No test opens a graphics card's decoder, and none is needed until a
        /// picture comes.</summary>
        [Fact]
        public void InATest_NothingIsOpenedAhead()
        {
            using var card = new DecodingCard();
            using (new HevcDecoder(card.Gpu(Nvidia, 0x2C59, "32.0.15.6636"))) Assert.Equal((0, 2, 2), (card.Made, card.Held, card.HeldContext));
            Assert.Equal((1, 1), (card.Held, card.HeldContext));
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
        [InlineData(Amd, 0x98E4u, "23.20.0.0", false)]
        [InlineData(Amd, 0x98E4u, "24.20.0.0", true)]
        [InlineData(Amd, 0x98E4u, "27.20.1034.6", true)]
        [InlineData(Amd, 0x98E4u, "31.0.12027.9001", false)]
        [InlineData(Amd, 0x73BFu, "27.20.1034.6", false)]
        [InlineData(Intel, 0x1912u, "20.19.15.4283", false)]
        [InlineData(Intel, 0x1912u, "20.19.15.4284", true)]
        [InlineData(Intel, 0x1912u, "20.19.15.4531", true)]
        [InlineData(Intel, 0x1912u, "20.19.15.5172", true)]
        [InlineData(Intel, 0x1912u, "20.19.15.5173", false)]
        [InlineData(Intel, 0x1912u, "27.20.100.8439", false)]
        [InlineData(Intel, 0x8A56u, "25.20.100.6000", false)]
        [InlineData(Intel, 0x8A56u, "26.20.100.7463", true)]
        [InlineData(Intel, 0x8A56u, "27.20.100.9466", true)]
        [InlineData(Intel, 0x8A56u, "30.0.100.9864", false)]
        [InlineData(Intel, 0x9A49u, "27.20.100.8439", true)]
        [InlineData(Intel, 0x9A78u, "27.20.100.8439", true)]
        [InlineData(Intel, 0x9A49u, "27.20.100.8440", false)]
        public void ADriverThatCrashes_DecodesNoHevc(uint maker, uint model, string driver, bool fails)
            => Assert.Equal(fails, HevcDecoder.Fails((maker, model, Version.Parse(driver))));

        /// <summary>The log says why a picture is not in HEVC. A newer driver may
        /// bring it back, and another card may have it.</summary>
        [Theory]
        [InlineData("32.0.15.6636", 8192, 4352, false, "the graphics card takes HEVC up to 8192x4352")]
        [InlineData("32.0.15.6636", 8192, 8192, true, "the graphics card takes HEVC up to 8192x8192, also in 10 bits")]
        [InlineData("32.0.15.6636", 0, 0, false, "the graphics card takes no HEVC")]
        [InlineData("26.21.14.4614", 0, 0, false, "the graphics card's driver 26.21.14.4614 crashes at HEVC, so it gets none")]
        public void TheLog_SaysWhyThereIsNoHevc(string driver, int width, int height, bool ten, string says)
            => Assert.Equal(says, HevcDecoder.Takes((Nvidia, 0x1C03, Version.Parse(driver)), new LinkCodec(PictureCodec.Hevc, width, height) { Hdr = ten }));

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
