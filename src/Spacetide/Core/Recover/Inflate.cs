using System;
using System.IO;

namespace Spacetide.Core.Recover
{
    /// <summary>
    /// Unpacks "deflate" data - what ZIP, PNG and GZIP are packed with - a byte at a time from wherever the caller
    /// has them, and knows afterwards exactly how many bytes were the packed data's own and how far it got before
    /// the data stopped making sense.  .NET's own unpacker says neither.  That is what tells where an entry of an
    /// archive ends when its list of contents is gone, and how many rows of a picture are still there.
    /// Slower than .NET's: used only for putting a damaged file together again.
    /// </summary>
    sealed class Inflate
    {
        sealed class Code
        {
            public readonly short[] Count = new short[16];
            public readonly short[] Symbol;
            public Code(int symbols) { Symbol = new short[symbols]; }
        }

        sealed class Bad : Exception { }

        static readonly short[] LenBase = { 3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258 };
        static readonly short[] LenExtra = { 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0 };
        static readonly short[] DistBase = { 1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577 };
        static readonly short[] DistExtra = { 0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13 };
        static readonly byte[] Order = { 16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15 };
        static readonly Code FixedLen = new Code(288), FixedDist = new Code(30);

        static Inflate()
        {
            var l = new byte[288];
            for (int i = 0; i < 288; i++) l[i] = (byte)(i < 144 ? 8 : i < 256 ? 9 : i < 280 ? 7 : 8);
            Build(FixedLen, l, 0, 288);
            for (int i = 0; i < 30; i++) l[i] = 5;
            Build(FixedDist, l, 0, 30);
        }

        readonly Func<int> _next;                       // the next packed byte, or -1 when there is no more
        readonly Action<byte[], int, int> _out;         // what was unpacked, a piece at a time
        readonly byte[] _win = new byte[32768];         // the last 32 KB unpacked: packed data points back into them
        int _bits, _count;                              // bits taken from the source and not used yet
        bool _stopped;

        /// <summary>Bytes taken from the source, and bytes unpacked.</summary>
        public long Used, Written;

        Inflate(Func<int> next, Action<byte[], int, int> output) { _next = next; _out = output; }

        /// <summary>
        /// Unpacks from <paramref name="next"/> until the packed data says it is over.  True: it ended as it must;
        /// false: it stopped making sense or ran out before that.  Either way <paramref name="output"/> has been
        /// given everything that was unpacked up to there.
        /// </summary>
        public static bool Run(Func<int> next, Action<byte[], int, int> output, out long used, out long written)
        {
            var z = new Inflate(next, output);
            bool whole = false;
            try
            {
                z.Blocks();
                whole = true;
            }
            catch (Bad) { }
            catch (EndOfStreamException) { }
            int rest = (int)(z.Written & 32767);
            if (rest > 0 && !z._stopped) output(z._win, 0, rest);
            used = z.Used;
            written = z.Written;
            return whole;
        }

        int Bits(int need)
        {
            int v = _bits;
            while (_count < need)
            {
                int b = _next();
                if (b < 0) throw new EndOfStreamException();
                Used++;
                v |= b << _count;
                _count += 8;
            }
            _bits = v >> need;
            _count -= need;
            return v & ((1 << need) - 1);
        }

        /// <summary>The table of a code given as the length of each symbol's code.  0: every code is used; above: some
        /// are not (allowed only for a code of one symbol); below: more codes than there can be.</summary>
        static int Build(Code h, byte[] length, int at, int n)
        {
            Array.Clear(h.Count, 0, 16);
            for (int i = 0; i < n; i++) h.Count[length[at + i]]++;
            if (h.Count[0] == n) return 0;
            int left = 1;
            for (int len = 1; len < 16; len++)
            {
                left <<= 1;
                left -= h.Count[len];
                if (left < 0) return left;
            }
            var offs = new short[16];
            for (int len = 1; len < 15; len++) offs[len + 1] = (short)(offs[len] + h.Count[len]);
            for (int i = 0; i < n; i++)
                if (length[at + i] != 0) h.Symbol[offs[length[at + i]]++] = (short)i;
            return left;
        }

        int Decode(Code h)
        {
            int code = 0, first = 0, index = 0;
            for (int len = 1; len <= 15; len++)
            {
                code |= Bits(1);
                int count = h.Count[len];
                if (code - count < first) return h.Symbol[index + (code - first)];
                index += count;
                first += count;
                first <<= 1;
                code <<= 1;
            }
            throw new Bad();
        }

        void Put(byte b)
        {
            _win[Written & 32767] = b;
            if ((++Written & 32767) != 0) return;
            try { _out(_win, 0, 32768); }
            catch { _stopped = true; throw; }
        }

        void Blocks()
        {
            for (bool last = false; !last;)
            {
                last = Bits(1) == 1;
                int type = Bits(2);
                if (type == 0)
                {
                    _bits = _count = 0;         // to the next whole byte
                    int len = Bits(16), not = Bits(16);
                    if (len != (~not & 0xFFFF)) throw new Bad();
                    for (int i = 0; i < len; i++) Put((byte)Bits(8));
                }
                else if (type == 1) Codes(FixedLen, FixedDist);
                else if (type == 2)
                {
                    int nlen = Bits(5) + 257, ndist = Bits(5) + 1, ncode = Bits(4) + 4;
                    if (nlen > 286 || ndist > 30) throw new Bad();
                    var lengths = new byte[320];
                    for (int i = 0; i < ncode; i++) lengths[Order[i]] = (byte)Bits(3);
                    var lenCode = new Code(288);
                    var distCode = new Code(30);
                    if (Build(lenCode, lengths, 0, 19) != 0) throw new Bad();
                    for (int i = 0; i < nlen + ndist;)
                    {
                        int symbol = Decode(lenCode);
                        if (symbol < 16) { lengths[i++] = (byte)symbol; continue; }
                        int value = 0, repeat;
                        if (symbol == 16)
                        {
                            if (i == 0) throw new Bad();
                            value = lengths[i - 1];
                            repeat = 3 + Bits(2);
                        }
                        else repeat = symbol == 17 ? 3 + Bits(3) : 11 + Bits(7);
                        if (i + repeat > nlen + ndist) throw new Bad();
                        while (repeat-- > 0) lengths[i++] = (byte)value;
                    }
                    if (lengths[256] == 0) throw new Bad();     // no way to say "the block ends here"
                    int left = Build(lenCode, lengths, 0, nlen);
                    if (left != 0 && (left < 0 || nlen != lenCode.Count[0] + lenCode.Count[1])) throw new Bad();
                    left = Build(distCode, lengths, nlen, ndist);
                    if (left != 0 && (left < 0 || ndist != distCode.Count[0] + distCode.Count[1])) throw new Bad();
                    Codes(lenCode, distCode);
                }
                else throw new Bad();
            }
        }

        void Codes(Code lenCode, Code distCode)
        {
            while (true)
            {
                int symbol = Decode(lenCode);
                if (symbol < 256) { Put((byte)symbol); continue; }
                if (symbol == 256) return;
                symbol -= 257;
                if (symbol >= 29) throw new Bad();
                int len = LenBase[symbol] + Bits(LenExtra[symbol]);
                symbol = Decode(distCode);
                if (symbol >= 30) throw new Bad();
                long dist = DistBase[symbol] + Bits(DistExtra[symbol]);
                if (dist > Written) throw new Bad();    // points back before the beginning
                while (len-- > 0) Put(_win[(Written - dist) & 32767]);
            }
        }
    }
}
