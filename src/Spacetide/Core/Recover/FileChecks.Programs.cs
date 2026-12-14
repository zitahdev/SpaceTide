using System;
using System.Collections.Generic;
using System.IO;

namespace Spacetide.Core.Recover
{
    // Programs and fonts: Windows programs and libraries (.exe, .dll, .sys ...), TrueType and OpenType fonts.
    public static partial class FileChecks
    {
        // ------------------------------------------------------------------ programs

        /// <summary>
        /// Windows programs and libraries: the header names every section with where it lies and how long it is;
        /// all must lie inside the file.  Many also carry a check sum of the whole
        /// file - every program of Windows itself, drivers, most signed ones - and where that sum is right, every
        /// byte is checked.
        /// </summary>
        static Result Pe(Stream s, byte[] h, int n, long len, out string what)
        {
            const string Name = "program (.exe, .dll ...)";
            what = "";
            int pe = (int)LE32(h, 0x3C);
            var head = new byte[(int)Math.Min(len, 16384)];
            s.Position = 0;
            Need(s, head, head.Length);
            if (pe + 24 + 116 > head.Length) return Result.NoCheck;
            int sections = LE16(head, pe + 6), table = pe + 24 + LE16(head, pe + 20), magic = LE16(head, pe + 24);
            if ((magic != 0x10B && magic != 0x20B) || table + 40 * sections > head.Length) return Result.NoCheck;
            long extent = 0;
            for (int i = 0; i < sections; i++)
            {
                long size = LE32(head, table + i * 40 + 16), at = LE32(head, table + i * 40 + 20);
                if (size > 0 && at > 0) extent = Math.Max(extent, at + size);
            }
            // (Where the header says the signature is, is not gone by: an uninstaller made from its installer still
            // names the installer's, which it does not have.)
            if (extent > len) { what = Name + ": one of its sections lies past the end of the file"; return Result.Broken; }
            uint stated = LE32(head, pe + 88);
            if (stated == 0)
            {
                what = Name + ": every section its header names lies inside the file (it carries no check sum)";
                return Result.Structure;
            }
            // the check sum: the file as numbers of two bytes added up, with the sum's own place counted as zero, plus its length
            var buf = new byte[1 << 16];
            long sum = 0, pos = 0;
            s.Position = 0;
            for (int k; (k = ReadUpTo(s, buf, buf.Length)) > 0; pos += k)
            {
                if (pos == 0) buf[pe + 88] = buf[pe + 89] = buf[pe + 90] = buf[pe + 91] = 0;
                int i = 0;
                for (; i + 1 < k; i += 2) sum += buf[i] | buf[i + 1] << 8;
                if (i < k) sum += buf[i];
                sum = (sum & 0xFFFF) + (sum >> 16);
            }
            sum = (sum & 0xFFFF) + (sum >> 16);
            sum = (sum & 0xFFFF) + (sum >> 16);
            if ((uint)(sum + len) == stated)
            {
                what = Name + ": its own check sum is right over every byte";
                return Result.EveryByte;
            }
            // A sum that does not agree is a maybe, not a no: of the programs that are not Windows' own, about one in
            // five carries a sum that was never right, or was not kept up when something was added to the file
            // (measured: docs/how-it-works.md).
            what = Name + ": its sections lie inside the file, but its check sum does not agree - damaged, or a sum that was never kept up (many programs carry one)";
            return Result.Unsure;
        }

        // ------------------------------------------------------------------ fonts

        /// <summary>
        /// TrueType and OpenType fonts (.ttf, .otf, .ttc): a list of tables, each with where it lies, how long it is
        /// and a check sum of its contents.  Every table is added up again.
        /// </summary>
        static Result Font(Stream s, byte[] h, int n, long len, out string what)
        {
            const string Name = "font";
            var b = new byte[12];
            var fonts = new List<long>();
            what = Name + ": its list of tables is damaged";
            if (At(h, n, 0, "ttcf"))
            {
                // a collection: several fonts that share tables
                long count = BE32(h, 8);
                if (count == 0 || count > 4096 || 12 + 4 * count > len) return Result.Broken;
                var list = new byte[4 * count];
                s.Position = 12;
                Need(s, list, list.Length);
                for (int i = 0; i < count; i++) fonts.Add(BE32(list, i * 4));
            }
            else fonts.Add(0);

            var seen = new HashSet<long>();
            var buf = new byte[64 * 1024];
            long tables = 0, wrong = 0, summed = 12 + 4 * fonts.Count, inTables = 0;
            foreach (long font in fonts)
            {
                if (font + 12 > len) return Result.Broken;
                s.Position = font;
                Need(s, b, 12);
                int count = BE16(b, 4);
                if (count == 0 || count > 512 || font + 12 + 16L * count > len) return Result.Broken;
                var list = new byte[16 * count];
                Need(s, list, list.Length);
                summed += 12 + list.Length;
                for (int i = 0; i < count; i++)
                {
                    uint sum = BE32(list, i * 16 + 4), got = 0;
                    long at = BE32(list, i * 16 + 8), size = BE32(list, i * 16 + 12);
                    if (at + size > len) { what = Name + ": one of its tables lies past the end of the file"; return Result.Broken; }
                    if (!seen.Add(at)) continue;
                    // Tables never share bytes (in a collection fonts share whole tables, each counted once above).
                    // Ones that overlap would have the same bytes added up again and again: a list of 2 million
                    // tables that each run to the end of the file.
                    if ((inTables += size) > len)
                    {
                        what = Name + ": its tables overlap one another, so not every byte was added up";
                        return wrong == 0 ? Result.Structure : Result.Unsure;
                    }
                    // the table as numbers of four bytes added up, the last filled up with zeros; in the "head" table
                    // the place of the whole font's own sum counts as zero
                    bool head = At(list, list.Length, i * 16, "head");
                    s.Position = at;
                    for (long left = size, pos = 0; left > 0;)
                    {
                        int k = (int)Math.Min(left, buf.Length), j = 0;
                        Need(s, buf, k);
                        if (head && pos == 0 && k >= 12) buf[8] = buf[9] = buf[10] = buf[11] = 0;
                        for (; j + 4 <= k; j += 4) got += BE32(buf, j);
                        for (int shift = 24; j < k; j++, shift -= 8) got += (uint)buf[j] << shift;
                        left -= k;
                        pos += k;
                    }
                    tables++;
                    summed += size;
                    if (got != sum) wrong++;
                }
            }
            if (wrong == 0)
            {
                // A stretch of a cluster or more that no table's sum covers (a signature behind the tables, as the
                // fonts of Windows have) could be damaged without it showing.
                long bare = len - summed;
                what = bare < 4096 ? $"{Name}: the check sum of all {tables:N0} tables is right"
                                   : $"{Name}: the check sum of all {tables:N0} tables is right; {bare:N0} bytes besides them (a signature, as a rule) have none";
                return bare < 4096 ? Result.EveryByte : Result.Structure;
            }
            what = $"{Name}: the check sum of {wrong:N0} of its {tables:N0} tables is wrong - damaged, or written by a program that does not keep them";
            return Result.Unsure;
        }

        /// <summary>Web fonts (.woff, .woff2): the header says how long the file is.</summary>
        static Result Woff(byte[] h, int n, long len, out string what)
        {
            bool ok = n >= 12 && BE32(h, 8) == len;
            what = ok ? "web font: as long as its header says" : "web font: its header and its length do not agree";
            return ok ? Result.Structure : Result.Broken;
        }
    }
}
