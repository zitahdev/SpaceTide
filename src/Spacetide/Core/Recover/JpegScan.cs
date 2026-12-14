using System;
using System.IO;
using static Spacetide.Core.Recover.FileChecks;

namespace Spacetide.Core.Recover
{
    /// <summary>
    /// A JPEG picture gone through the way a viewer goes through it, without making the picture: its tables are
    /// read, and its packed data is taken apart block by block.  The data has no check sums, but it is packed so
    /// tightly that anything else in its place stops making sense almost at once - a code that is in no table, a
    /// block with more than its 64 numbers, picture data left over where the picture is full.  (Measured by others
    /// on 100,000 pictures followed by random data: noticed within 4,096 bytes in all but 3 - van der Meer, van
    /// den Bos, Jonker and Dassen, "Problem solved: a reliable, deterministic method for JPEG fragmentation point
    /// detection", 2024.)  Where the camera wrote restart marks, every stretch between two of them stands on its
    /// own, which is what lets a picture with a hole in it keep everything after the hole in its right place.
    /// <para>Only the common kind is gone through this way: one pass, Huffman-packed (what cameras and phones
    /// write).  A progressive picture (several passes, as many web pictures are) is left to the coarser check.</para>
    /// </summary>
    sealed class JpegScan
    {
        sealed class Huff
        {
            public readonly int[] MaxCode = new int[18], MinCode = new int[17], ValPtr = new int[17];
            public byte[] Val;
            public readonly short[] Look = new short[256];      // by the next 8 bits: length << 8 | symbol; 0: longer than 8
            public readonly short[] Look11 = new short[2048];   // the same by the next 11 bits; 0: longer than 11
            public readonly int[] Code = new int[256];
            public readonly byte[] Size = new byte[256];        // per symbol, for writing
        }

        readonly Reader _r;
        readonly Huff[] _dc = new Huff[4], _ac = new Huff[4];
        readonly int[] _id = new int[4], _h = new int[4], _v = new int[4];
        readonly int[] _td = new int[4], _ta = new int[4], _blocks = new int[4];
        readonly int[] _pred = new int[4];
        readonly long[] _ring = new long[16];       // where in the file the last data bytes taken lay
        int _n;                 // parts (colour channels) in the scan at hand
        ulong _buf;             // bits taken from the file and not used yet, the next one on top
        int _cnt;
        long _fetched;

        public int Width, Height, Parts;
        /// <summary>The part that describes the picture (its size, its colours) was met.</summary>
        public bool Frame;
        /// <summary>A picture of the kind this class goes through: one pass, Huffman-packed, with its size given.</summary>
        public bool OnePass;
        /// <summary>The scan at hand holds every part of the picture (so it is the only one).</summary>
        public bool AllParts => _n == Parts;
        /// <summary>Units between two restart marks (0: the picture has none).</summary>
        public int Restart;
        /// <summary>Of the scan at hand: how many units it has (a unit is one block of each part, or a few), and where its packed data begins.</summary>
        public long Units, Data;
        /// <summary>The mark the packed data ran into (0: none yet), and where it is.</summary>
        public int Mark;
        public long MarkAt;
        /// <summary>Blocks gone through in all.</summary>
        public long Blocks;

        public JpegScan(Stream s) { _r = new Reader(s, 2); }

        public long Position => _r.Position;

        // ------------------------------------------------------------------ the parts in front of the picture data

        /// <summary>
        /// Reads on to the next scan (true: its packed data begins at <see cref="Data"/>) or to the end mark (false).
        /// Throws when a part is damaged or the file ends first.
        /// </summary>
        public bool Header()
        {
            var b = new byte[2];
            while (true)
            {
                int m = Mark;
                Mark = 0;
                if (m == 0)
                {
                    if (_r.Next() != 0xFF) throw new Malformed();
                    do m = _r.Next(); while (m == 0xFF);
                }
                if (m == 0xD9) return false;
                if (m == 0x01 || (m >= 0xD0 && m <= 0xD7)) continue;       // marks that stand alone
                if (m == 0x00 || m == 0xD8) throw new Malformed();
                int length = _r.Next() << 8 | _r.Next();
                if (length < 2) throw new Malformed();
                long end = _r.Position + length - 2;
                if (m == 0xC4) Tables(end);
                else if (m == 0xDD && length >= 4) Restart = _r.Next() << 8 | _r.Next();
                else if (m >= 0xC0 && m <= 0xCF && m != 0xC8 && m != 0xCC && length < 8) Frame = true;
                else if (m >= 0xC0 && m <= 0xCF && m != 0xC8 && m != 0xCC)
                {
                    Frame = true;
                    int precision = _r.Next();
                    Height = _r.Next() << 8 | _r.Next();
                    Width = _r.Next() << 8 | _r.Next();
                    Parts = _r.Next();
                    OnePass = (m == 0xC0 || m == 0xC1) && (precision == 8 || precision == 12) && Parts >= 1 && Parts <= 4 && Width > 0 && Height > 0 && length >= 8 + 3 * Parts;
                    for (int i = 0; OnePass && i < Parts; i++)
                    {
                        _id[i] = _r.Next();
                        int hv = _r.Next();
                        _h[i] = hv >> 4;
                        _v[i] = hv & 15;
                        _r.Next();
                        if (_h[i] < 1 || _h[i] > 4 || _v[i] < 1 || _v[i] > 4) OnePass = false;
                    }
                }
                else if (m == 0xDA)
                {
                    _n = _r.Next();
                    bool known = OnePass && _n >= 1 && _n <= Parts && length == 6 + 2 * _n;
                    var part = new int[4];
                    for (int i = 0; known && i < _n; i++)
                    {
                        int id = _r.Next(), t = _r.Next();
                        part[i] = Array.IndexOf(_id, id, 0, Parts);
                        _td[i] = t >> 4;
                        _ta[i] = t & 15;
                        known = part[i] >= 0 && _td[i] < 4 && _ta[i] < 4 && _dc[_td[i]] != null && _ac[_ta[i]] != null;
                    }
                    _r.Seek(end);
                    Data = end;
                    Units = 0;
                    if (known)
                    {
                        int hmax = 1, vmax = 1;
                        for (int i = 0; i < Parts; i++) { hmax = Math.Max(hmax, _h[i]); vmax = Math.Max(vmax, _v[i]); }
                        if (_n > 1)
                        {
                            for (int i = 0; i < _n; i++) _blocks[i] = _h[part[i]] * _v[part[i]];
                            Units = (long)((Width + 8 * hmax - 1) / (8 * hmax)) * ((Height + 8 * vmax - 1) / (8 * vmax));
                        }
                        else
                        {
                            _blocks[0] = 1;
                            long wide = ((long)Width * _h[part[0]] + hmax - 1) / hmax, high = ((long)Height * _v[part[0]] + vmax - 1) / vmax;
                            Units = ((wide + 7) / 8) * ((high + 7) / 8);
                        }
                    }
                    Begin();
                    return true;
                }
                _r.Seek(end);
            }
        }

        void Tables(long end)
        {
            var counts = new int[17];
            while (_r.Position < end)
            {
                int t = _r.Next(), total = 0;
                if ((t >> 4) > 1 || (t & 15) > 3) throw new Malformed();
                for (int l = 1; l <= 16; l++) total += counts[l] = _r.Next();
                if (total > 256) throw new Malformed();
                var h = new Huff { Val = new byte[total] };
                _r.Take(h.Val, 0, total);
                int code = 0, k = 0;
                for (int l = 1; l <= 16; l++)
                {
                    h.MinCode[l] = code;
                    h.ValPtr[l] = k;
                    // more codes of this length than there can be: said before the tables are written, which have no
                    // room for them (a damaged table does this, and a search of a whole drive ended on the first one)
                    if (code + counts[l] > 1 << l) throw new Malformed();
                    for (int i = 0; i < counts[l]; i++, k++, code++)
                    {
                        h.Code[h.Val[k]] = code;
                        h.Size[h.Val[k]] = (byte)l;
                        if (l <= 8)
                            for (int rest = 0; rest < 1 << (8 - l); rest++) h.Look[code << (8 - l) | rest] = (short)(l << 8 | h.Val[k]);
                        if (l <= 11)
                            for (int rest = 0; rest < 1 << (11 - l); rest++) h.Look11[code << (11 - l) | rest] = (short)(l << 8 | h.Val[k]);
                    }
                    if (code > 1 << l) throw new Malformed();       // more codes of this length than there can be
                    h.MaxCode[l] = counts[l] > 0 ? code - 1 : -1;
                    code <<= 1;
                }
                h.MaxCode[17] = int.MaxValue;
                if ((t >> 4) == 0) _dc[t & 15] = h; else _ac[t & 15] = h;
            }
        }

        // ------------------------------------------------------------------ the packed data

        /// <summary>The packed data from <paramref name="at"/> on, as the beginning of a stretch that stands on its
        /// own (the scan, or what follows a restart mark).</summary>
        public void Start(long at)
        {
            _r.Seek(at);
            Begin();
        }

        void Begin()
        {
            _buf = 0;
            _cnt = 0;
            _fetched = 0;
            Mark = 0;
            Array.Clear(_pred, 0, 4);
        }

        /// <summary>The next data byte into the bits at hand; false at a mark or at the end of the file.</summary>
        bool Fetch()
        {
            if (Mark != 0 || _r.Position >= _r.Length) return false;
            long at = _r.Position;
            int b = _r.Next();
            if (b == 0xFF)
            {
                // FF 00 stands for a plain FF; FF and anything else is a mark, and the data ends before it
                int x = _r.Position < _r.Length ? _r.Next() : 0xD9;
                while (x == 0xFF && _r.Position < _r.Length) x = _r.Next();
                if (x != 0)
                {
                    Mark = x;
                    MarkAt = at;
                    return false;
                }
            }
            _ring[_fetched++ & 15] = at;
            _buf |= (ulong)b << (56 - _cnt);
            _cnt += 8;
            return true;
        }

        /// <summary>
        /// Fills the bits at hand to more than 56, as far as a mark or the end of the file: data bytes are taken
        /// straight from what the reader holds, the rest (a plain FF written as FF 00, a mark, the reader's next
        /// stretch) as <see cref="Fetch"/> takes them.  Taking more ahead than is used changes nothing: a mark stops
        /// the taking, and nothing past one is taken.  (One byte at a time through Fetch, with its checks, was most
        /// of what a JPEG check cost.)
        /// </summary>
        void Fill()
        {
            while (_cnt <= 56)
            {
                if (Mark == 0)
                {
                    var held = _r.Held;
                    int at = _r.At, end = _r.End, cnt = _cnt;
                    long start = _r.Start, fetched = _fetched;
                    ulong buf = _buf;
                    while (cnt <= 56 && at < end)
                    {
                        byte x = held[at];
                        if (x == 0xFF) break;
                        _ring[fetched++ & 15] = start + at;
                        at++;
                        buf |= (ulong)x << (56 - cnt);
                        cnt += 8;
                    }
                    _r.At = at;
                    _buf = buf;
                    _cnt = cnt;
                    _fetched = fetched;
                    if (cnt > 56) return;
                }
                if (!Fetch()) return;
            }
        }

        int Decode(Huff h)
        {
            if (_cnt <= 24) Fill();
            if (_cnt >= 8)
            {
                int look = h.Look[_buf >> 56];
                if (look != 0)
                {
                    _buf <<= look >> 8;
                    _cnt -= look >> 8;
                    return look & 0xFF;
                }
            }
            int code = 0;
            for (int l = 1; l <= 16; l++)
            {
                if (_cnt == 0) return -1;
                code = code << 1 | (int)(_buf >> 63);
                _buf <<= 1;
                _cnt--;
                if (code <= h.MaxCode[l]) return h.Val[h.ValPtr[l] + code - h.MinCode[l]];
            }
            return -1;
        }

        /// <summary>The next <paramref name="n"/> bits (1 to 16) as a number; -1 when the data ends first.</summary>
        int Take(int n)
        {
            if (_cnt < n) Fill();
            if (_cnt < n) return -1;
            int v = (int)(_buf >> (64 - n));
            _buf <<= n;
            _cnt -= n;
            return v;
        }

        /// <summary>
        /// Goes through up to <paramref name="count"/> units of the scan at hand and says how many came out whole:
        /// fewer than asked for means the data stopped making sense (or ended) in the one after.
        /// </summary>
        public int Go(int count)
        {
            for (int u = 0; u < count; u++)
            {
                for (int i = 0; i < _n; i++)
                {
                    Huff dc = _dc[_td[i]], ac = _ac[_ta[i]];
                    var look11 = ac.Look11;
                    for (int b = _blocks[i]; b > 0; b--)
                    {
                        // the step in the block's first number, the same way as the numbers after it (below)
                        if (_cnt < 27) Fill();
                        int first = _cnt >= 11 ? dc.Look11[_buf >> 53] : 0, t;
                        if (first != 0)
                        {
                            int l = first >> 8;
                            _buf <<= l;
                            _cnt -= l;
                            t = first & 0xFF;
                        }
                        else t = Decode(dc);
                        if (t < 0 || t > 16) return u;
                        if (t > 0)
                        {
                            int v;
                            if (_cnt >= t)
                            {
                                v = (int)(_buf >> (64 - t));
                                _buf <<= t;
                                _cnt -= t;
                            }
                            else if ((v = Take(t)) < 0) return u;
                            _pred[i] += v < 1 << (t - 1) ? v - (1 << t) + 1 : v;
                        }
                        for (int k = 1; k < 64;)
                        {
                            // A code of up to 11 bits is found with one look, and the bits of its number are passed
                            // over in the same step, when that many are at hand; anything else - a longer code, the
                            // last bits before a mark - goes the way it always went (Decode, Take).
                            if (_cnt < 27) Fill();
                            int look = _cnt >= 11 ? look11[_buf >> 53] : 0, rs;
                            if (look != 0)
                            {
                                int l = look >> 8;
                                _buf <<= l;
                                _cnt -= l;
                                rs = look & 0xFF;
                            }
                            else if ((rs = Decode(ac)) < 0) return u;
                            int s = rs & 15;
                            if (s == 0)
                            {
                                if (rs != 0xF0) break;      // the rest of the block is zeros
                                k += 16;
                                continue;
                            }
                            k += rs >> 4;
                            if (k > 63) return u;           // a block has 64 numbers, no more
                            if (_cnt >= s)
                            {
                                _buf <<= s;
                                _cnt -= s;
                            }
                            else if (Take(s) < 0) return u;
                            k++;
                        }
                        Blocks++;
                    }
                }
            }
            return count;
        }

        /// <summary>After the units of a stretch: nothing but the few filling bits is left of it, and a mark follows.</summary>
        public bool AtMark()
        {
            if (_cnt < 8) Fill();
            return _cnt < 8 && Mark != 0;
        }

        /// <summary>After the units of a stretch: nothing but the few filling bits is left, and the file ends there
        /// (its end mark is gone).</summary>
        public bool AtEnd()
        {
            if (_cnt < 8) Fill();
            return _cnt < 8 && Mark == 0 && _r.Position >= _r.Length;
        }

        /// <summary>Where the next bit not yet used lies: the place of its byte in the file, and which bit of it (0: the first).</summary>
        public long Where(out int bit)
        {
            long used = _fetched * 8 - _cnt;
            bit = (int)(used & 7);
            if (used >> 3 < _fetched) return _ring[(used >> 3) & 15];
            return Mark != 0 ? MarkAt : _r.Position;
        }

        /// <summary>
        /// The whole scan at hand, restart marks and all.  Returns its number of units when every one came out whole
        /// and the data ended where the picture was full; fewer when it stopped making sense in the unit after.  The
        /// mark after the scan is left for <see cref="Header"/>.
        /// </summary>
        public long Whole()
        {
            long done = 0;
            for (int expect = 0; done < Units; expect = (expect + 1) & 7)
            {
                int want = (int)Math.Min(Units - done, Restart > 0 ? Restart : int.MaxValue);
                int got = Go(want);
                done += got;
                if (got < want) return done;
                if (!AtMark()) return done - 1;
                if (done == Units) break;
                if (Restart == 0 || Mark != 0xD0 + expect) return done - 1;
                Begin();
            }
            return done;
        }

        /// <summary>Past the packed data of a scan this class does not go through, to the mark after it.</summary>
        public void Skip()
        {
            while (Mark == 0)
            {
                if (_r.Next() != 0xFF) continue;
                long at = _r.Position - 1;
                int x = _r.Next();
                while (x == 0xFF) x = _r.Next();
                if (x != 0x00 && !(x >= 0xD0 && x <= 0xD7)) { Mark = x; MarkAt = at; }
            }
        }

        // ------------------------------------------------------------------ writing

        /// <summary>Bits written out as the picture data of a JPEG is: a plain FF is followed by 00.</summary>
        public sealed class BitOut
        {
            readonly Action<byte[], int, int> _to;
            readonly byte[] _b = new byte[4096];
            int _acc, _bits, _at;

            public BitOut(Action<byte[], int, int> to) { _to = to; }

            public void Put(int value, int bits)
            {
                _acc = _acc << bits | (value & ((1 << bits) - 1));
                _bits += bits;
                while (_bits >= 8)
                {
                    byte x = (byte)(_acc >> (_bits - 8));
                    _bits -= 8;
                    _b[_at++] = x;
                    if (x == 0xFF) _b[_at++] = 0;
                    if (_at >= _b.Length - 2) Flush();
                }
                _acc &= (1 << _bits) - 1;
            }

            /// <summary>To the next whole byte, with the filling bits the format asks for (ones).</summary>
            public void Align()
            {
                if (_bits > 0) Put((1 << (8 - _bits)) - 1, 8 - _bits);
                Flush();
            }

            void Flush()
            {
                if (_at > 0) _to(_b, 0, _at);
                _at = 0;
            }
        }

        /// <summary>Whether the tables of the scan at hand can write an empty block (they nearly always can).</summary>
        public bool CanFill()
        {
            for (int i = 0; i < _n; i++)
                if (_dc[_td[i]].Size[0] == 0 || _ac[_ta[i]].Size[0] == 0) return false;
            return _n > 0;
        }

        /// <summary>
        /// Writes one unit that holds no picture: every block flat.  <paramref name="grey"/>: brought to the middle
        /// grey first (after a restart mark a flat block is that already; elsewhere it would go on in the colour of
        /// the last block before it).
        /// </summary>
        public void Fill(BitOut w, bool grey)
        {
            for (int i = 0; i < _n; i++)
            {
                Huff dc = _dc[_td[i]], ac = _ac[_ta[i]];
                for (int b = _blocks[i]; b > 0; b--)
                {
                    int diff = grey ? -_pred[i] : 0, s = 0;
                    for (int a = Math.Abs(diff); a > 0; a >>= 1) s++;
                    if (s > 0 && dc.Size[s] == 0) { diff = 0; s = 0; }     // this table cannot say such a step: the colour stays
                    if (grey) _pred[i] += diff;
                    w.Put(dc.Code[s], dc.Size[s]);
                    if (s > 0) w.Put(diff >= 0 ? diff : diff + (1 << s) - 1, s);
                    w.Put(ac.Code[0], ac.Size[0]);
                }
            }
        }
    }
}
