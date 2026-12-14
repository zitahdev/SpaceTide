using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using static Spacetide.Core.Recover.FileChecks;

namespace Spacetide.Core.Recover
{
    // ZIP archives, and everything that is one inside (.docx, .xlsx, .pptx, .jar, .apk, .epub ...).
    public static partial class Salvage
    {
        internal sealed class ZipEntry
        {
            public long At, End;                // from its own header to the end of its data (and the figures after it)
            public long Packed, Unpacked;
            public uint Sum;
            public byte[] Header;               // its own header: 30 bytes, the name, the extra field
            public int MadeBy = 20, Inside;
            public uint Outside;                // what the list of contents said beyond that (who made it, its attributes)
        }

        internal struct Listed
        {
            public long Packed, Unpacked;
            public uint Sum, Outside;
            public int MadeBy, Inside;
        }

        /// <summary>
        /// A ZIP archive names its entries twice: in a list at the end, and in a header in front of each entry.  The
        /// list is what programs read, and it is lost with the end of the file; the headers are still there.  So the
        /// whole file is searched for entry headers, each entry found is unpacked and held against its check sum,
        /// and the ones that pass are written out with a new list.  An entry that passes is proven whole.
        /// </summary>
        static Left Zip(Stream s, long len, Blanks blank, Sink to)
        {
            var listed = ZipList(s, len, out long of);
            var r = new Reader(s, 0);
            var kept = new List<ZipEntry>();
            long bytes = 0;
            for (long p = 0; p + 30 <= len;)
            {
                // the next "PK\3\4"
                r.Seek(p);
                int a = 0;
                long found = -1;
                while (r.Position < len)
                {
                    int c = r.Next();
                    a = c == 'P' ? 1 : a == 1 && c == 'K' ? 2 : a == 2 && c == 3 ? 3 : a == 3 && c == 4 ? 4 : 0;
                    if (a == 4) { found = r.Position - 4; break; }
                }
                if (found < 0) break;
                var e = EntryAt(s, found, len, listed, blank);
                if (e == null) { p = found + 4; continue; }
                kept.Add(e);
                bytes += e.End - e.At;
                p = e.End;
            }
            if (kept.Count == 0) return null;

            // the entries as they are, then a new list of them
            var where = new long[kept.Count];
            for (int k = 0; k < kept.Count; k++)
            {
                where[k] = to.Bytes;
                to.Copy(s, kept[k].At, kept[k].End);
            }
            long listAt = to.Bytes;
            bool big = kept.Count > 0xFFFE;
            for (int k = 0; k < kept.Count; k++)
            {
                var e = kept[k];
                int nameLen = LE16(e.Header, 26);
                var extra = new byte[28];
                int x = 4;
                long packed = e.Packed, unpacked = e.Unpacked, at = where[k];
                // figures too large for their four bytes go into an extra field, in this order
                if (unpacked >= 0xFFFFFFFF) { Put64(extra, x, unpacked); x += 8; unpacked = 0xFFFFFFFF; }
                if (packed >= 0xFFFFFFFF) { Put64(extra, x, packed); x += 8; packed = 0xFFFFFFFF; }
                if (at >= 0xFFFFFFFF) { Put64(extra, x, at); x += 8; at = 0xFFFFFFFF; }
                if (x == 4) x = 0;
                else { Put16(extra, 0, 1); Put16(extra, 2, x - 4); big = true; }
                var c = new byte[46];
                c[0] = (byte)'P'; c[1] = (byte)'K'; c[2] = 1; c[3] = 2;
                Put16(c, 4, x > 0 ? Math.Max(e.MadeBy, 45) : e.MadeBy);
                Put16(c, 6, x > 0 ? Math.Max(LE16(e.Header, 4), 45) : LE16(e.Header, 4));
                Buffer.BlockCopy(e.Header, 6, c, 8, 8);         // flags, how it is packed, time and date
                Put32(c, 16, e.Sum);
                Put32(c, 20, packed);
                Put32(c, 24, unpacked);
                Put16(c, 28, nameLen);
                Put16(c, 30, x);
                Put16(c, 36, e.Inside);
                Put32(c, 38, e.Outside);
                Put32(c, 42, at);
                to.Write(c, 0, 46);
                to.Write(e.Header, 30, nameLen);
                to.Write(extra, 0, x);
            }
            long listSize = to.Bytes - listAt;
            big |= listAt >= 0xFFFFFFFF || listSize >= 0xFFFFFFFF;
            if (big)
            {
                var b = new byte[76];
                b[0] = (byte)'P'; b[1] = (byte)'K'; b[2] = 6; b[3] = 6;
                Put64(b, 4, 44);
                Put16(b, 12, 45);
                Put16(b, 14, 45);
                Put64(b, 24, kept.Count);
                Put64(b, 32, kept.Count);
                Put64(b, 40, listSize);
                Put64(b, 48, listAt);
                b[56] = (byte)'P'; b[57] = (byte)'K'; b[58] = 6; b[59] = 7;
                Put64(b, 64, listAt + listSize);
                Put32(b, 72, 1);
                to.Write(b, 0, 76);
            }
            var end = new byte[22];
            end[0] = (byte)'P'; end[1] = (byte)'K'; end[2] = 5; end[3] = 6;
            Put16(end, 8, big ? 0xFFFF : kept.Count);
            Put16(end, 10, big ? 0xFFFF : kept.Count);
            Put32(end, 12, big ? 0xFFFFFFFF : listSize);
            Put32(end, 16, big ? 0xFFFFFFFF : listAt);
            to.Write(end, 0, 22);
            return new Left
            {
                Kept = kept.Count,
                Of = Math.Max(of, of > 0 ? kept.Count : 0),
                Share = of > 0 ? Percent(kept.Count, Math.Max(of, kept.Count)) : Percent(bytes, len),
                What = of > 0 ? $"ZIP archive: {kept.Count:N0} of its {Math.Max(of, kept.Count):N0} entries are whole, each proven by its check sum"
                              : $"ZIP archive: {kept.Count:N0} entries are whole, each proven by its check sum; its list of contents is gone, so how many it had is not known",
            };
        }

        /// <summary>The entry whose own header is at <paramref name="p"/>, when all of it is there and unpacks to its
        /// check sum; null otherwise.</summary>
        internal static ZipEntry EntryAt(Stream s, long p, long len, Dictionary<long, Listed> listed, Blanks blank)
        {
            var h = new byte[30];
            s.Position = p;
            if (ReadUpTo(s, h, 30) < 30) return null;
            int flags = LE16(h, 6), method = LE16(h, 8), nameLen = LE16(h, 26), extraLen = LE16(h, 28);
            if ((h[4] > 63 && h[4] != 0xFF) || nameLen == 0 || p + 30 + nameLen + extraLen > len) return null;
            var e = new ZipEntry { At = p, Header = new byte[30 + nameLen + extraLen], Sum = LE32(h, 14), Packed = LE32(h, 18), Unpacked = LE32(h, 22) };
            Buffer.BlockCopy(h, 0, e.Header, 0, 30);
            if (ReadInto(s, e.Header, 30, nameLen + extraLen) < nameLen + extraLen) return null;
            bool wide = false;      // figures of eight bytes
            for (int x = 30 + nameLen; x + 4 <= e.Header.Length;)
            {
                int id = LE16(e.Header, x), size = LE16(e.Header, x + 2), v = x + 4;
                if (id == 1)
                {
                    wide = true;
                    if (e.Unpacked == 0xFFFFFFFF && v + 8 <= e.Header.Length) { e.Unpacked = LE64(e.Header, v); v += 8; }
                    if (e.Packed == 0xFFFFFFFF && v + 8 <= e.Header.Length) e.Packed = LE64(e.Header, v);
                }
                x += 4 + size;
            }
            long data = p + e.Header.Length;
            bool after = (flags & 8) != 0, locked = (flags & 1) != 0, known = false;      // after: its figures follow its data
            if (listed != null && listed.TryGetValue(p, out var l))
            {
                // the list of contents is still there and names this entry: its figures are the ones that count
                e.Packed = l.Packed; e.Unpacked = l.Unpacked; e.Sum = l.Sum; e.MadeBy = l.MadeBy; e.Inside = l.Inside; e.Outside = l.Outside;
                known = true;
            }
            var buf = new byte[1 << 16];
            if (after && !known)
            {
                // Nothing says how long it is packed.  Unpacking does: the packed data says itself where it ends.
                if (method != 8 || locked) return null;
                uint crc = 0xFFFFFFFF;
                var r = new Reader(s, data);
                long stop = blank.First(data, len);     // (no further than the next erased stretch: zeros unpack to nothing useful)
                if (stop < 0) stop = len;
                if (!Inflate.Run(() => r.Position < stop ? r.Next() : -1, (b, at, n) => crc = Crc(crc, b, at, n), out long used, out long written)) return null;
                e.Packed = used;
                e.Unpacked = written;
                e.Sum = ~crc;
                // the figures behind it, in one of the four forms programs write them: they must be the ones just found
                var d = new byte[24];
                s.Position = data + used;
                int got = ReadUpTo(s, d, 24);
                int form = -1;
                for (int f = 0; f < 4 && form < 0; f++)
                {
                    int mark = (f & 1) == 0 ? 4 : 0, width = f < 2 ? 4 : 8;
                    if (got < mark + 4 + 2 * width || (mark == 4 && !(d[0] == 'P' && d[1] == 'K' && d[2] == 7 && d[3] == 8))) continue;
                    long packed = width == 4 ? LE32(d, mark + 4) : LE64(d, mark + 4), unpacked = width == 4 ? LE32(d, mark + 4 + width) : LE64(d, mark + 4 + width);
                    if (LE32(d, mark) == e.Sum && packed == used && unpacked == written) form = mark + 4 + 2 * width;
                }
                if (form < 0) return null;
                e.End = data + used + form;
                return e;
            }
            if (e.Packed < 0 || data + e.Packed > len) return null;
            e.End = data + e.Packed;
            if (after)
            {
                // the figures behind the data: with or without their mark, four bytes each or eight
                var d = new byte[4];
                s.Position = e.End;
                bool mark = ReadUpTo(s, d, 4) == 4 && d[0] == 'P' && d[1] == 'K' && d[2] == 7 && d[3] == 8;
                e.End += (mark ? 4 : 0) + 4 + (wide || e.Packed >= 0xFFFFFFFF || e.Unpacked >= 0xFFFFFFFF ? 16 : 8);
                if (e.End > len) return null;
            }
            if (locked || (method != 0 && method != 8))
                return blank.First(p, e.End) < 0 && known ? e : null;       // cannot be unpacked here: kept when the list names it and nothing in it is blank
            uint sum = 0xFFFFFFFF;
            long had = 0;
            try
            {
                var part = new Part(s, data, e.Packed);
                using (var from = method == 8 ? (Stream)new DeflateStream(part, CompressionMode.Decompress) : part)
                    for (int n; had <= e.Unpacked && (n = from.Read(buf, 0, buf.Length)) > 0; had += n) sum = Crc(sum, buf, 0, n);
            }
            catch (InvalidDataException) { return null; }
            return had == e.Unpacked && ~sum == e.Sum ? e : null;
        }

        static int ReadInto(Stream s, byte[] b, int at, int n)
        {
            int got = 0, k;
            while (got < n && (k = s.Read(b, at + got, n - got)) > 0) got += k;
            return got;
        }

        /// <summary>What the list of contents at the end says of each entry, by where the entry's own header lies -
        /// null when the list is gone or damaged.  <paramref name="count"/>: how many entries it names.</summary>
        static Dictionary<long, Listed> ZipList(Stream s, long len, out long count)
        {
            count = 0;
            int tail = (int)Math.Min(len, 65557);
            var t = new byte[tail];
            s.Position = len - tail;
            if (ReadUpTo(s, t, tail) < tail) return null;
            int e = -1;
            for (int i = tail - 22; i >= 0 && e < 0; i--)
                if (t[i] == 'P' && t[i + 1] == 'K' && t[i + 2] == 5 && t[i + 3] == 6 && i + 22 + LE16(t, i + 20) <= tail) e = i;
            if (e < 0) return null;
            long n = LE16(t, e + 10), listSize = LE32(t, e + 12), listAt = LE32(t, e + 16);
            if (n == 0xFFFF || listSize == 0xFFFFFFFF || listAt == 0xFFFFFFFF)
            {
                if (e < 20 || !(t[e - 20] == 'P' && t[e - 19] == 'K' && t[e - 18] == 6 && t[e - 17] == 7)) return null;
                long bigAt = LE64(t, e - 12);
                var big = new byte[56];
                if (bigAt < 0 || bigAt + 56 > len) return null;
                s.Position = bigAt;
                if (ReadUpTo(s, big, 56) < 56 || !(big[0] == 'P' && big[1] == 'K' && big[2] == 6 && big[3] == 6)) return null;
                n = LE64(big, 32);
                listSize = LE64(big, 40);
                listAt = LE64(big, 48);
            }
            if (listAt < 0 || listSize < 0 || listAt + listSize > len || listSize > 256L << 20) return null;
            var list = new byte[listSize];
            s.Position = listAt;
            if (ReadUpTo(s, list, (int)listSize) < listSize) return null;
            var by = new Dictionary<long, Listed>();
            int at = 0;
            for (long k = 0; k < n; k++)
            {
                // (a list that is damaged part-way still serves for the entries before the damage)
                if (at + 46 > list.Length || !(list[at] == 'P' && list[at + 1] == 'K' && list[at + 2] == 1 && list[at + 3] == 2)) break;
                int nameLen = LE16(list, at + 28), extraLen = LE16(list, at + 30), commentLen = LE16(list, at + 32);
                var l = new Listed { MadeBy = LE16(list, at + 4), Sum = LE32(list, at + 16), Packed = LE32(list, at + 20), Unpacked = LE32(list, at + 24), Inside = LE16(list, at + 36), Outside = LE32(list, at + 38) };
                long where = LE32(list, at + 42);
                for (int x = at + 46 + nameLen, end = Math.Min(list.Length, x + extraLen); x + 4 <= end;)
                {
                    int id = LE16(list, x), size = LE16(list, x + 2), v = x + 4;
                    if (id == 1)
                    {
                        if (l.Unpacked == 0xFFFFFFFF && v + 8 <= end) { l.Unpacked = LE64(list, v); v += 8; }
                        if (l.Packed == 0xFFFFFFFF && v + 8 <= end) { l.Packed = LE64(list, v); v += 8; }
                        if (where == 0xFFFFFFFF && v + 8 <= end) where = LE64(list, v);
                    }
                    x += 4 + size;
                }
                at += 46 + nameLen + extraLen + commentLen;
                by[where] = l;
            }
            count = n;
            return by;
        }
    }
}
