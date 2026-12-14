using System;
using System.Collections.Generic;
using System.IO;
using static Spacetide.Core.Recover.FileChecks;

namespace Spacetide.Core.Recover
{
    // Film: Matroska and WebM, MPEG transport streams.
    public static partial class Salvage
    {
        // ------------------------------------------------------------------ Matroska, WebM

        const long MkvInfo = 0x1549A966, MkvTracks = 0x1654AE6B, MkvSeek = 0x114D9B74, MkvCues = 0x1C53BB6B;

        /// <summary>Where the part of a Matroska film that begins at <paramref name="p"/> ends, when all of it is
        /// there and adds up (a cluster of film: every block in it too); -1 otherwise.</summary>
        static long MkvPart(Reader r, long p, long end, out long id)
        {
            id = 0;
            try
            {
                r.Seek(p);
                id = EbmlNumber(r, true);
                long size = EbmlNumber(r, false);
                if (!MkvTop(id)) return -1;
                if (id != MkvCluster) return size < 0 || r.Position + size > end ? -1 : r.Position + size;
                long until = size < 0 ? end : r.Position + size;
                if (until > end) return -1;
                while (r.Position < until)
                {
                    long at = r.Position, inner = EbmlNumber(r, true);
                    // a cluster that does not say its length ends where the next part of the film begins
                    if (size < 0 && inner != MkvVoid && inner != MkvCrc && MkvTop(inner)) return at;
                    long innerSize = EbmlNumber(r, false);
                    bool known = inner == 0xE7 || inner == 0xA7 || inner == 0xAB || inner == 0xA3 || inner == 0xA0 || inner == 0xAF || inner == 0x5854 || inner == MkvVoid || inner == MkvCrc;
                    if (!known || innerSize < 0 || r.Position + innerSize > until) return -1;
                    r.Skip(innerSize);
                }
                return until;
            }
            catch (Malformed) { return -1; }
            catch (EndOfStreamException) { return -1; }
        }

        /// <summary>
        /// Matroska and WebM: after the description at the beginning, the film lies in clusters of a few seconds,
        /// each standing on its own.  The clusters that are whole are kept; where one is damaged, the next is looked
        /// for by the mark every cluster begins with.  The lists that say where to jump to are left empty (their
        /// places are no longer right), so a player finds its way by reading - it plays, with a skip where film is gone.
        /// </summary>
        static Left Matroska(Stream s, long len, Blanks blank, Sink to)
        {
            var r = new Reader(s, 0);
            EbmlNumber(r, true);
            long size = EbmlNumber(r, false);
            if (size < 0 || r.Position + size > len) return null;
            r.Skip(size);
            long headEnd = r.Position;
            if (EbmlNumber(r, true) != 0x18538067) return null;
            size = EbmlNumber(r, false);
            long p = r.Position, end = size < 0 ? len : Math.Min(len, p + size);

            // what comes before the film itself: the description and the tracks must be whole
            var partAt = new List<long>();
            var partEnd = new List<long>();
            var partId = new List<long>();
            bool tracks = false;
            while (p < end)
            {
                long q = MkvPart(r, p, end, out long id);
                if (id == MkvCluster) break;
                if (q < 0 || ((id == MkvInfo || id == MkvTracks) && blank.First(p, q) >= 0)) return null;
                tracks |= id == MkvTracks;
                partAt.Add(p); partEnd.Add(q); partId.Add(id);
                p = q;
            }
            if (!tracks) return null;

            var keep = new List<long>();
            long clusters = 0, kept = 0, gone = 0;
            while (p < end)
            {
                long q = MkvPart(r, p, end, out long id);
                if (q < 0 || (id == MkvCluster && blank.First(p, q) >= 0))
                {
                    // on to the next cluster's mark
                    long found = -1;
                    r.Seek(p + 1);
                    for (uint last = 0; r.Position < end;)
                    {
                        last = last << 8 | (uint)r.Next();
                        if (last == MkvCluster) { found = r.Position - 4; break; }
                    }
                    gone += (found < 0 ? end : found) - p;
                    if (found < 0) break;
                    p = found;
                    continue;
                }
                // (the film, and what a player can use wherever it lies - tags, attached fonts, chapters; not the lists of places)
                if (id == MkvCluster || id == 0x1254C367 || id == 0x1941A469 || id == 0x1043A770)
                {
                    if (keep.Count > 0 && keep[keep.Count - 1] == p) keep[keep.Count - 1] = q;
                    else { keep.Add(p); keep.Add(q); }
                    if (id == MkvCluster) { clusters++; kept += q - p; }
                }
                p = q;
            }
            if (clusters == 0) return null;

            to.Copy(s, 0, headEnd);
            to.Write(0x18, 0x53, 0x80, 0x67, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF);      // the film, of a length not said
            for (int k = 0; k < partAt.Count; k++)
            {
                long total = partEnd[k] - partAt[k];
                if (partId[k] != MkvSeek && partId[k] != MkvCues) { to.Copy(s, partAt[k], partEnd[k]); continue; }
                // empty space of the same length in its place
                if (total < 9) { to.Write(0xEC, (byte)(0x80 | (total - 2))); to.Zeros(total - 2); }
                else
                {
                    long n = total - 9;
                    to.Write(0xEC, 0x01, (byte)(n >> 48), (byte)(n >> 40), (byte)(n >> 32), (byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8), (byte)n);
                    to.Zeros(n);
                }
            }
            for (int k = 0; k < keep.Count; k += 2) to.Copy(s, keep[k], keep[k + 1]);
            return new Left
            {
                Kept = clusters,
                Share = Percent(kept, kept + gone),
                What = $"film or sound (Matroska, WebM): {clusters:N0} parts of the film are whole, about {Percent(kept, kept + gone)}% of it; it plays with a skip where the rest was",
            };
        }

        // ------------------------------------------------------------------ MPEG transport stream

        static bool TsMark(Reader r, long at, long len)
        {
            if (at < 0 || at >= len) return false;
            r.Seek(at);
            return r.Next() == 0x47;
        }

        /// <summary>
        /// MPEG transport stream (.ts, .m2ts, .mts): packets of one length, each beginning with the same mark - made
        /// for broadcasts, where packets get lost.  The packets that begin as they must are kept; where they do not,
        /// the next place is looked for where three in a row do.
        /// </summary>
        static Left Ts(Stream s, long len, byte[] h, int n, Sink to)
        {
            var r = new Reader(s, 0);
            int size = TsPacket(h, n, out int pre);
            long p = 0;
            if (size == 0)
            {
                // the beginning is gone: the length of the packets is the one that first holds three times in a row
                long found = -1;
                for (long x = 0; x + 3 * 188 < len && found < 0; x++)
                {
                    if (!TsMark(r, x, len)) continue;
                    foreach (int each in new[] { 188, 192, 204 })
                        if (TsMark(r, x + each, len) && TsMark(r, x + 2 * each, len) && (each != 192 || x >= 4)) { size = each; pre = each == 192 ? 4 : 0; found = x; break; }
                }
                if (found < 0) return null;
                p = found - pre;
            }
            var keep = new List<long>();
            long kept = 0;
            while (p + size <= len)
            {
                if (TsMark(r, p + pre, len))
                {
                    if (keep.Count > 0 && keep[keep.Count - 1] == p) keep[keep.Count - 1] = p + size;
                    else { keep.Add(p); keep.Add(p + size); }
                    kept++;
                    p += size;
                    continue;
                }
                long found = -1;
                for (long x = p + pre + 1; x + 2L * size < len; x++)
                    if (TsMark(r, x, len) && TsMark(r, x + size, len) && TsMark(r, x + 2L * size, len)) { found = x; break; }
                if (found < 0) break;
                p = found - pre;
            }
            if (kept < 3) return null;
            for (int k = 0; k < keep.Count; k += 2) to.Copy(s, keep[k], keep[k + 1]);
            return new Left
            {
                Kept = kept,
                Share = Percent(kept * size, len),
                What = $"film (MPEG transport stream): {kept:N0} packets begin as they must, about {Percent(kept * size, len)}% of it; it plays with a skip where the rest was",
            };
        }
    }
}
