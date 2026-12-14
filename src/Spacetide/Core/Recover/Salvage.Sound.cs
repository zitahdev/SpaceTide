using System;
using System.Collections.Generic;
using System.IO;
using static Spacetide.Core.Recover.FileChecks;

namespace Spacetide.Core.Recover
{
    // Sound: MP3 and AAC, FLAC, Ogg.
    public static partial class Salvage
    {
        // ------------------------------------------------------------------ MP3, AAC

        /// <summary>How long the frame is that begins at <paramref name="p"/> (0: none does), and what all frames of
        /// one file have in common.</summary>
        static int FrameAt(Reader r, long p, long len, bool aac, byte[] b, out int key)
        {
            key = 0;
            if (len - p < 6) return 0;
            r.Seek(p);
            r.Take(b, 0, 6);
            int size = aac ? AacFrame(b, out key) : MpegFrame(b, out key);
            return size > 0 && p + size <= len ? size : 0;
        }

        /// <summary>Whether the tag in front of a sound file (up to <paramref name="end"/>) still adds up: its
        /// entries one after another, each with a name of four letters and its length, then nothing but the zeros
        /// such tags are filled up with.</summary>
        static bool TagWhole(Reader r, int version, long end)
        {
            if (version < 3) return false;
            var e = new byte[10];
            for (long p = 10; p + 10 <= end;)
            {
                r.Seek(p);
                r.Take(e, 0, 10);
                if (e[0] == 0)
                {
                    for (r.Seek(p); r.Position < end;)
                        if (r.Next() != 0) return false;
                    return true;
                }
                for (int i = 0; i < 4; i++)
                    if (!((e[i] >= 'A' && e[i] <= 'Z') || (e[i] >= '0' && e[i] <= '9'))) return false;
                long size = version == 4 ? e[4] << 21 | e[5] << 14 | e[6] << 7 | e[7] : (long)BE32(e, 4);
                p += 10 + size;
                if (p > end) return false;
            }
            return true;
        }

        /// <summary>
        /// MP3 and AAC: frames of a few hundred bytes, each beginning with a mark that says how long it is.  A frame
        /// is kept when the next one begins exactly where it ends; where the chain breaks, the next place is looked
        /// for where it holds again.  What is written plays, with a skip where frames are gone.
        /// </summary>
        static Left Frames(Stream s, long len, Blanks blank, Sink to)
        {
            var r = new Reader(s, 0);
            var b = new byte[10];
            var keep = new List<long>();    // pairs (from, to)
            long from = 0;
            r.Take(b, 0, (int)Math.Min(10, len));
            if (len >= 10 && At(b, 10, 0, "ID3") && b[3] >= 2 && b[3] <= 4 && (b[6] | b[7] | b[8] | b[9]) < 0x80)
            {
                // the tag in front (title, cover picture): kept when nothing in it is blank
                from = 10 + (b[6] << 21 | b[7] << 14 | b[8] << 7 | b[9]) + ((b[5] & 0x10) != 0 ? 10 : 0);
                if (from >= len) from = 10;
                else if (TagWhole(r, b[3], from)) { keep.Add(0); keep.Add(from); }
            }
            // which of the two kinds, and what its frames have in common: where three frames first follow one another
            int key = -1;
            bool aac = false;
            long begin = -1;
            for (long p = from; p + 6 <= len && begin < 0; p++)
                for (int kind = 0; kind < 2 && begin < 0; kind++)
                {
                    int n1 = FrameAt(r, p, len, kind == 1, b, out int k1);
                    if (n1 == 0) continue;
                    int n2 = FrameAt(r, p + n1, len, kind == 1, b, out int k2);
                    if (n2 == 0 || k2 != k1 || FrameAt(r, p + n1 + n2, len, kind == 1, b, out int k3) == 0 || k3 != k1) continue;
                    begin = p; key = k1; aac = kind == 1;
                }
            if (begin < 0) return null;
            long frames = 0, sound = 0, gone = begin - from, first = -1, firstEnd = 0;
            long at = begin;
            while (at + 6 <= len)
            {
                int size = FrameAt(r, at, len, aac, b, out int k);
                long next = at + size;
                // the frame after it must begin where this one ends - or the file end there, or the tag at its end
                bool follows = size > 0 && k == key && (next == len || (FrameAt(r, next, len, aac, b, out int k2) > 0 && k2 == key) || (len - next >= 3 && TagAt(r, next, len)));
                if (!follows || blank.First(at, next) >= 0)
                {
                    if (frames > 0 && len - at >= 3 && TagAt(r, at, len)) break;
                    at++;
                    gone++;
                    continue;
                }
                bool begins = first < 0;       // (a stretch of its own: it may be set right when written)
                if (begins) { first = at; firstEnd = next; }
                if (!begins && keep.Count > 0 && keep[keep.Count - 1] == at) keep[keep.Count - 1] = next;
                else { keep.Add(at); keep.Add(next); }
                frames++;
                sound += size;
                at = next;
            }
            if (frames == 0) return null;
            if (at < len && len - at >= 3 && TagAt(r, at, len) && blank.First(at, len) < 0) { keep.Add(at); keep.Add(len); }
            if (to.Writing)
                for (int k = 0; k < keep.Count; k += 2)
                {
                    if (keep[k] != first) { to.Copy(s, keep[k], keep[k + 1]); continue; }
                    // The first frame of most MP3 files is a note, not sound: how many frames and bytes follow.  It is
                    // set right, so that players show the length the file has now.
                    var f = new byte[(int)(firstEnd - first)];
                    s.Position = first;
                    ReadUpTo(s, f, f.Length);
                    for (int i = 4; i + 16 <= Math.Min(f.Length, 48); i++)
                    {
                        if (!At(f, f.Length, i, "Xing") && !At(f, f.Length, i, "Info")) continue;
                        int flags = f[i + 7], x = i + 8;
                        if ((flags & 1) != 0) { PutBE32(f, x, frames - 1); x += 4; }
                        if ((flags & 2) != 0) PutBE32(f, x, sound);
                        break;
                    }
                    to.Write(f, 0, f.Length);
                    to.Copy(s, firstEnd, keep[k + 1]);
                }
            string kindName = aac ? "AAC" : "MP3";
            return new Left
            {
                Kept = frames,
                Share = Percent(sound, sound + gone),
                What = gone == 0 ? $"{kindName} sound: all {frames:N0} frames of it are there; only what was written around them is gone"
                                 : $"{kindName} sound: {frames:N0} frames are whole, about {Percent(sound, sound + gone)}% of it; it plays with a skip where the rest was",
            };
        }

        // ------------------------------------------------------------------ FLAC

        /// <summary>How many bytes a frame's number has, by its first byte.</summary>
        static int FlacNumberLength(byte first) => first < 0x80 ? 1 : first < 0xE0 ? 2 : first < 0xF0 ? 3 : first < 0xF8 ? 4 : first < 0xFC ? 5 : first < 0xFE ? 6 : 7;

        /// <summary>A number as FLAC writes a frame's number: one to seven bytes, the first saying how many.</summary>
        static int FlacNumber(byte[] b, int at, long v)
        {
            if (v < 0x80) { b[at] = (byte)v; return 1; }
            int more = v < 0x800 ? 1 : v < 0x10000 ? 2 : v < 0x200000 ? 3 : v < 0x4000000 ? 4 : v < 0x80000000 ? 5 : 6;
            b[at] = (byte)((0xFF << (7 - more)) & 0xFF | (int)(v >> (6 * more)) & (0x7F >> (more + 1)));
            for (int i = 1; i <= more; i++) b[at + i] = (byte)(0x80 | (int)(v >> (6 * (more - i))) & 0x3F);
            return more + 1;
        }

        /// <summary>
        /// FLAC: every frame carries a check sum of all of it, so the frames that are whole are known for certain.
        /// They are written out one after another and numbered anew, with the count of samples at the beginning set
        /// to what is there now.  When the beginning itself is gone, a new one is made from what every frame says
        /// about itself (how fast, how many channels, how fine) - a frame is whole sound without it.
        /// </summary>
        static Left Flac(Stream s, long len, Blanks blank, Sink to)
        {
            var r = new Reader(s, 0);
            var b = new byte[16];
            var next = new byte[16];
            // the blocks at the beginning, when they are all there
            var blockAt = new List<long>();
            long sound = 0;
            r.Take(b, 0, (int)Math.Min(4, len));
            bool head = len > 42 && At(b, 4, 0, "fLaC");
            for (long p = 4; head;)
            {
                if (p + 4 > len) { head = false; break; }
                r.Seek(p);
                r.Take(b, 0, 4);
                long size = b[1] << 16 | b[2] << 8 | b[3];
                if ((b[0] & 0x7F) == 127 || p + 4 + size > len || (blockAt.Count == 0 && ((b[0] & 0x7F) != 0 || size != 34))) { head = false; break; }
                blockAt.Add(p);
                p += 4 + size;
                if ((b[0] & 0x80) != 0) { sound = p; break; }
            }
            if (head && blank.First(0, 42) >= 0) head = false;
            if (!head) { blockAt.Clear(); sound = 0; }
            long tag = len >= 128 && TagAt(r, len - 128, len) ? len - 128 : len;     // (a tag as music programs put at the end)

            // the frames that are whole: (from, to, length of its header, samples in it)
            var frameAt = new List<long>();
            var frameEnd = new List<long>();
            var frameHead = new List<int>();
            var frameSamples = new List<int>();
            int strategy = -1, rate = -1, depth = -1, largest = 0, channels = 0;
            long gone = 0, kept = 0;
            for (long start = sound; start + 16 <= tag;)
            {
                r.Seek(start);
                r.Take(b, 0, 16);
                int header = FlacHeader(b, 16, out long now);
                if (header == 0 || (strategy >= 0 && (b[1] != strategy || (b[2] & 15) != rate || (b[3] & 14) != depth))) { start++; gone++; continue; }
                // its end: where the running check sum comes out and the next frame begins, with the next number
                long limit = blank.First(start, tag);
                limit = Math.Min(limit < 0 ? tag : limit, start + (8 << 20));
                r.Seek(start);
                int crc = 0;
                long p = start;
                bool ended = false;
                while (p < limit)
                {
                    crc = (crc << 8 ^ Crc16Table[crc >> 8 ^ r.Next()]) & 0xFFFF;
                    p++;
                    if (crc != 0 || p < start + header + 2) continue;
                    if (p == tag) { ended = true; break; }
                    int m = (int)Math.Min(16, tag - p);
                    if (r.Peek(next, m) && FlacHeader(next, m, out long then) > 0 && next[1] == b[1] && ((b[1] & 1) != 0 ? then > now : then == now + 1)) { ended = true; break; }
                }
                if (!ended) { start++; gone++; continue; }
                int code = b[2] >> 4, x = 4 + FlacNumberLength(b[4]);        // past the number
                int samples = code == 1 ? 192 : code <= 5 ? 576 << (code - 2) : code == 6 ? b[x] + 1 : code == 7 ? (b[x] << 8 | b[x + 1]) + 1 : 256 << (code - 8);
                if (strategy < 0) { strategy = b[1]; rate = b[2] & 15; depth = b[3] & 14; channels = b[3] >> 4; }
                largest = Math.Max(largest, samples);
                frameAt.Add(start); frameEnd.Add(p); frameHead.Add(header); frameSamples.Add(samples);
                kept += p - start;
                start = p;
            }
            if (frameAt.Count == 0) return null;
            long total = 0;
            foreach (int n in frameSamples) total += n;

            // how fast and how fine, for a beginning made anew: a frame may say "as the beginning says", and then it cannot be made
            int[] rates = { 0, 88200, 176400, 192000, 8000, 16000, 22050, 24000, 32000, 44100, 48000, 96000 };
            int[] depths = { 0, 8, 12, 0, 16, 20, 24, 32 };
            int hz = rate < 12 ? rates[rate] : 0, fine = depths[depth >> 1];
            if (!head && (hz == 0 || fine == 0)) return null;

            if (to.Writing)
            {
                var info = new byte[42];
                if (head)
                {
                    s.Position = 0;
                    ReadUpTo(s, info, 42);
                }
                else
                {
                    info[0] = (byte)'f'; info[1] = (byte)'L'; info[2] = (byte)'a'; info[3] = (byte)'C';
                    info[4] = 0x80;         // the only block
                    info[7] = 34;
                    int least = (strategy & 1) != 0 ? 16 : largest, most = (strategy & 1) != 0 ? 65535 : largest;
                    info[8] = (byte)(least >> 8); info[9] = (byte)least; info[10] = (byte)(most >> 8); info[11] = (byte)most;
                    int ch = channels < 8 ? channels + 1 : 2;
                    info[18] = (byte)(hz >> 12); info[19] = (byte)(hz >> 4);
                    info[20] = (byte)(hz << 4 | (ch - 1) << 1 | (fine - 1) >> 4);
                    info[21] = (byte)((fine - 1) << 4);
                }
                // how many samples there are now; and no check sum of the sound, as it was one of all of it
                info[21] = (byte)(info[21] & 0xF0 | (int)(total >> 32) & 15);
                PutBE32(info, 22, total);
                Array.Clear(info, 26, 16);
                to.Write(info, 0, 42);
                for (int k = 1; k < blockAt.Count; k++)
                {
                    long end = k + 1 < blockAt.Count ? blockAt[k + 1] : sound;
                    s.Position = blockAt[k];
                    ReadUpTo(s, b, 4);
                    if ((b[0] & 0x7F) != 3) { to.Copy(s, blockAt[k], end); continue; }
                    // the table of places to jump to names places that are not there any more: left empty
                    to.Write((byte)(b[0] & 0x80 | 1), b[1], b[2], b[3]);
                    to.Zeros(end - blockAt[k] - 4);
                }
                long count = 0;
                var f = new byte[1 << 16];
                for (int k = 0; k < frameAt.Count; k++)
                {
                    int size = (int)(frameEnd[k] - frameAt[k]), header = frameHead[k];
                    if (f.Length < size + 8) f = new byte[size + 8];
                    s.Position = frameAt[k];
                    ReadUpTo(s, b, 16);
                    int x = 4 + FlacNumberLength(b[4]);     // the old number ends here
                    Buffer.BlockCopy(b, 0, f, 0, 4);
                    int n = 4 + FlacNumber(f, 4, (strategy & 1) != 0 ? count : k);
                    Buffer.BlockCopy(b, x, f, n, header - 1 - x);               // what follows the number in the header
                    n += header - 1 - x;
                    byte crc8 = 0;
                    for (int i = 0; i < n; i++) crc8 = Crc8Table[crc8 ^ f[i]];
                    f[n++] = crc8;
                    s.Position = frameAt[k] + header;
                    ReadInto(s, f, n, size - header - 2);
                    n += size - header - 2;
                    int crc = 0;
                    for (int i = 0; i < n; i++) crc = (crc << 8 ^ Crc16Table[crc >> 8 ^ f[i]]) & 0xFFFF;
                    f[n++] = (byte)(crc >> 8);
                    f[n++] = (byte)crc;
                    to.Write(f, 0, n);
                    count += frameSamples[k];
                }
            }
            return new Left
            {
                Kept = frameAt.Count,
                Share = Percent(kept, kept + gone),
                What = $"FLAC sound: {frameAt.Count:N0} frames are whole, each proven by its check sum - about {Percent(kept, kept + gone)}% of it" + (head ? "" : "; its beginning was made anew from what the frames say"),
            };
        }

        // ------------------------------------------------------------------ Ogg

        /// <summary>
        /// Ogg (Vorbis, Opus ...): pages of at most 64 KB, each with a check sum of all of it.  The pages that are
        /// whole are kept as they are; each carries its number, so a player sees where pages are missing and skips.
        /// The first pages say how the sound is packed: without them nothing plays, and nothing is saved.
        /// </summary>
        static Left Ogg(Stream s, long len, Sink to)
        {
            var r = new Reader(s, 0);
            var page = new byte[27 + 255 + 255 * 255];
            var keep = new List<long>();
            long pages = 0, kept = 0, gone = 0;
            bool sound = false;         // past the pages that say how it is packed
            for (long p = 0; p + 27 <= len;)
            {
                r.Seek(p);
                r.Take(page, 0, 27);
                int size = 0;
                if (At(page, 27, 0, "OggS") && page[4] == 0 && p + 27 + page[26] <= len)
                {
                    int pieces = page[26];
                    size = 27 + pieces;
                    r.Take(page, 27, pieces);
                    for (int i = 0; i < pieces; i++) size += page[27 + i];
                    if (p + size > len) size = 0;
                    else
                    {
                        r.Take(page, 27 + pieces, size - 27 - pieces);
                        uint sum = LE32(page, 22), crc = 0;
                        long granule = LE64(page, 6);
                        page[22] = page[23] = page[24] = page[25] = 0;
                        for (int i = 0; i < size; i++) crc = crc << 8 ^ OggTable[crc >> 24 ^ page[i]];
                        if (crc != sum) size = 0;
                        else if (granule != 0) sound = true;
                    }
                }
                if (size == 0)
                {
                    if (!sound) return null;        // damage before the sound begins: how it is packed is lost
                    p++;
                    gone++;
                    continue;
                }
                if (pages == 0 && (p != 0 || (page[5] & 2) == 0)) return null;
                if (keep.Count > 0 && keep[keep.Count - 1] == p) keep[keep.Count - 1] = p + size;
                else { keep.Add(p); keep.Add(p + size); }
                pages++;
                kept += size;
                p += size;
            }
            if (pages == 0 || !sound) return null;
            for (int k = 0; k < keep.Count; k += 2) to.Copy(s, keep[k], keep[k + 1]);
            return new Left
            {
                Kept = pages,
                Share = Percent(kept, kept + gone),
                What = $"Ogg sound or film: {pages:N0} pages are whole, each proven by its check sum - about {Percent(kept, kept + gone)}% of it",
            };
        }
    }
}
