namespace PadForge.Services.RemotePlay.Picture
{
    /// <summary>The bits of a parameter set, or of the head of a slice. They are
    /// read from the start and written at the end. In the bytes a 3 stands after
    /// two zeros, so that no start code comes up by chance (H.264 7.4.1.1,
    /// H.265 7.3.1.1). Here it is left out.</summary>
    internal sealed class SetBits
    {
        private readonly List<bool> _bits = new();

        public SetBits(ReadOnlySpan<byte> set)
        {
            int zeros = 0;
            foreach (byte b in set)
            {
                if (zeros >= 2 && b == 3) { zeros = 0; continue; }
                zeros = b == 0 ? zeros + 1 : 0;
                Put(b, 8);
            }
        }

        /// <summary>How many have been taken.</summary>
        public int At { get; private set; }

        /// <summary>The next ones as a number. Of more than 32 it is the last
        /// 32.</summary>
        public uint Take(int count)
        {
            uint value = 0;
            for (; count > 0; count--) value = value << 1 | (_bits[At++] ? 1u : 0);
            return value;
        }

        /// <summary>Exp-Golomb (9.1 in H.264, 9.2 in H.265): as many zeros as
        /// bits follow the first one.</summary>
        public uint Number()
        {
            int zeros = 0;
            while (Take(1) == 0) zeros++;
            return (1u << zeros) - 1 + Take(zeros);
        }

        /// <summary>The same with a sign: 1, -1, 2, -2 and so on.</summary>
        public int Signed()
        {
            uint number = Number();
            return (int)((number & 1) != 0 ? (number + 1) / 2 : 0 - number / 2);
        }

        /// <summary>Nothing after the last bit that was taken stays.</summary>
        public void Cut() => _bits.RemoveRange(At, _bits.Count - At);

        /// <summary>The mark at the end of the set goes, since
        /// <see cref="ToSet"/> puts one there.</summary>
        public void Reopen()
        {
            int end = _bits.LastIndexOf(true);
            _bits.RemoveRange(end, _bits.Count - end);
        }

        /// <summary>Puts a 0 where a <see cref="Number"/> was.</summary>
        public void Clear(int at, int count)
        {
            _bits.RemoveRange(at, count);
            _bits.Insert(at, true);
        }

        public void Put(uint value, int count)
        {
            while (--count >= 0) _bits.Add((value >> count & 1) != 0);
        }

        public void PutNumber(uint value)
        {
            int zeros = System.Numerics.BitOperations.Log2(value + 1);
            Put(value + 1, 2 * zeros + 1);
        }

        /// <summary>That a sequence parameter set has a last part, and what that
        /// part begins with, which is the same in H.264 (E.1.1) and in H.265
        /// (E.2.1): the colors <see cref="PictureWork"/> makes.</summary>
        /// <param name="hdr">Those of <see cref="PictureWork.ToP010"/>: BT.2020
        /// with the curve of SMPTE ST 2084.</param>
        public void PutColors(bool hdr = false)
        {
            const uint Unnamed = 5, Bt709 = 1, Bt2020 = 9, Pq = 16;
            Put(1, 1);
            Put(0, 2); // no shape of the pixels, no overscan
            Put(1, 1);
            Put(Unnamed, 3);
            Put(0, 1); // 16 to 235, or 64 to 940 in 10 bits
            Put(1, 1);
            Put(hdr ? Bt2020 << 16 | Pq << 8 | Bt2020 : Bt709 << 16 | Bt709 << 8 | Bt709, 24);
        }

        public byte[] ToSet()
        {
            Put(1, 1);
            while (_bits.Count % 8 != 0) _bits.Add(false);
            var set = new List<byte>();
            int zeros = 0;
            for (At = 0; At < _bits.Count;)
            {
                byte b = (byte)Take(8);
                if (zeros >= 2 && b <= 3) { set.Add(3); zeros = 0; }
                zeros = b == 0 ? zeros + 1 : 0;
                set.Add(b);
            }
            return set.ToArray();
        }
    }
}
