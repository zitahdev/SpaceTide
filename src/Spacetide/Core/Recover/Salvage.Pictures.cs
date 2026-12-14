using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using static Spacetide.Core.Recover.FileChecks;

namespace Spacetide.Core.Recover
{
    // Pictures: PNG and JPEG.
    public static partial class Salvage
    {
        // ------------------------------------------------------------------ PNG

        /// <summary>A PNG part at <paramref name="p"/> that is all there, with the right check sum.</summary>
        static bool PngPart(Reader r, long p, long len, byte[] head, byte[] buf)
        {
            if (p + 12 > len) return false;
            r.Seek(p);
            r.Take(head, 0, 8);
            long size = BE32(head, 0);
            for (int i = 4; i < 8; i++)
                if (!((head[i] >= 'A' && head[i] <= 'Z') || (head[i] >= 'a' && head[i] <= 'z'))) return false;
            if (size > len - p - 12) return false;
            uint crc = Crc(0xFFFFFFFF, head, 4, 4);
            for (long left = size; left > 0;)
            {
                int k = (int)Math.Min(left, buf.Length);
                r.Take(buf, 0, k);
                crc = Crc(crc, buf, 0, k);
                left -= k;
            }
            r.Take(buf, 0, 4);
            return BE32(buf, 0) == ~crc;
        }

        /// <summary>The packed picture data of a PNG, a byte at a time, across the parts it is cut into.  A part with
        /// the right check sum is given whole; one with a blank cluster in it up to there, and then no more.</summary>
        sealed class PngData
        {
            readonly Reader _check, _feed;
            readonly long _len;
            readonly Blanks _blank;
            readonly byte[] _head = new byte[8], _buf = new byte[1 << 16];
            long _next, _end;       // of the part being given: where its data ends; then where the next part begins
            bool _over;
            /// <summary>Everything given so far lay in parts with the right check sum, or in front of the first blank cluster.</summary>
            public bool Sure = true;

            public PngData(Stream s, long first, long len, Blanks blank)
            {
                _check = new Reader(s, 0);
                _feed = new Reader(s, first);
                _next = first;
                _len = len;
                _blank = blank;
            }

            public int Next()
            {
                while (!_over && _feed.Position >= _end)
                {
                    long p = _next;
                    if (p + 12 > _len) { _over = true; break; }
                    bool whole = PngPart(_check, p, _len, _head, _buf);
                    long size = BE32(_head, 0);
                    if (!(_head[4] == 'I' && _head[5] == 'D' && _head[6] == 'A' && _head[7] == 'T') || size > _len - p - 12) { _over = true; break; }
                    _feed.Seek(p + 8);
                    _end = p + 8 + size;
                    _next = _end + 4;
                    if (whole) continue;
                    long gap = _blank.First(p + 8, _end);
                    if (gap >= 0)
                    {
                        // erased from there on: what lies in front of it is given, and that is all
                        _end = Math.Max(gap, p + 8);
                        _next = _len;
                    }
                    else Sure = false;      // damaged somewhere in it, no telling where: what comes out is looked at row by row
                }
                return _feed.Position < _end ? _feed.Next() : -1;
            }
        }

        /// <summary>Bytes into PNG picture-data parts of up to 64 KB, each with its check sum.</summary>
        sealed class PngParts : Stream
        {
            readonly Sink _to;
            readonly byte[] _b = new byte[8 + (1 << 16) + 4];
            int _n;

            public PngParts(Sink to) { _to = to; }

            public override void Write(byte[] buffer, int offset, int count)
            {
                while (count > 0)
                {
                    int k = Math.Min(count, (1 << 16) - _n);
                    Buffer.BlockCopy(buffer, offset, _b, 8 + _n, k);
                    _n += k; offset += k; count -= k;
                    if (_n == 1 << 16) Flush();
                }
            }

            public override void Flush()
            {
                if (_n == 0) return;
                PutBE32(_b, 0, _n);
                _b[4] = (byte)'I'; _b[5] = (byte)'D'; _b[6] = (byte)'A'; _b[7] = (byte)'T';
                PutBE32(_b, 8 + _n, ~Crc(0xFFFFFFFF, _b, 4, 4 + _n));
                _to.Write(_b, 0, 12 + _n);
                _n = 0;
            }

            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
        }

        /// <summary>
        /// PNG: the picture is packed row after row, from the top.  Everything in front of the damage unpacks, so the
        /// rows that come out whole are kept and the picture is written anew with the rest left blank (see-through,
        /// where the picture can be).  Each row begins with a number from 0 to 4; a row that does not is where
        /// unpacking has run into the damage.
        /// </summary>
        static Left Png(Stream s, long len, Blanks blank, Sink to)
        {
            var r = new Reader(s, 8);
            var head = new byte[8];
            var buf = new byte[1 << 16];
            var first = new byte[25];
            if (!PngPart(r, 8, len, head, buf) || BE32(head, 0) != 13 || !At(head, 8, 4, "IHDR")) return null;
            r.Seek(8);
            r.Take(first, 0, 25);
            long wide = BE32(first, 8), high = BE32(first, 12);
            int depth = first[16], colour = first[17];
            int channels = colour == 0 || colour == 3 ? 1 : colour == 2 ? 3 : colour == 4 ? 2 : colour == 6 ? 4 : 0;
            bool laced = first[20] == 1;
            if (channels == 0 || wide == 0 || high == 0 || wide > 1 << 26 || high > 1 << 26 || first[18] != 0 || first[19] != 0 || first[20] > 1) return null;
            if (depth != 1 && depth != 2 && depth != 4 && depth != 8 && depth != 16) return null;

            // the rows as they are packed: one after another - or, in a picture that builds up coarse to fine, seven
            // passes of rows of different lengths
            var rowsOf = new List<long>();
            var bytesOf = new List<int>();
            if (!laced) { rowsOf.Add(high); bytesOf.Add((int)(1 + (wide * channels * depth + 7) / 8)); }
            else
            {
                int[] xs = { 0, 4, 0, 2, 0, 1, 0 }, ys = { 0, 0, 4, 0, 2, 0, 1 }, dx = { 8, 8, 4, 4, 2, 2, 1 }, dy = { 8, 8, 8, 4, 4, 2, 2 };
                for (int p = 0; p < 7; p++)
                {
                    long w = (wide - xs[p] + dx[p] - 1) / dx[p], h = (high - ys[p] + dy[p] - 1) / dy[p];
                    if (w <= 0 || h <= 0) continue;
                    rowsOf.Add(h);
                    bytesOf.Add((int)(1 + (w * channels * depth + 7) / 8));
                }
            }
            long rows = 0, all = 0;
            foreach (long n in rowsOf) rows += n;
            for (int k = 0; k < rowsOf.Count; k++) all += rowsOf[k] * bytesOf[k];
            // Packing makes data at most 1,032 times smaller, so no file holds more picture than that: a header that
            // says 67 million by 67 million dots would have petabytes of blank rows written after the damage.
            if (all > 1032 * len) return null;

            // the parts in front of the picture data that are whole (colours, size on paper ...) are kept as they are
            var before = new List<long>();
            bool palette = false;
            long at = 33, data = -1;
            while (at + 12 <= len)
            {
                r.Seek(at);
                r.Take(head, 0, 8);
                if (At(head, 8, 4, "IDAT")) { data = at; break; }
                if (!PngPart(r, at, len, head, buf) || At(head, 8, 4, "IEND")) break;
                long size = BE32(head, 0);
                if (!At(head, 8, 4, "acTL") && !At(head, 8, 4, "fcTL") && !At(head, 8, 4, "fdAT"))     // (of a moving picture, only the first picture is saved)
                {
                    before.Add(at);
                    before.Add(at + 12 + size);
                    palette |= At(head, 8, 4, "PLTE");
                }
                at += 12 + size;
            }
            if (data < 0 || (colour == 3 && !palette)) return null;

            var packed = new PngData(s, data, len, blank);
            int a = packed.Next(), b = packed.Next();
            if (a < 0 || b < 0 || (a & 15) != 8 || ((a << 8 | b) % 31) != 0 || (b & 0x20) != 0) return null;

            PngParts parts = null;
            DeflateStream pack = null;
            if (to.Writing)
            {
                to.Write(0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10);
                to.Write(first, 0, 25);
                for (int k = 0; k < before.Count; k += 2) to.Copy(s, before[k], before[k + 1]);
                parts = new PngParts(to);
                parts.Write(new byte[] { 0x78, 0x9C }, 0, 2);
                pack = new DeflateStream(parts, CompressionLevel.Optimal, true);
            }
            uint s1 = 1, s2 = 0;    // the check sum of what is packed (Adler-32)
            void Row(byte[] row, int n)
            {
                if (pack == null) return;
                pack.Write(row, 0, n);
                for (int i = 0; i < n;)
                {
                    int stop = Math.Min(n, i + 3800);
                    for (; i < stop; i++) { s1 += row[i]; s2 += s1; }
                    s1 %= 65521; s2 %= 65521;
                }
            }

            int pass = 0, rowBytes = bytesOf[0], have = 0, heldBytes = 0;
            long inPass = 0, kept = 0, keptBytes = 0;
            byte[] row = new byte[rowBytes], held = null;
            bool stopped = false;
            bool whole = false;
            try
            {
                whole = Inflate.Run(packed.Next, (o, from, n) =>
                {
                    for (int i = from; i < from + n && !stopped;)
                    {
                        if (pass >= rowsOf.Count) { stopped = true; break; }       // more than the picture holds
                        int k = Math.Min(rowBytes - have, from + n - i);
                        Buffer.BlockCopy(o, i, row, have, k);
                        have += k; i += k;
                        if (have < rowBytes) break;
                        if (row[0] > 4) { stopped = true; break; }                  // no row begins so: this is the damage
                        // a row is kept once the one after it has come out too: the last before the damage may be part of it
                        if (held != null) { Row(held, heldBytes); kept++; keptBytes += heldBytes; }
                        if (held == null || held.Length < rowBytes) held = new byte[rowBytes];
                        Buffer.BlockCopy(row, 0, held, 0, rowBytes);
                        heldBytes = rowBytes;
                        have = 0;
                        if (++inPass == rowsOf[pass] && ++pass < rowsOf.Count)
                        {
                            inPass = 0;
                            rowBytes = bytesOf[pass];
                            if (row.Length < rowBytes) row = new byte[rowBytes];
                        }
                    }
                    if (stopped) throw new Malformed();
                }, out _, out _);
            }
            catch (Malformed) { }
            // the row held back is good when nothing went wrong, or when the data simply ended in front of an erased stretch
            if (held != null && !stopped && (whole || packed.Sure)) { Row(held, heldBytes); kept++; keptBytes += heldBytes; }
            if (kept == 0)
            {
                pack?.Dispose();
                return null;
            }
            if (pack != null)
            {
                // the rows that are gone: blank ones
                long done = 0;
                for (int k = 0; k < rowsOf.Count; k++)
                {
                    var zero = new byte[bytesOf[k]];
                    for (long i = 0; i < rowsOf[k]; i++, done++)
                        if (done >= kept) Row(zero, zero.Length);
                }
                pack.Dispose();
                var sum = new byte[4];
                PutBE32(sum, 0, (long)s2 << 16 | s1);
                parts.Write(sum, 0, 4);
                parts.Flush();
                to.Write(0, 0, 0, 0, (byte)'I', (byte)'E', (byte)'N', (byte)'D', 0xAE, 0x42, 0x60, 0x82);
            }
            return new Left
            {
                Kept = kept,
                Of = rows,
                Share = Percent(keptBytes, all),
                What = kept == rows ? "PNG picture: the picture itself is all there; what is gone lay after it in the file (notes, or only the end mark)"
                     : laced ? $"PNG picture: a coarser version of it - {Percent(keptBytes, all)}% of its picture data is there; the rest is left blank"
                             : $"PNG picture: the top {Percent(kept, rows)}% of it ({kept:N0} of {rows:N0} rows); the rest is left blank",
            };
        }

        // ------------------------------------------------------------------ JPEG

        /// <summary>
        /// JPEG, of the kind cameras and phones write (one pass).  The picture data is taken apart block by block
        /// until it stops making sense; where that is, is known to within a few hundred bytes, and what was written
        /// over begins on a cluster boundary just in front of it.
        /// <para>With restart marks in the picture, every stretch between two marks stands on its own and carries a
        /// number from 0 to 7: the stretches after the hole are found again, counted back from the picture's end (or
        /// placed by their numbers), and kept exactly where they belong.  Without them the picture is kept down to the
        /// damage.  What is missing becomes plain grey - nothing is made up to fill it.</para>
        /// </summary>
        static Left Jpeg(Stream s, long len, Blanks blank, Sink to)
        {
            var j = new JpegScan(s);
            if (!j.Header() || j.Units == 0 || !j.AllParts || !j.CanFill() || j.Units > int.MaxValue) return null;
            int units = (int)j.Units, cluster = blank.Cluster;
            void Bytes(byte[] b, int at, int n) => to.Write(b, at, n);

            if (j.Restart == 0)
            {
                int got = j.Go(units);
                if (got == units && (j.AtMark() || j.AtEnd()))
                {
                    // Every unit came out, and nothing is left over: the picture itself is whole.  What is gone lay after it.
                    to.Copy(s, 0, j.Mark != 0 ? j.MarkAt : len);
                    to.Write(0xFF, 0xD9);
                    return new Left { Kept = units, Of = units, Share = 100, What = "JPEG picture: the picture itself is all there; what is gone lay after it in the file (only its end mark, or what a camera adds behind it)" };
                }
                // It did not come out right.  What was written over by something else begins on a cluster boundary and
                // is noticed within 4,096 bytes of it.  What was erased is not noticed at all where it lies: zeros
                // unpack as flat blocks for as long as they last, and the picture data after them is taken up again
                // as if nothing had happened (codes packed this way fall back into step within a few of them) - only
                // the count of blocks is off in the end.  So in a picture that does not come out right, the first
                // blank cluster of its picture data is where it is cut: that may be a flat part of the picture
                // itself and so too soon, but nothing behind it can be vouched for.
                long stop = j.Where(out _);
                long cut = blank.First(j.Data, stop + 1);
                if (cut < 0)
                {
                    if (got == units) return null;      // it came out to its size and went on: nothing says where it is wrong
                    cut = Math.Max(0, stop - 4095 + cluster - 1) / cluster * cluster;
                }
                // the units that lie wholly in front of it
                j.Start(j.Data);
                long raw = j.Data;
                int bit = 0, kept = 0;
                for (; kept < units && j.Go(1) == 1; kept++)
                {
                    long r = j.Where(out int b);
                    if (r + (b > 0 ? 1 : 0) > cut) break;
                    raw = r;
                    bit = b;
                }
                if (kept == 0) return null;
                if (to.Writing)
                {
                    // (gone through once more up to there: the colour the picture has at that point is what "grey" is told from)
                    j.Start(j.Data);
                    j.Go(kept);
                    to.Copy(s, 0, raw);
                    var w = new JpegScan.BitOut(Bytes);
                    if (bit > 0)
                    {
                        s.Position = raw;
                        w.Put(s.ReadByte() >> (8 - bit), bit);
                    }
                    for (int u = kept; u < units; u++) j.Fill(w, u == kept);
                    w.Align();
                    to.Write(0xFF, 0xD9);
                }
                return new Left { Kept = kept, Of = units, Share = Percent(kept, units), What = $"JPEG picture: the top {Percent(kept, units)}% of it; the rest is gray" };
            }

            // With restart marks: which stretches are whole, and which place in the picture each has.
            int each = j.Restart, count = (units + each - 1) / each, last = units - (count - 1) * each;
            // every stretch but the last takes three bytes at least (a byte of picture and its mark): a header that
            // says 65,535 by 65,535 dots with a mark behind each block in a small file would have a gigabyte of
            // places set aside for stretches that cannot be there
            if (count > (len - j.Data) / 3 + 1) return null;
            var start = new long[count];
            var end = new long[count];
            for (int i = 0; i < count; i++) start[i] = -1;
            // runs of whole stretches that follow one another: where each begins and ends, the number of the mark in
            // front of the run (-1: it begins the picture), and whether it runs to the picture's end
            var runFrom = new List<int>();      // index into the lists below
            var runMark = new List<int>();
            var runFinal = new List<bool>();
            var from = new List<long>();
            var until = new List<long>();
            long pos = j.Data;
            int mark = -1;          // the number of the mark in front of the stretch at pos
            bool open = false;      // a run is being added to
            while (pos < len)
            {
                int kind = Stretch(j, pos, each, last, out long markAt);
                if (kind != 0)
                {
                    if (!open) { runFrom.Add(from.Count); runMark.Add(mark); runFinal.Add(false); open = true; }
                    from.Add(pos);
                    until.Add(markAt);
                    if (kind == 2) { runFinal[runFinal.Count - 1] = true; break; }
                    int number = j.Mark & 7;
                    // (the marks count 0 to 7 and round again: one out of turn means stretches are missing in between)
                    open = number == ((mark + 1) & 7);
                    mark = number;
                    pos = markAt + 2;
                    continue;
                }
                // not whole: on to the next restart mark, and see whether a whole stretch begins behind it
                open = false;
                long found = -1;
                var r = new Reader(s, pos);
                for (int before = 0; r.Position < len;)
                {
                    int c = r.Next();
                    if (before == 0xFF && c >= 0xD0 && c <= 0xD7) { found = r.Position - 2; mark = c & 7; break; }
                    before = c;
                }
                if (found < 0) break;
                pos = found + 2;
            }
            runFrom.Add(from.Count);

            // Each run gets its place: the first from the beginning, the last counted back from the end.  One in
            // between lies behind a hole and in front of another: of the stretches missing between the two runs
            // around it, as many are taken to lie in front of it as the hole in front is of both holes together -
            // and of the places near that, the one that fits the number its restart mark carries.  (With fewer
            // than eight stretches missing in all, that number alone settles it.)
            int runs = runMark.Count, floor = 0, ceiling = count;
            long floorAt = j.Data, ceilingAt = -1;      // where in the file the placed runs around the open stretch end and begin
            if (runs > 0 && runFinal[runs - 1] && runMark[runs - 1] >= 0)
            {
                int n = runFrom[runs] - runFrom[runs - 1], first = count - n;
                if (first >= 0 && ((first - 1) & 7) == runMark[runs - 1])
                {
                    for (int k = 0; k < n; k++) { start[first + k] = from[runFrom[runs - 1] + k]; end[first + k] = until[runFrom[runs - 1] + k]; }
                    ceiling = first;
                    ceilingAt = from[runFrom[runs - 1]];
                }
                runs--;
            }
            for (int q = 0; q < runs; q++)
            {
                int n = runFrom[q + 1] - runFrom[q], first = 0, later = runFrom[runs] - runFrom[q + 1];     // later: stretches in the runs still to be placed
                long lastEnd = until[runFrom[q + 1] - 1] + 2;
                if (runMark[q] >= 0)
                {
                    long missing = ceiling - floor - n - later, holeBefore = from[runFrom[q]] - floorAt, guess;
                    if (missing < 0) continue;
                    if (ceilingAt >= 0)
                    {
                        long holesAfter = ceilingAt - lastEnd;
                        for (int k = runFrom[q + 1]; k < runFrom[runs]; k++) holesAfter -= until[k] + 2 - from[k];
                        guess = floor + missing * holeBefore / Math.Max(1, holeBefore + Math.Max(0, holesAfter));
                    }
                    else guess = floor + holeBefore / Math.Max(1, (floorAt - j.Data) / Math.Max(1, floor));     // (no end to count back from: as many as the hole would hold of the stretches so far)
                    first = (int)(guess - ((guess - 1 - runMark[q]) & 7));         // the nearest place below with the right number ...
                    if (first + 8 - guess < guess - first) first += 8;              // ... or the one above, when that is nearer
                    while (first < floor) first += 8;
                    while (first + n + later > ceiling && first - 8 >= floor) first -= 8;
                }
                if (first < floor || first + n + later > ceiling) continue;
                for (int k = 0; k < n; k++) { start[first + k] = from[runFrom[q] + k]; end[first + k] = until[runFrom[q] + k]; }
                floor = first + n;
                floorAt = lastEnd;
            }

            int whole = 0;
            for (int i = 0; i < count; i++)
                if (start[i] >= 0) whole++;
            if (whole == 0 || whole == count) return null;
            if (to.Writing)
            {
                to.Copy(s, 0, j.Data);
                var w = new JpegScan.BitOut(Bytes);
                for (int i = 0; i < count; i++)
                {
                    if (start[i] >= 0) to.Copy(s, start[i], end[i]);
                    else
                    {
                        j.Start(j.Data);        // (after a mark every colour starts from the middle: a flat block there is grey)
                        for (int u = i == count - 1 ? last : each; u > 0; u--) j.Fill(w, false);
                        w.Align();
                    }
                    if (i < count - 1) to.Write(0xFF, (byte)(0xD0 + (i & 7)));
                }
                to.Write(0xFF, 0xD9);
            }
            return new Left
            {
                Kept = whole,
                Of = count,
                Share = Percent(whole, count),
                What = $"JPEG picture: {Percent(whole, count)}% of it, every part in its own place ({whole:N0} of the {count:N0} stretches between its restart marks); what is missing is gray",
            };
        }

        /// <summary>
        /// Whether a whole stretch of picture data begins at <paramref name="at"/>: 1 - one of <paramref name="each"/>
        /// units with a restart mark after it; 2 - the picture's last (<paramref name="last"/> units, and no restart
        /// mark after it); 0 - neither.  <paramref name="markAt"/>: where the mark after it is.
        /// </summary>
        static int Stretch(JpegScan j, long at, int each, int last, out long markAt)
        {
            markAt = -1;
            j.Start(at);
            if (last < each)
            {
                if (j.Go(last) < last) return 0;
                if (j.AtMark())
                {
                    markAt = j.MarkAt;
                    return j.Mark >= 0xD0 && j.Mark <= 0xD7 ? 0 : 2;
                }
                if (j.Go(each - last) < each - last) return 0;
            }
            else if (j.Go(each) < each) return 0;
            if (!j.AtMark()) return 0;
            markAt = j.MarkAt;
            if (j.Mark >= 0xD0 && j.Mark <= 0xD7) return 1;
            return last == each ? 2 : 0;
        }
    }
}
