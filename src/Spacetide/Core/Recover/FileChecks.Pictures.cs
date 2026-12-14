using System;
using System.Collections.Generic;
using System.IO;

namespace Spacetide.Core.Recover
{
    // Pictures: TIFF and the raw files of cameras built on it, icons, Photoshop.
    // (PNG, JPEG, GIF and BMP are in FileChecks.cs; WebP is a RIFF file, HEIC and AVIF are of the MP4 family.)
    public static partial class FileChecks
    {
        // ------------------------------------------------------------------ TIFF, DNG, CR2, NEF, ARW ...

        /// <summary>How many bytes one value of a TIFF field of this type takes (0: a type not known here).</summary>
        internal static int TiffUnit(int type)
        {
            switch (type)
            {
                case 1: case 2: case 6: case 7: return 1;
                case 3: case 8: return 2;
                case 4: case 9: case 11: case 13: return 4;
                case 5: case 10: case 12: return 8;
                default: return 0;
            }
        }

        /// <summary>
        /// TIFF, and the raw files most cameras write (.dng, .cr2, .nef, .arw, .orf, .pef, .rw2 ...): lists of
        /// fields, each list pointing at the next, and the fields pointing at the picture's strips or tiles.  Every
        /// list, every value and every strip must lie inside the file.  The picture data itself has no check sum.
        /// </summary>
        static Result Tiff(Stream s, byte[] h, int n, long len, Blanks blank, out string what)
        {
            const string Name = "picture (TIFF, or a camera's raw file)";
            bool big = h[0] == 'M';
            int U16(byte[] b, int at) => big ? BE16(b, at) : LE16(b, at);
            long U32(byte[] b, int at) => big ? BE32(b, at) : LE32(b, at);

            // the values of one field: the places or lengths of strips, or where further lists are.  All the lists
            // together name at most 16 million (a picture of 100,000 x 100,000 dots in tiles names 300,000): a list
            // that names a million 65,535 times is damaged, and would have gigabytes read and held.
            long named = 0;
            bool tooMany = false;
            long[] Values(int type, long count, long at)
            {
                int unit = TiffUnit(type);
                if ((unit != 2 && unit != 4) || count <= 0 || count > 1 << 20 || at + count * unit > len) return null;
                if ((named += count) > 1 << 24) { tooMany = true; return null; }
                var raw = new byte[count * unit];
                s.Position = at;
                Need(s, raw, raw.Length);
                var v = new long[count];
                for (int i = 0; i < count; i++) v[i] = unit == 2 ? U16(raw, i * 2) : U32(raw, i * 4);
                return v;
            }

            var todo = new Queue<long>();
            var seen = new HashSet<long>();
            todo.Enqueue(U32(h, 4));
            var two = new byte[2];
            long parts = 0, holes = 0;
            while (todo.Count > 0 && seen.Count < 4096)
            {
                long list = todo.Dequeue();
                if (list == 0 || !seen.Add(list)) continue;
                if (list + 2 > len) { what = Name + ": one of its lists lies past the end of the file"; return Result.Broken; }
                s.Position = list;
                Need(s, two, 2);
                int fields = U16(two, 0);
                if (fields == 0) { what = Name + ": one of its lists is blank"; return Result.Broken; }
                if (list + 2 + 12L * fields > len) { what = Name + ": one of its lists lies past the end of the file"; return Result.Broken; }
                var table = new byte[12 * fields + 4];
                Need(s, table, (int)Math.Min(table.Length, len - list - 2));    // (the pointer to the next list may be missing at the very end)
                long[][] places = new long[3][], sizes = new long[3][];
                bool packed = false;
                for (int i = 0; i < fields; i++)
                {
                    int e = i * 12, tag = U16(table, e), type = U16(table, e + 2), unit = TiffUnit(type);
                    long count = U32(table, e + 4), bytes = count * unit;
                    long at = bytes <= 4 ? list + 2 + e + 8 : U32(table, e + 8);
                    if (unit > 0 && at + bytes > len) { what = Name + ": something one of its lists names lies past the end of the file"; return Result.Broken; }
                    switch (tag)
                    {
                        case 0x103: packed = unit == 2 && U16(table, e + 8) != 1; break;
                        case 0x111: places[0] = Values(type, count, at); break;
                        case 0x117: sizes[0] = Values(type, count, at); break;
                        case 0x144: places[1] = Values(type, count, at); break;
                        case 0x145: sizes[1] = Values(type, count, at); break;
                        case 0x201: places[2] = Values(type, count, at); break;
                        case 0x202: sizes[2] = Values(type, count, at); break;
                        case 0x14A: case 0x8769:
                            // (no more lists waiting than are ever looked at)
                            foreach (long further in Values(type, count, at) ?? new long[0]) if (todo.Count < 4096) todo.Enqueue(further);
                            break;
                    }
                    if (tooMany) { what = Name + ": its lists name more parts than any picture has"; return Result.Broken; }
                }
                for (int k = 0; k < 3; k++)
                {
                    if (places[k] == null || sizes[k] == null || places[k].Length != sizes[k].Length) continue;
                    for (int i = 0; i < places[k].Length; i++, parts++)
                    {
                        if (places[k][i] < 8 || places[k][i] + sizes[k][i] > len) { what = Name + ": part of the picture is not where a picture can be"; return Result.Broken; }
                        if (blank != null && (packed || k == 2)) holes += blank.In(places[k][i], places[k][i] + sizes[k][i]);
                    }
                }
                todo.Enqueue(U32(table, 12 * fields));
            }
            if (seen.Count == 0) { what = Name + ": it has no list of what is in it"; return Result.Broken; }
            what = $"{Name}: its lists and the {parts:N0} parts of the picture they name all lie inside the file";
            if (holes == 0) return Result.Structure;
            what = $"{Name}: all it names lies inside the file, but {holes:N0} clusters of the packed picture are blank: erased, or blank of its own";
            return Result.Unsure;
        }

        // ------------------------------------------------------------------ icons and cursors

        /// <summary>Icons and cursors (.ico, .cur): a list of pictures with where each lies and how long it is; each
        /// must be there and begin as a picture does.</summary>
        static Result Ico(Stream s, byte[] h, int n, long len, out string what)
        {
            what = "icon: its list of pictures is damaged";
            int count = LE16(h, 4);
            if (count == 0 || 6 + 16L * count > len) return Result.Broken;
            var list = new byte[16 * count];
            var four = new byte[4];
            s.Position = 6;
            Need(s, list, list.Length);
            for (int i = 0; i < count; i++)
            {
                long size = LE32(list, i * 16 + 8), at = LE32(list, i * 16 + 12);
                if (at < 6 + list.Length || size < 4 || at + size > len) { what = "icon: one of its pictures lies past the end of the file"; return Result.Broken; }
                s.Position = at;
                Need(s, four, 4);
                bool picture = LE32(four, 0) == 40 || LE32(four, 0) == 124 || LE32(four, 0) == 108 || (four[0] == 0x89 && four[1] == 'P' && four[2] == 'N' && four[3] == 'G');
                if (!picture) { what = $"icon: picture {i + 1:N0} does not begin as a picture does"; return Result.Broken; }
            }
            what = $"icon: all {count:N0} pictures in it are where its list says";
            return Result.Structure;
        }

        // ------------------------------------------------------------------ Photoshop

        /// <summary>Photoshop (.psd, .psb): a header with the picture's measures, three sections that each say their
        /// length, and the picture itself - plain, or packed row by row with a list of every row's length.</summary>
        static Result Psd(Stream s, byte[] h, int n, long len, out string what)
        {
            const string Name = "Photoshop picture";
            what = Name + ": its sections do not add up to the file's length";
            if (n < 26) return Result.Broken;
            bool large = BE16(h, 4) == 2;
            long channels = BE16(h, 12), height = BE32(h, 14), width = BE32(h, 18), depth = BE16(h, 22), pos = 26;
            var b = new byte[8];
            for (int i = 0; i < 3; i++)
            {
                int field = i == 2 && large ? 8 : 4;
                if (pos + field > len) return Result.Broken;
                s.Position = pos;
                Need(s, b, field);
                pos += field + (field == 8 ? BE64(b, 0) : BE32(b, 0));
                if (pos > len || pos < 0) return Result.Broken;
            }
            if (pos + 2 > len) return Result.Broken;
            s.Position = pos;
            Need(s, b, 2);
            int packing = BE16(b, 0);
            pos += 2;
            long rows = channels * height;
            if (packing == 0) pos += rows * ((width * depth + 7) / 8);
            else if (packing == 1)
            {
                int unit = large ? 4 : 2;
                if (rows > 1 << 24 || pos + rows * unit > len) return Result.Broken;
                var lengths = new byte[rows * unit];
                Need(s, lengths, lengths.Length);
                pos += lengths.Length;
                for (int i = 0; i < rows; i++) pos += unit == 4 ? BE32(lengths, i * 4) : BE16(lengths, i * 2);
            }
            else
            {
                what = Name + ": its sections lie inside the file (the picture is packed in a way that does not say its length)";
                return Result.Structure;
            }
            if (pos > len) { what = Name + ": the picture is shorter than its header says"; return Result.Broken; }
            what = Name + ": its sections and the picture add up to the file's length";
            return Result.Structure;
        }
    }
}
