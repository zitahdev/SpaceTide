using System;
using System.IO;

namespace Spacetide.Core.Recover
{
    // Sound: MP3 and AAC (frames one after another), FLAC and Ogg (with check sums), AIFF and MIDI (chunks).
    public static partial class FileChecks
    {
        // ------------------------------------------------------------------ MP3, AAC

        static readonly int[] MpegRates = { 44100, 48000, 32000 };
        // kilobits a second by the header's four bits: MPEG 1 layers I, II, III; MPEG 2 layer I, and layers II and III
        static readonly int[][] MpegKbps =
        {
            new[] { 0, 32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448 },
            new[] { 0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384 },
            new[] { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 },
            new[] { 0, 32, 48, 56, 64, 80, 96, 112, 128, 144, 160, 176, 192, 224, 256 },
            new[] { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160 },
        };

        /// <summary>How long the MP3 frame is that begins with these bytes (0: none begins so; -1: one of a rare
        /// kind that does not say), and in <paramref name="key"/> what all frames of one file have in common.</summary>
        internal static int MpegFrame(byte[] b, out int key)
        {
            key = 0;
            if (b[0] != 0xFF || (b[1] & 0xE0) != 0xE0) return 0;
            int version = (b[1] >> 3) & 3, layer = (b[1] >> 1) & 3, rateBits = (b[2] >> 2) & 3, kbpsBits = b[2] >> 4, pad = (b[2] >> 1) & 1;
            if (version == 1 || layer == 0 || rateBits == 3 || kbpsBits == 15) return 0;
            if (kbpsBits == 0) return -1;
            int rate = MpegRates[rateBits] >> (version == 3 ? 0 : version == 2 ? 1 : 2);
            int kbps = MpegKbps[version == 3 ? 3 - layer : layer == 3 ? 3 : 4][kbpsBits];
            key = version << 4 | layer << 2 | rateBits;
            if (layer == 3) return (12000 * kbps / rate + pad) * 4;                 // layer I
            return (layer == 1 && version != 3 ? 72000 : 144000) * kbps / rate + pad;
        }

        /// <summary>The same for AAC as it is kept in a file of its own (.aac).</summary>
        internal static int AacFrame(byte[] b, out int key)
        {
            key = b[1] << 8 | (b[2] & 0xFC);
            if (b[0] != 0xFF || (b[1] & 0xF6) != 0xF0) return 0;
            int size = (b[3] & 3) << 11 | b[4] << 3 | b[5] >> 5;
            return size >= 7 ? size : 0;
        }

        /// <summary>Whether what follows the sound from <paramref name="at"/> is a tag (title, artist, cover) as
        /// music programs put at the end.</summary>
        internal static bool TagAt(Reader r, long at, long len)
        {
            var b = new byte[12];
            int n = (int)Math.Min(b.Length, len - at);
            r.Seek(at);
            r.Take(b, 0, n);
            return (At(b, n, 0, "TAG") && (len - at == 128 || b[3] == '+')) || At(b, n, 0, "APETAGEX") || At(b, n, 0, "LYRICSBEGIN") || At(b, n, 0, "ID3") || At(b, n, 0, "3DI");
        }

        /// <summary>
        /// MP3 and AAC sound: nothing but frames of a few hundred bytes, each beginning with a mark that also says
        /// how long the frame is.  Every frame must begin where the one before ends, from the first to the end of
        /// the file (or the tag at its end).  There are no check sums, but a stretch written over by anything else
        /// breaks the chain.  <paramref name="named"/>: the name says it is such sound.
        /// </summary>
        static Result Frames(Stream s, long len, long from, bool named, out string what)
        {
            var r = new Reader(s, from);
            var b = new byte[6];
            long frames = 0, pos = from;
            int key = -1;
            bool aac = false;
            what = "";
            while (len - pos >= 6)
            {
                r.Seek(pos);
                r.Take(b, 0, 6);
                if (frames == 0) aac = b[0] == 0xFF && (b[1] & 0xF6) == 0xF0;
                int k;
                int size = aac ? AacFrame(b, out k) : MpegFrame(b, out k);
                if (size < 0 && frames == 0) return Result.NoCheck;
                if (size <= 0 || (key >= 0 && k != key))
                {
                    if (frames > 0 && TagAt(r, pos, len)) break;
                    if (frames == 0 && !named) return Result.NoCheck;
                    what = frames == 0 ? "sound (MP3 or AAC): no sound where it should begin" : $"{(aac ? "AAC" : "MP3")} sound: something else where frame {frames + 1:N0} should begin";
                    return Result.Broken;
                }
                key = k;
                frames++;
                pos += size;
            }
            if (frames == 0) return Result.NoCheck;
            what = $"{(aac ? "AAC" : "MP3")} sound: all {frames:N0} frames follow one another to the end";
            return Result.Structure;
        }

        // ------------------------------------------------------------------ FLAC

        internal static readonly byte[] Crc8Table = MakeCrc8();
        internal static readonly ushort[] Crc16Table = MakeCrc16();

        static byte[] MakeCrc8()
        {
            var t = new byte[256];
            for (int i = 0; i < 256; i++)
            {
                int c = i;
                for (int k = 0; k < 8; k++) c = (c & 0x80) != 0 ? (c << 1) ^ 0x07 : c << 1;
                t[i] = (byte)c;
            }
            return t;
        }

        static ushort[] MakeCrc16()
        {
            var t = new ushort[256];
            for (int i = 0; i < 256; i++)
            {
                int c = i << 8;
                for (int k = 0; k < 8; k++) c = (c & 0x8000) != 0 ? (c << 1) ^ 0x8005 : c << 1;
                t[i] = (ushort)c;
            }
            return t;
        }

        /// <summary>How long the header of the FLAC frame is that begins with these <paramref name="n"/> bytes (0:
        /// none begins so), and the number it gives itself.  The header has a check sum of its own.</summary>
        internal static int FlacHeader(byte[] b, int n, out long number)
        {
            number = -1;
            if (n < 6 || b[0] != 0xFF || (b[1] & 0xFE) != 0xF8) return 0;
            int block = b[2] >> 4, rate = b[2] & 15, channels = b[3] >> 4, bits = (b[3] >> 1) & 7;
            if (block == 0 || rate == 15 || channels > 10 || bits == 3 || (b[3] & 1) != 0) return 0;
            int x = b[4], more = x < 0x80 ? 0 : x < 0xC0 ? -1 : x < 0xE0 ? 1 : x < 0xF0 ? 2 : x < 0xF8 ? 3 : x < 0xFC ? 4 : x < 0xFE ? 5 : x == 0xFE ? 6 : -1;
            if (more < 0) return 0;
            long v = more == 0 ? x : x & (0x7F >> (more + 1));
            int at = 5;
            for (int i = 0; i < more; i++, at++)
            {
                if (at >= n || (b[at] & 0xC0) != 0x80) return 0;
                v = v << 6 | (uint)(b[at] & 0x3F);
            }
            at += block == 6 ? 1 : block == 7 ? 2 : 0;
            at += rate == 12 ? 1 : rate == 13 || rate == 14 ? 2 : 0;
            if (at >= n) return 0;
            byte crc = 0;
            for (int i = 0; i < at; i++) crc = Crc8Table[crc ^ b[i]];
            if (crc != b[at]) return 0;
            number = v;
            return at + 1;
        }

        /// <summary>
        /// Where the FLAC frame that begins at <paramref name="start"/> ends, found by going through it the way a
        /// player does: for every channel a small header, then the samples as they are packed, to the last bit; then
        /// the frame's check sum, which must come out.  0 when it is no whole frame.  (A frame does not say how long
        /// it is.  Where another frame follows, that one's beginning shows it; the last frame of a file has nothing
        /// after it, and this is how its end is known.)  <paramref name="streamBits"/>: bits a sample, as the
        /// beginning of the file gives it, for a frame that says "as the file says".
        /// </summary>
        internal static long FlacFrameEnd(Reader r, long start, int header, byte[] head, int streamBits)
        {
            int code = head[2] >> 4, x = 4 + (head[4] < 0x80 ? 1 : head[4] < 0xE0 ? 2 : head[4] < 0xF0 ? 3 : head[4] < 0xF8 ? 4 : head[4] < 0xFC ? 5 : head[4] < 0xFE ? 6 : 7);
            int block = code == 1 ? 192 : code <= 5 ? 576 << (code - 2) : code == 6 ? head[x] + 1 : code == 7 ? (head[x] << 8 | head[x + 1]) + 1 : 256 << (code - 8);
            int[] sizes = { streamBits, 8, 12, 0, 16, 20, 24, 32 };
            int bits = sizes[(head[3] >> 1) & 7], channels = head[3] >> 4;
            if (bits == 0 || code == 0) return 0;
            r.Seek(start + header);
            uint buf = 0;
            int have = 0;
            long Take(int n)        // the next n bits (up to 32), the first one highest
            {
                long v = 0;
                while (n > 0)
                {
                    if (have == 0) { buf = (uint)r.Next(); have = 8; }
                    int k = Math.Min(n, have);
                    v = v << k | (buf >> (have - k)) & ((1u << k) - 1);
                    have -= k;
                    n -= k;
                }
                return v;
            }
            for (int ch = 0, count = channels < 8 ? channels + 1 : 2; ch < count; ch++)
            {
                // (in the three ways of packing two channels as one and their difference, the difference has a bit more)
                int size = bits + ((channels == 8 && ch == 1) || (channels == 9 && ch == 0) || (channels == 10 && ch == 1) ? 1 : 0);
                if (Take(1) != 0) return 0;
                int type = (int)Take(6);
                if (Take(1) != 0)
                {
                    int wasted = 1;
                    while (Take(1) == 0) if (++wasted > 32) return 0;
                    size -= wasted;
                }
                if (size <= 0) return 0;
                int order;
                if (type == 0) { Take(Math.Min(size, 32)); if (size > 32) Take(size - 32); continue; }      // one value for the whole block
                if (type == 1) { for (long left = (long)block * size; left > 0; left -= 32) Take((int)Math.Min(32, left)); continue; }    // samples as they are
                if (type >= 8 && type <= 12) order = type - 8;
                else if (type >= 32) order = type - 31;
                else return 0;
                if (order > block) return 0;
                for (int i = 0; i < order; i++) { Take(Math.Min(size, 32)); if (size > 32) Take(size - 32); }
                if (type >= 32)
                {
                    int precision = (int)Take(4) + 1;
                    if (precision == 16) return 0;
                    Take(5);
                    for (int i = 0; i < order; i++) Take(precision);
                }
                // what is left of each sample after it was guessed from the ones before: small numbers, packed as "so many zeros, a one, a few bits"
                int method = (int)Take(2);
                if (method > 1) return 0;
                int parts = 1 << (int)Take(4), width = method == 0 ? 4 : 5;
                if (block % parts != 0 || block / parts < order) return 0;
                for (int p = 0; p < parts; p++)
                {
                    int n = block / parts - (p == 0 ? order : 0), param = (int)Take(width);
                    if (param == (1 << width) - 1)
                    {
                        int raw = (int)Take(5);
                        for (long left = (long)n * raw; left > 0; left -= 32) Take((int)Math.Min(32, left));
                        continue;
                    }
                    for (int i = 0; i < n; i++)
                    {
                        for (int zeros = 0; Take(1) == 0;) if (++zeros > 1 << 24) return 0;
                        if (param > 0) Take(param);
                    }
                }
            }
            long end = r.Position + 2;      // (what is left of the last byte is filling; then the frame's check sum)
            if (end > r.Length) return 0;
            r.Seek(start);
            int crc = 0;
            for (long p = start; p < end; p++) crc = (crc << 8 ^ Crc16Table[crc >> 8 ^ r.Next()]) & 0xFFFF;
            return crc == 0 ? end : 0;
        }

        /// <summary>
        /// FLAC sound: a header of blocks that each say their length, then frames - and every frame ends with a check
        /// sum of all of it.  A frame does not say how long it is, so its end is found the way players find it: where
        /// the running check sum comes out and the next frame begins, with the next number.
        /// </summary>
        static Result Flac(Stream s, long len, long from, out string what)
        {
            var r = new Reader(s, from + 4);
            var b = new byte[18];
            var next = new byte[16];
            long unchecked_ = 0, samples = 0, each = 0;
            for (bool last = false, first = true; !last; first = false)
            {
                r.Take(b, 0, 4);
                int type = b[0] & 0x7F;
                long size = b[1] << 16 | b[2] << 8 | b[3];
                last = (b[0] & 0x80) != 0;
                if (type == 127 || r.Position + size > len) { what = "FLAC sound: the blocks at its beginning do not add up"; return Result.Broken; }
                if (type == 2 || type == 6) unchecked_ += size;         // a program's own data; a cover picture
                if (first && type == 0 && size >= 18)
                {
                    // the description of the sound: how many samples a frame holds (when all hold the same), and how many there are in all
                    r.Take(b, 0, 18);
                    if (b[0] == b[2] && b[1] == b[3]) each = b[0] << 8 | b[1];
                    samples = (long)(b[13] & 15) << 32 | BE32(b, 14);
                    size -= 18;
                }
                r.Skip(size);
            }
            long sound = r.Position, end = len, frames = 0, number = -1;
            if (end - sound >= 128 && TagAt(r, end - 128, end)) end -= 128;
            int strategy = -1;
            for (long start = sound; start < end;)
            {
                int n = (int)Math.Min(16, end - start);
                r.Seek(start);
                r.Take(b, 0, n);
                int header = FlacHeader(b, n, out long now);
                bool counted = strategy < 0 || (b[1] == strategy && ((strategy & 1) != 0 ? now > number : now == number + 1));
                if (header == 0 || !counted) { what = $"FLAC sound: something else where frame {frames + 1:N0} should begin"; return Result.Broken; }
                strategy = b[1];
                number = now;
                r.Seek(start);
                int crc = 0;
                long p = start;
                bool ended = false;
                while (p < end)
                {
                    crc = (crc << 8 ^ Crc16Table[crc >> 8 ^ r.Next()]) & 0xFFFF;
                    p++;
                    if (crc != 0 || p < start + header + 2) continue;
                    if (p == end) { ended = true; break; }
                    int m = (int)Math.Min(16, end - p);
                    if (r.Peek(next, m) && FlacHeader(next, m, out long then) > 0 && next[1] == strategy && ((strategy & 1) != 0 ? then > now : then == now + 1)) { ended = true; break; }
                }
                if (!ended) { what = $"FLAC sound: the check sum of frame {frames + 1:N0} is wrong"; return Result.Broken; }
                frames++;
                start = p;
            }
            if (frames == 0) { what = "FLAC sound: no sound in it"; return Result.Broken; }
            // Frames that each number themselves, each with as many samples as the last: then the file's own count
            // of its samples says how many frames there must be.  Fewer: it stops before its sound does.
            if (each > 0 && samples > 0 && (strategy & 1) == 0 && frames < (samples + each - 1) / each)
            {
                what = $"FLAC sound: the check sum of its {frames:N0} frames is right, but it says it has {(samples + each - 1) / each:N0} - it is cut short";
                return Result.Broken;
            }
            what = unchecked_ == 0 ? $"FLAC sound: the check sum of all {frames:N0} frames is right"
                                   : $"FLAC sound: the check sum of all {frames:N0} frames is right; the picture or notes in front of them have none";
            return unchecked_ == 0 ? Result.EveryByte : Result.Structure;
        }

        // ------------------------------------------------------------------ Ogg (Vorbis, Opus, Theora ...)

        internal static readonly uint[] OggTable = MakeOggTable();

        static uint[] MakeOggTable()
        {
            var t = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i << 24;
                for (int k = 0; k < 8; k++) c = (c & 0x80000000) != 0 ? (c << 1) ^ 0x04C11DB7 : c << 1;
                t[i] = c;
            }
            return t;
        }

        /// <summary>Ogg (.ogg, .opus, .oga, .ogv): pages of at most 64 KB, each with a check sum of all of it.</summary>
        static Result Ogg(Stream s, long len, out string what)
        {
            var r = new Reader(s, 0);
            var page = new byte[27 + 255 + 255 * 255];
            long pages = 0;
            while (r.Position < len)
            {
                if (len - r.Position < 27) { what = "Ogg sound or film: ends in the middle of a page"; return Result.Broken; }
                r.Take(page, 0, 27);
                if (!At(page, 27, 0, "OggS") || page[4] != 0) { what = $"Ogg sound or film: something else where page {pages + 1:N0} should begin"; return Result.Broken; }
                int pieces = page[26], size = 27 + pieces;
                r.Take(page, 27, pieces);
                for (int i = 0; i < pieces; i++) size += page[27 + i];
                r.Take(page, 27 + pieces, size - 27 - pieces);
                uint sum = LE32(page, 22), crc = 0;
                page[22] = page[23] = page[24] = page[25] = 0;
                for (int i = 0; i < size; i++) crc = crc << 8 ^ OggTable[crc >> 24 ^ page[i]];
                if (crc != sum) { what = $"Ogg sound or film: the check sum of page {pages + 1:N0} is wrong"; return Result.Broken; }
                pages++;
            }
            what = $"Ogg sound or film: the check sum of all {pages:N0} pages is right";
            return Result.EveryByte;
        }

        // ------------------------------------------------------------------ AIFF, MIDI

        /// <summary>AIFF sound, and the other files built the same way (IFF pictures, DjVu documents): one container
        /// that says its length, made of chunks that each say theirs.</summary>
        static Result Iff(Stream s, long len, int at, out string what)
        {
            var b = new byte[12];
            s.Position = at;
            Need(s, b, 12);
            long end = at + 8 + (long)BE32(b, 4);
            if (end > len) { what = "sound, picture or document (IFF): says it is longer than what is there"; return Result.Broken; }
            for (long p = at + 12; p + 8 <= end;)
            {
                s.Position = p;
                Need(s, b, 8);
                long size = BE32(b, 4);
                p += 8 + size + (size & 1);
                if (p > end + 1) { what = "sound, picture or document (IFF): its chunks do not add up"; return Result.Broken; }
            }
            what = "sound, picture or document (IFF): its chunks add up to the length it says";
            return Result.Structure;
        }

        /// <summary>MIDI music: a header that says how many tracks follow, and each track says its length.</summary>
        static Result Midi(Stream s, byte[] h, int n, long len, out string what)
        {
            what = "MIDI music: its tracks do not add up";
            if (n < 14) return Result.Broken;
            long pos = 8 + (long)BE32(h, 4);
            int tracks = BE16(h, 10);
            var b = new byte[8];
            for (int i = 0; i < tracks; i++)
            {
                if (pos + 8 > len) return Result.Broken;
                s.Position = pos;
                Need(s, b, 8);
                if (!At(b, 8, 0, "MTrk")) return Result.Broken;
                pos += 8 + (long)BE32(b, 4);
            }
            if (pos > len) return Result.Broken;
            what = $"MIDI music: all {tracks:N0} tracks are there";
            return Result.Structure;
        }
    }
}
