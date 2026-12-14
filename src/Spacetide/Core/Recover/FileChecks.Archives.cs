using System;
using System.IO;
using System.IO.Compression;

namespace Spacetide.Core.Recover
{
    // Archives and disc images: GZIP, RAR, Windows cabinets, ISO.  (ZIP and 7-Zip are in FileChecks.cs.)
    public static partial class FileChecks
    {
        // ------------------------------------------------------------------ GZIP

        /// <summary>GZIP (.gz, .tgz, .svgz): one packed stream, and at the end a check sum of what it unpacks to and
        /// how long that is.  It is unpacked (a piece at a time, nothing kept) and compared.</summary>
        static Result Gzip(Stream s, long len, out string what)
        {
            const string Name = "GZIP archive";
            var r = new Reader(s, 3);
            int flags = r.Next();
            r.Skip(6);
            if ((flags & 4) != 0)
            {
                int extra = r.Next();
                r.Skip(extra | r.Next() << 8);
            }
            if ((flags & 8) != 0) while (r.Next() != 0) { }     // the name the file had
            if ((flags & 16) != 0) while (r.Next() != 0) { }    // a comment
            if ((flags & 2) != 0) r.Skip(2);
            long data = r.Position, got = 0;
            if (data + 8 > len) { what = Name + ": ends before its contents begin"; return Result.Broken; }
            var buf = new byte[64 * 1024];
            uint crc = 0xFFFFFFFF;
            try
            {
                using (var from = new DeflateStream(new Part(s, data, len - 8 - data), CompressionMode.Decompress))
                    for (int k; (k = from.Read(buf, 0, buf.Length)) > 0; got += k) crc = Crc(crc, buf, 0, k);
            }
            catch (InvalidDataException) { what = Name + ": does not unpack"; return Result.Broken; }
            s.Position = len - 8;
            Need(s, buf, 8);
            if (~crc == LE32(buf, 0) && (uint)got == LE32(buf, 4))
            {
                what = Name + ": unpacks to the check sum at its end";
                return Result.EveryByte;
            }
            // (.NET stops at the end of the first packed stream and does not say where that was)
            what = Name + ": unpacks, but not to the check sum at its end - damaged, or several archives in a row";
            return Result.Unsure;
        }

        // ------------------------------------------------------------------ RAR

        /// <summary>A number as RAR 5 writes it: seven bits a byte, the lowest first.</summary>
        static long RarNumber(byte[] b, ref int at, int end)
        {
            long v = 0;
            for (int shift = 0; shift < 63; shift += 7)
            {
                if (at >= end) throw new Malformed();
                int x = b[at++];
                v |= (long)(x & 0x7F) << shift;
                if ((x & 0x80) == 0) return v;
            }
            throw new Malformed();
        }

        /// <summary>
        /// RAR: blocks one after another - the archive's header, one block per file with its packed contents behind
        /// it, an end block.  Every block's header has a check sum of its own and says how long the block is; the
        /// blocks must add up from the first to the end block.  The packed contents cannot be unpacked here, so
        /// their own check sums are not looked at.
        /// </summary>
        static Result Rar(Stream s, byte[] h, int n, long len, Blanks blank, out string what)
        {
            const string Name = "RAR archive";
            what = "";
            bool five = n >= 8 && h[6] == 1 && h[7] == 0;
            if (!five && !(n >= 7 && h[6] == 0)) return Result.NoCheck;
            var r = new Reader(s, five ? 8 : 7);
            var head = new byte[4096];
            long blocks = 0, holes = 0;
            bool ended = false;
            while (!ended && len - r.Position >= 7)
            {
                long at = r.Position, data = 0;
                int size, from;
                uint sum;
                if (five)
                {
                    r.Take(head, 0, 4);
                    sum = LE32(head, 0);
                    int lengthBytes = 0;
                    do head[lengthBytes] = (byte)r.Next(); while ((head[lengthBytes++] & 0x80) != 0 && lengthBytes < 3);
                    int p = 0;
                    size = (int)RarNumber(head, ref p, lengthBytes);
                    from = lengthBytes;
                    if (size < 2 || size > 2 << 20 || r.Position + size > len) { what = $"{Name}: block {blocks + 1:N0} does not fit in the file"; return Result.Broken; }
                    if (from + size > head.Length) Array.Resize(ref head, from + size);
                    r.Take(head, from, size);
                    if (~Crc(0xFFFFFFFF, head, 0, from + size) != sum) { what = $"{Name}: the check sum of block {blocks + 1:N0} is wrong"; return Result.Broken; }
                    p = from;
                    long type = RarNumber(head, ref p, from + size), flags = RarNumber(head, ref p, from + size);
                    if ((flags & 1) != 0) RarNumber(head, ref p, from + size);
                    if ((flags & 2) != 0) data = RarNumber(head, ref p, from + size);
                    ended = type == 5;
                }
                else
                {
                    r.Take(head, 0, 7);
                    int type = head[2], flags = LE16(head, 3);
                    size = LE16(head, 5);
                    if (type < 0x72 || type > 0x7B || size < 7 || at + size > len) { what = $"{Name}: something else where block {blocks + 1:N0} should begin"; return Result.Broken; }
                    if (size > head.Length) Array.Resize(ref head, size);
                    r.Take(head, 7, size - 7);
                    // (the sum is the low half of a CRC-32 over the header after it; of the older kinds of block only part is summed)
                    bool summed = type == 0x73 || type == 0x74 || type == 0x7A || type == 0x7B;
                    if (summed && (ushort)~Crc(0xFFFFFFFF, head, 2, size - 2) != LE16(head, 0)) { what = $"{Name}: the check sum of block {blocks + 1:N0} is wrong"; return Result.Broken; }
                    if (type == 0x73 && (flags & 0x80) != 0)
                    {
                        what = Name + ": its list of files is encrypted, so only its beginning could be looked at";
                        return Result.Unsure;
                    }
                    if ((flags & 0x8000) != 0 && size >= 11) data = LE32(head, 7);
                    if ((type == 0x74 || type == 0x7A) && (flags & 0x100) != 0 && size >= 36) data |= (long)LE32(head, 32) << 32;
                    ended = type == 0x7B;
                }
                if (data < 0 || r.Position + data > len) { what = $"{Name}: block {blocks + 1:N0} runs past the end of the file"; return Result.Broken; }
                if (blank != null) holes += blank.In(r.Position, r.Position + data);
                r.Skip(data);
                blocks++;
            }
            // RAR 5 always ends with an end block; older versions may simply stop after the last file
            if (five && !ended) { what = Name + ": its end is missing"; return Result.Broken; }
            if (!ended && r.Position != len) { what = Name + ": its blocks do not add up to the file's length"; return Result.Broken; }
            what = $"{Name}: all {blocks:N0} blocks add up, each header with the right check sum (the packed files themselves are not unpacked)";
            if (holes == 0) return Result.Structure;
            what = $"{Name}: its blocks add up, but {holes:N0} clusters of its packed files are blank: erased, or blank of their own";
            return Result.Unsure;
        }

        // ------------------------------------------------------------------ Windows cabinet

        /// <summary>The check sum of a cabinet: its bytes four at a time, turned into each other.</summary>
        static uint CabSum(byte[] b, int at, int n, uint seed)
        {
            uint sum = seed;
            int i = at, end = at + n;
            for (; i + 4 <= end; i += 4) sum ^= LE32(b, i);
            uint last = 0;
            switch (end - i)
            {
                case 3: last |= (uint)b[i++] << 16; goto case 2;
                case 2: last |= (uint)b[i++] << 8; goto case 1;
                case 1: last |= b[i]; break;
            }
            return sum ^ last;
        }

        /// <summary>
        /// Windows cabinet (.cab, .msu): the header says how long the file is and where each folder's packed data
        /// begins; the data lies in blocks of at most 32 KB, each with a check sum of its own.
        /// </summary>
        static Result Cab(Stream s, long len, out string what)
        {
            const string Name = "cabinet archive";
            var r = new Reader(s, 0);
            var b = new byte[40];
            r.Take(b, 0, 36);
            long total = LE32(b, 8);
            int folders = LE16(b, 26), flags = LE16(b, 30), folderExtra = 0, blockExtra = 0;
            if (total > len || total < 36) { what = Name + ": says it is longer than what is there"; return Result.Broken; }
            if ((flags & 4) != 0)
            {
                r.Take(b, 0, 4);
                folderExtra = b[2];
                blockExtra = b[3];
                r.Skip(LE16(b, 0));
            }
            // the names of the cabinet before and after this one, where it is one of a set
            for (int i = 0; i < ((flags & 1) != 0 ? 2 : 0) + ((flags & 2) != 0 ? 2 : 0); i++) while (r.Next() != 0) { }
            long list = r.Position, blocks = 0, unsummed = 0, summed = 0;
            var block = new byte[8 + 255 + 65536];
            for (int f = 0; f < folders; f++)
            {
                r.Seek(list + f * (8L + folderExtra));
                r.Take(b, 0, 8);
                long at = LE32(b, 0);
                int count = LE16(b, 4);
                for (int k = 0; k < count; k++, blocks++)
                {
                    if (at + 8 + blockExtra > total) { what = $"{Name}: block {blocks + 1:N0} lies past its end"; return Result.Broken; }
                    r.Seek(at);
                    r.Take(block, 0, 8 + blockExtra);
                    int size = LE16(block, 4);
                    if (at + 8 + blockExtra + size > total) { what = $"{Name}: block {blocks + 1:N0} lies past its end"; return Result.Broken; }
                    // blocks of a cabinet never share bytes: more of them than it is long is a damaged list, and one
                    // that sent every folder through the same blocks would have them read billions of times
                    if (summed + 8 + blockExtra + size > total) { what = $"{Name}: its folders name the same blocks more than once"; return Result.Broken; }
                    r.Take(block, 8 + blockExtra, size);
                    uint sum = LE32(block, 0);
                    if (sum == 0) unsummed++;
                    else if (CabSum(block, 4, 4 + blockExtra, CabSum(block, 8 + blockExtra, size, 0)) != sum) { what = $"{Name}: the check sum of block {blocks + 1:N0} is wrong"; return Result.Broken; }
                    at += 8 + blockExtra + size;
                    summed += 8 + blockExtra + size;
                }
            }
            if (unsummed > 0 || blocks == 0)
            {
                what = $"{Name}: all {blocks:N0} blocks are where its header says ({unsummed:N0} of them carry no check sum)";
                return Result.Structure;
            }
            // What the blocks' sums do not cover - the list of file names, a signature behind the cabinet - could be
            // damaged without it showing, once it is a cluster or more.
            long bare = len - summed;
            what = bare < 4096 ? $"{Name}: the check sum of all {blocks:N0} blocks is right"
                               : $"{Name}: the check sum of all {blocks:N0} blocks is right; {bare:N0} bytes besides them (its list of files, a signature) have none";
            return bare < 4096 ? Result.EveryByte : Result.Structure;
        }

        // ------------------------------------------------------------------ ISO disc image

        /// <summary>Disc image (.iso): the description of the disc, 32 KB in, says how many blocks of what size it has.
        /// Much of a disc is blank by nature, so its length is all there is to go by.</summary>
        static Result Iso(Stream s, long len, out string what)
        {
            what = "";
            if (len < 0x8800) return Result.NoCheck;
            var b = new byte[2048];
            s.Position = 0x8000;
            Need(s, b, b.Length);
            if (b[0] != 1 || !At(b, b.Length, 1, "CD001")) return Result.NoCheck;
            long size = (long)LE32(b, 80) * LE16(b, 128);
            if (size > len) { what = "disc image (ISO): says it is longer than what is there"; return Result.Broken; }
            if (len - size > 1 << 20) return Result.NoCheck;    // more behind it than a disc's run-out: a kind not known here
            what = "disc image (ISO): as long as its header says";
            return Result.Structure;
        }
    }
}
