using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Spacetide.Cli
{
    /// <summary>
    /// Made-up FAT12/16/32 and exFAT volumes in memory, laid out as Windows lays them out, for the fixtures of
    /// <see cref="Core.Scanning.FatVolume"/>: long names with their 8.3 names and checksums, 8.3 names in lower case
    /// (stored with the case flags), folders over many clusters, chains split into pieces, exFAT folders with and
    /// without a FAT chain, times with and without exFAT's UTC offset.  Only the file system's own structures are
    /// written - the files' clusters are allocated, never filled.
    /// </summary>
    static class FatImages
    {
        public sealed class Item
        {
            public string Name;
            public bool Dir;
            public long Size;
            public DateTime Modified;      // UTC
            public DateTime Created;       // UTC
            public int Attr = 0x20;
            public bool UtcOffset = true;  // exFAT: written with the UTC offset it was made in (else as local time)
            public readonly List<Item> Children = new List<Item>();
            // set while writing
            internal uint First;
            internal int Clusters;
            internal bool Contiguous;
            internal List<uint> Chain;     // a folder of a large volume: its clusters, in order
        }

        public static Item Folder(string name, DateTime modified, params Item[] items)
        {
            var f = new Item { Name = name, Dir = true, Attr = 0x10, Modified = modified, Created = modified };
            f.Children.AddRange(items);
            return f;
        }

        public static Item File(string name, long size, DateTime modified, int attr = 0x20) =>
            new Item { Name = name, Size = size, Modified = modified, Created = modified.AddMinutes(-5), Attr = attr };

        // ------------------------------------------------------------------ clusters

        sealed class Space
        {
            public uint Count, Next = 2;
            public bool Fragment;
            public uint[] Fat;   // 0 free, else the next cluster or End
            public const uint End = 0xFFFFFFFF;

            /// <summary>Clusters for a chain: in one piece, or with a free cluster left after each one when fragmenting
            /// (the gaps are used by later chains, so pieces interleave).</summary>
            public List<uint> Take(int n, bool fragment)
            {
                var list = new List<uint>();
                for (int i = 0; i < n; i++)
                {
                    while (Next < Count + 2 && Fat[Next] != 0) Next++;
                    if (Next >= Count + 2) throw new InvalidOperationException("the made-up volume is full");
                    uint c = Next;
                    Fat[c] = End;
                    list.Add(c);
                    Next = fragment && Fragment ? c + 2 : c + 1;
                }
                for (int i = 0; i + 1 < list.Count; i++) Fat[list[i]] = list[i + 1];
                Next = 2;   // later chains fill the gaps first
                return list;
            }

            /// <summary>Clusters in one piece, with no chain written (exFAT's "no FAT chain").</summary>
            public uint TakeContiguous(int n)
            {
                for (uint s = 2; s + n <= Count + 2; s++)
                {
                    bool free = true;
                    for (uint i = 0; i < n && free; i++) free = Fat[s + i] == 0;
                    if (!free) continue;
                    for (uint i = 0; i < n; i++) Fat[s + i] = 0xFFFFFFF0;   // in use, not a chain (cleared when written)
                    return s;
                }
                throw new InvalidOperationException("the made-up volume is full");
            }
        }

        static TimeSpan Bias => TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow);

        // ------------------------------------------------------------------ FAT12/16/32

        /// <summary>A FAT volume of the given type holding <paramref name="root"/>'s items, with 512-byte sectors and
        /// clusters.  <paramref name="fragment"/> splits folder chains into pieces.</summary>
        public static byte[] Fat(int bits, Item root, bool fragment, string label = "MADE UP")
        {
            const int bps = 512, spc = 1, cs = bps * spc;
            uint clusters = bits == 12 ? 3000u : bits == 16 ? 9000u : 66000u;
            int reserved = bits == 32 ? 32 : 1, fats = 2, rootEntries = bits == 32 ? 0 : 512;
            long fatSectors = ((clusters + 2) * (bits == 12 ? 3 : bits == 16 ? 4 : 8) / 2 + bps - 1) / bps;
            long rootSectors = rootEntries * 32L / bps;
            long dataStart = reserved + fats * fatSectors + rootSectors;
            long total = dataStart + clusters * spc;
            var img = new byte[total * bps];
            var space = new Space { Count = clusters, Fragment = fragment, Fat = new uint[clusters + 2] };

            // where everything goes: the folders' clusters (one entry each for . and .., a long name's parts, a
            // deleted entry in each folder), then the files'
            int rootEntriesUsed = Entries(root, bits, true);
            if (bits == 32)
            {
                root.Clusters = Math.Max(1, (rootEntriesUsed * 32 + cs - 1) / cs);
                root.First = space.Take(root.Clusters, true)[0];
            }
            else if (rootEntriesUsed > rootEntries) throw new InvalidOperationException("too much for a FAT12/16 root folder");
            Place(root, bits, cs, space);

            // the boot sector
            var b = img;
            b[0] = 0xEB; b[1] = 0x3C; b[2] = 0x90;
            Encoding.ASCII.GetBytes("MSDOS5.0").CopyTo(b, 3);
            W16(b, 11, bps); b[13] = spc; W16(b, 14, reserved); b[16] = (byte)fats; W16(b, 17, rootEntries);
            if (total < 65536) W16(b, 19, (int)total); else W32(b, 32, (uint)total);
            b[21] = 0xF8;
            if (bits == 32)
            {
                W32(b, 36, (uint)fatSectors); W32(b, 44, root.First); W16(b, 48, 1); W16(b, 50, 6);
                b[64] = 0x80; b[66] = 0x29; W32(b, 67, 0x1234ABCD);
                Encoding.ASCII.GetBytes(label.PadRight(11).Substring(0, 11)).CopyTo(b, 71);
                Encoding.ASCII.GetBytes("FAT32   ").CopyTo(b, 82);
            }
            else
            {
                W16(b, 22, (int)fatSectors);
                b[36] = 0x80; b[38] = 0x29; W32(b, 39, 0x1234ABCD);
                Encoding.ASCII.GetBytes(label.PadRight(11).Substring(0, 11)).CopyTo(b, 43);
                Encoding.ASCII.GetBytes(bits == 12 ? "FAT12   " : "FAT16   ").CopyTo(b, 54);
            }
            b[510] = 0x55; b[511] = 0xAA;

            // the folders' entries
            long dataOffset = dataStart * bps;
            long rootOffset = (reserved + fats * fatSectors) * bps;
            WriteFatFolder(img, root, null, bits, cs, dataOffset, rootOffset, label, space);

            // the tables, twice
            uint eoc = bits == 12 ? 0xFFFu : bits == 16 ? 0xFFFFu : 0x0FFFFFFFu;
            for (int copy = 0; copy < fats; copy++)
            {
                long at = (reserved + copy * fatSectors) * bps;
                SetFat(img, at, bits, 0, 0xFFFFFF8 & (bits == 12 ? 0xFF8u : bits == 16 ? 0xFFF8u : 0x0FFFFFF8u));
                SetFat(img, at, bits, 1, eoc);
                for (uint c = 2; c < clusters + 2; c++)
                    if (space.Fat[c] != 0) SetFat(img, at, bits, c, space.Fat[c] == Space.End ? eoc : space.Fat[c]);
            }
            return img;
        }

        /// <summary>How many 32-byte entries a folder takes: . and .., a label in the root, a deleted entry, and for
        /// each item its long-name parts and its 8.3 entry.</summary>
        static int Entries(Item folder, int bits, bool root)
        {
            int n = root ? 1 : 2;
            n++;   // a deleted entry
            foreach (var c in folder.Children) n += LongParts(c.Name) + 1;
            return n;
        }

        static void Place(Item folder, int bits, int cs, Space space)
        {
            foreach (var c in folder.Children)
            {
                if (c.Dir)
                {
                    c.Clusters = Math.Max(1, (Entries(c, bits, false) * 32 + cs - 1) / cs);
                    c.First = space.Take(c.Clusters, true)[0];
                }
                else if (c.Size > 0)
                {
                    c.Clusters = (int)((c.Size + cs - 1) / cs);
                    c.First = space.Take(c.Clusters, false)[0];
                }
            }
            foreach (var c in folder.Children) if (c.Dir) Place(c, bits, cs, space);
        }

        static void WriteFatFolder(byte[] img, Item folder, Item parent, int bits, int cs, long dataOffset, long rootOffset, string label, Space space)
        {
            var entries = new List<byte[]>();
            if (parent == null) entries.Add(ShortEntry(Encoding.ASCII.GetBytes(label.PadRight(11).Substring(0, 11)), 0x08, 0, 0, 0, folder.Modified, folder.Modified));
            else
            {
                entries.Add(ShortEntry(Encoding.ASCII.GetBytes(".          "), 0x10, 0, folder.First, 0, folder.Modified, folder.Modified));
                entries.Add(ShortEntry(Encoding.ASCII.GetBytes("..         "), 0x10, 0, parent.First, 0, folder.Modified, folder.Modified));
            }
            var deleted = ShortEntry(Encoding.ASCII.GetBytes("XDELETEDTXT"), 0x20, 0, 0, 0, folder.Modified, folder.Modified);
            deleted[0] = 0xE5;
            entries.Add(deleted);
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in folder.Children)
            {
                byte[] shortName = ShortName(c.Name, used, out int caseFlags, out bool needsLong);
                if (needsLong)
                {
                    int parts = LongParts(c.Name);
                    byte sum = Checksum(shortName);
                    for (int p = parts; p >= 1; p--) entries.Add(LongEntry(c.Name, p, p == parts, sum));
                }
                entries.Add(ShortEntry(shortName, c.Attr, caseFlags, c.First, c.Dir ? 0 : c.Size, c.Modified, c.Created));
            }
            var bytes = entries.SelectMany(e => e).ToArray();
            if (parent == null && bits != 32) Buffer.BlockCopy(bytes, 0, img, (int)rootOffset, bytes.Length);
            else
            {
                // along the folder's chain, cluster by cluster
                uint c = folder.First;
                int at = 0;
                while (at < bytes.Length)
                {
                    int n = Math.Min(cs, bytes.Length - at);
                    Buffer.BlockCopy(bytes, at, img, (int)(dataOffset + (long)(c - 2) * cs), n);
                    at += n;
                    if (at < bytes.Length) c = space.Fat[c];
                }
            }
            foreach (var c in folder.Children) if (c.Dir) WriteFatFolder(img, c, folder, bits, cs, dataOffset, rootOffset, label, space);
        }

        static byte[] ShortEntry(byte[] name11, int attr, int caseFlags, uint cluster, long size, DateTime modifiedUtc, DateTime createdUtc)
        {
            var e = new byte[32];
            Buffer.BlockCopy(name11, 0, e, 0, 11);
            e[11] = (byte)attr;
            e[12] = (byte)caseFlags;
            var created = createdUtc + Bias;
            e[13] = (byte)((created.Second % 2) * 100 + created.Millisecond / 10);
            W16(e, 14, FatTime(created)); W16(e, 16, FatDate(created));
            W16(e, 18, FatDate(modifiedUtc + Bias));
            W16(e, 20, (int)(cluster >> 16));
            var modified = modifiedUtc + Bias;
            W16(e, 22, FatTime(modified)); W16(e, 24, FatDate(modified));
            W16(e, 26, (int)(cluster & 0xFFFF));
            W32(e, 28, (uint)size);
            return e;
        }

        static int FatDate(DateTime t) => (t.Year - 1980) << 9 | t.Month << 5 | t.Day;
        static int FatTime(DateTime t) => t.Hour << 11 | t.Minute << 5 | t.Second / 2;

        static int LongParts(string name) => IsPlainShort(name, out _) ? 0 : (name.Length + 12) / 13;

        /// <summary>A name that fits 8.3 as it is: upper case, or one or both halves in lower case (case flags).</summary>
        static bool IsPlainShort(string name, out int caseFlags)
        {
            caseFlags = 0;
            int dot = name.LastIndexOf('.');
            string b = dot < 0 ? name : name.Substring(0, dot), x = dot < 0 ? "" : name.Substring(dot + 1);
            if (b.Length < 1 || b.Length > 8 || x.Length > 3 || (dot >= 0 && x.Length == 0) || b.Contains(".")) return false;
            foreach (char ch in b + x)
                if (!(ch >= 'A' && ch <= 'Z' || ch >= 'a' && ch <= 'z' || ch >= '0' && ch <= '9' || "!#$%&'()-@^_`{}~".IndexOf(ch) >= 0)) return false;
            bool Lower(string s) => s.Any(char.IsLower) && !s.Any(char.IsUpper);
            bool Upper(string s) => !s.Any(char.IsLower);
            if (!(Lower(b) || Upper(b)) || !(x.Length == 0 || Lower(x) || Upper(x))) return false;
            if (Lower(b)) caseFlags |= 0x08;
            if (x.Length > 0 && Lower(x)) caseFlags |= 0x10;
            return true;
        }

        static byte[] ShortName(string name, HashSet<string> used, out int caseFlags, out bool needsLong)
        {
            needsLong = !IsPlainShort(name, out caseFlags);
            string b, x;
            int dot = name.LastIndexOf('.');
            if (!needsLong)
            {
                b = (dot < 0 ? name : name.Substring(0, dot)).ToUpperInvariant();
                x = dot < 0 ? "" : name.Substring(dot + 1).ToUpperInvariant();
            }
            else
            {
                caseFlags = 0;
                string Clean(string s) => new string(s.ToUpperInvariant().Where(ch => ch >= 'A' && ch <= 'Z' || ch >= '0' && ch <= '9').ToArray());
                string cb = Clean(dot <= 0 ? name : name.Substring(0, dot)), cx = dot <= 0 ? "" : Clean(name.Substring(dot + 1));
                if (cb.Length == 0) cb = "FILE";
                x = cx.Length > 3 ? cx.Substring(0, 3) : cx;
                int n = 1;
                do b = (cb.Length > 6 ? cb.Substring(0, 6) : cb) + "~" + n++; while (!used.Add(b + "." + x));
            }
            used.Add(b + "." + x);
            return Encoding.ASCII.GetBytes(b.PadRight(8) + x.PadRight(3));
        }

        static byte Checksum(byte[] name11)
        {
            int sum = 0;
            for (int i = 0; i < 11; i++) sum = (((sum & 1) << 7) | ((sum & 0xFE) >> 1)) + name11[i] & 0xFF;
            return (byte)sum;
        }

        static byte[] LongEntry(string name, int part, bool last, byte sum)
        {
            var e = new byte[32];
            e[0] = (byte)(part | (last ? 0x40 : 0));
            e[11] = 0x0F;
            e[13] = sum;
            for (int i = 0; i < 13; i++)
            {
                int k = (part - 1) * 13 + i;
                int ch = k < name.Length ? name[k] : k == name.Length ? 0 : 0xFFFF;
                int o = i < 5 ? 1 + i * 2 : i < 11 ? 14 + (i - 5) * 2 : 28 + (i - 11) * 2;
                e[o] = (byte)ch;
                e[o + 1] = (byte)(ch >> 8);
            }
            return e;
        }

        static void SetFat(byte[] img, long fat, int bits, uint cluster, uint value)
        {
            if (bits == 12)
            {
                long at = fat + cluster + cluster / 2;
                if ((cluster & 1) == 0) { img[at] = (byte)value; img[at + 1] = (byte)((uint)(img[at + 1] & 0xF0) | (value >> 8) & 0x0F); }
                else { img[at] = (byte)((uint)(img[at] & 0x0F) | (value & 0x0F) << 4); img[at + 1] = (byte)(value >> 4); }
            }
            else if (bits == 16) W16(img, (int)(fat + cluster * 2), (int)value);
            else W32(img, (int)(fat + cluster * 4), value);
        }

        /// <summary>Changes one link of the first allocation table (fixtures that break a chain).</summary>
        public static void SetFatEntry(byte[] img, int bits, uint cluster, uint value)
        {
            int reserved = img[14] | img[15] << 8;
            SetFat(img, (long)reserved * 512, bits, cluster, value);
        }

        // ------------------------------------------------------------------ exFAT

        /// <summary>An exFAT volume holding <paramref name="root"/>'s items.  Folders whose name starts with "+" (the
        /// plus is dropped) are written in one piece without a chain; the others with a chain, split into pieces when
        /// <paramref name="fragment"/>.  <paramref name="damage"/> writes one more entry set whose checksum is wrong.</summary>
        public static byte[] ExFat(Item root, int clusterShift, bool fragment, bool damage)
        {
            const int bps = 512;
            int cs = bps << clusterShift;
            uint clusters = 6000;
            long fatOffset = 24, fatLength = ((clusters + 2) * 4L + bps - 1) / bps;
            long heap = fatOffset + fatLength;
            heap = (heap + (1 << clusterShift) - 1) / (1 << clusterShift) * (1 << clusterShift);
            long total = heap + (long)clusters * (1 << clusterShift);
            var img = new byte[total * bps];
            var space = new Space { Count = clusters, Fragment = fragment, Fat = new uint[clusters + 2] };
            foreach (var c in All(root)) if (c.Dir && c.Name.StartsWith("+")) { c.Name = c.Name.Substring(1); c.Contiguous = true; }

            int rootSets = 3 + root.Children.Sum(c => 3 + (c.Name.Length + 14) / 15 - 1) + (damage ? 3 : 0);
            root.Clusters = Math.Max(1, (rootSets * 32 + 32 + cs - 1) / cs);
            root.First = space.Take(root.Clusters, true)[0];
            PlaceExFat(root, cs, space);

            var b = img;
            b[0] = 0xEB; b[1] = 0x76; b[2] = 0x90;
            Encoding.ASCII.GetBytes("EXFAT   ").CopyTo(b, 3);
            W64(b, 72, (ulong)total);
            W32(b, 80, (uint)fatOffset); W32(b, 84, (uint)fatLength); W32(b, 88, (uint)heap);
            W32(b, 92, clusters); W32(b, 96, root.First); W32(b, 100, 0x5A5A1234); W16(b, 104, 0x0100);
            b[108] = 9; b[109] = (byte)clusterShift; b[110] = 1; b[111] = 0x80;
            b[510] = 0x55; b[511] = 0xAA;

            WriteExFatFolder(img, root, true, cs, heap * bps, space, damage);
            for (uint c = 2; c < clusters + 2; c++)
            {
                uint v = space.Fat[c];
                if (v == 0 || v == 0xFFFFFFF0) continue;   // free, or in a piece with no chain
                W32(img, (int)(fatOffset * bps + c * 4), v == Space.End ? 0xFFFFFFFF : v);
            }
            W32(img, (int)(fatOffset * bps), 0xFFFFFFF8);
            W32(img, (int)(fatOffset * bps + 4), 0xFFFFFFFF);
            return img;
        }

        static IEnumerable<Item> All(Item i)
        {
            yield return i;
            foreach (var c in i.Children) foreach (var d in All(c)) yield return d;
        }

        static int SetEntries(Item c) => 2 + (c.Name.Length + 14) / 15;

        static void PlaceExFat(Item folder, int cs, Space space)
        {
            foreach (var c in folder.Children)
            {
                if (c.Dir)
                {
                    c.Clusters = Math.Max(1, (c.Children.Sum(SetEntries) * 32 + 32 + cs - 1) / cs);
                    c.First = c.Contiguous ? space.TakeContiguous(c.Clusters) : space.Take(c.Clusters, true)[0];
                }
                else if (c.Size > 0)
                {
                    c.Clusters = (int)((c.Size + cs - 1) / cs);
                    c.First = space.TakeContiguous(c.Clusters);
                    c.Contiguous = true;
                }
            }
            foreach (var c in folder.Children) if (c.Dir) PlaceExFat(c, cs, space);
        }

        static void WriteExFatFolder(byte[] img, Item folder, bool root, int cs, long heapOffset, Space space, bool damage)
        {
            var entries = new List<byte[]>();
            if (root)
            {
                var labelEntry = new byte[32]; labelEntry[0] = 0x83; labelEntry[1] = 7;
                Encoding.Unicode.GetBytes("MADE UP").CopyTo(labelEntry, 2);
                var bitmap = new byte[32]; bitmap[0] = 0x81;
                var upcase = new byte[32]; upcase[0] = 0x82;
                entries.Add(labelEntry); entries.Add(bitmap); entries.Add(upcase);
            }
            foreach (var c in folder.Children) entries.AddRange(EntrySet(c, cs));
            if (damage && root)
            {
                var bad = EntrySet(new Item { Name = "damaged.bin", Size = 10, Modified = folder.Modified, Created = folder.Modified }, cs);
                bad[1][24] ^= 0x55;   // the size changed after the checksum was taken
                entries.AddRange(bad);
            }
            var bytes = entries.SelectMany(e => e).ToArray();
            uint cl = folder.First;
            int at = 0;
            while (at < bytes.Length)
            {
                int n = Math.Min(cs, bytes.Length - at);
                Buffer.BlockCopy(bytes, at, img, (int)(heapOffset + (long)(cl - 2) * cs), n);
                at += n;
                if (at < bytes.Length) cl = folder.Contiguous ? cl + 1 : space.Fat[cl];
            }
            foreach (var c in folder.Children) if (c.Dir) WriteExFatFolder(img, c, false, cs, heapOffset, space, false);
        }

        static List<byte[]> EntrySet(Item c, int cs)
        {
            int names = (c.Name.Length + 14) / 15;
            var set = new List<byte[]>();
            var file = new byte[32];
            file[0] = 0x85; file[1] = (byte)(1 + names);
            W16(file, 4, c.Attr);
            WriteStamp(file, 8, 20, 22, c.Created, c.UtcOffset);
            WriteStamp(file, 12, 21, 23, c.Modified, c.UtcOffset);
            WriteStamp(file, 16, -1, 24, c.Modified, c.UtcOffset);
            set.Add(file);
            var stream = new byte[32];
            stream[0] = 0xC0;
            long length = c.Dir ? (long)c.Clusters * cs : c.Size;
            stream[1] = (byte)(1 | (c.Contiguous ? 2 : 0));
            stream[3] = (byte)c.Name.Length;
            W64(stream, 8, (ulong)length); W32(stream, 20, c.First); W64(stream, 24, (ulong)length);
            set.Add(stream);
            for (int k = 0; k < names; k++)
            {
                var n = new byte[32];
                n[0] = 0xC1;
                for (int i = 0; i < 15; i++)
                {
                    int at = k * 15 + i;
                    int ch = at < c.Name.Length ? c.Name[at] : 0;
                    n[2 + i * 2] = (byte)ch; n[3 + i * 2] = (byte)(ch >> 8);
                }
                set.Add(n);
            }
            var all = set.SelectMany(e => e).ToArray();
            int sum = 0;
            for (int i = 0; i < all.Length; i++)
            {
                if (i == 2 || i == 3) continue;
                sum = (((sum & 1) != 0 ? 0x8000 : 0) + (sum >> 1) + all[i]) & 0xFFFF;
            }
            W16(file, 2, sum);
            return set;
        }

        /// <summary>An exFAT time: local time with the offset it was written in (a fixed +1:00 here, as a laptop set to
        /// another zone would write), or with none - then Windows reads it as local time of today's zone.</summary>
        static void WriteStamp(byte[] e, int stampAt, int tenMsAt, int offsetAt, DateTime utc, bool withOffset)
        {
            var local = withOffset ? utc.AddHours(1) : utc + Bias;
            uint stamp = (uint)((local.Year - 1980) << 25 | local.Month << 21 | local.Day << 16 | local.Hour << 11 | local.Minute << 5 | local.Second / 2);
            W32(e, stampAt, stamp);
            if (tenMsAt >= 0) e[tenMsAt] = (byte)((local.Second % 2) * 100 + local.Millisecond / 10);
            e[offsetAt] = (byte)(withOffset ? 0x80 | 4 : 0);
        }

        // ------------------------------------------------------------------ large volumes (--bench-fat)

        /// <summary>
        /// A volume too large to keep whole: only what was written exists (in 4 KB pieces: folders lie scattered, a
        /// few hundred bytes each); everything else - the files' own clusters, which no scan reads - reads as zeros.
        /// Reads may come from several threads at once.
        /// </summary>
        public sealed class Sparse
        {
            const int Shift = 12, Page = 1 << Shift;
            readonly Dictionary<long, byte[]> _pages = new Dictionary<long, byte[]>();

            /// <summary>The size of the volume it stands for.</summary>
            public long Length;
            /// <summary>The memory it takes.</summary>
            public long Held => (long)_pages.Count * Page;

            public void Write(long offset, byte[] from, int at, int count)
            {
                while (count > 0)
                {
                    int inPage = (int)(offset & (Page - 1)), n = Math.Min(count, Page - inPage);
                    if (!_pages.TryGetValue(offset >> Shift, out var page)) _pages[offset >> Shift] = page = new byte[Page];
                    Buffer.BlockCopy(from, at, page, inPage, n);
                    offset += n;
                    at += n;
                    count -= n;
                }
            }

            public void Write32(long offset, uint value)
            {
                if (!_pages.TryGetValue(offset >> Shift, out var page)) _pages[offset >> Shift] = page = new byte[Page];
                W32(page, (int)(offset & (Page - 1)), value);   // (allocation tables are written in whole entries: never across two pieces)
            }

            public void Read(long offset, byte[] buffer, int count)
            {
                int done = 0;
                while (done < count)
                {
                    long at = offset + done;
                    int inPage = (int)(at & (Page - 1)), n = Math.Min(count - done, Page - inPage);
                    if (_pages.TryGetValue(at >> Shift, out var page)) Buffer.BlockCopy(page, inPage, buffer, done, n);
                    else Array.Clear(buffer, done, n);
                    done += n;
                }
            }
        }

        /// <summary>A large made-up volume, and what a scan of it must find.</summary>
        public sealed class Big
        {
            public Sparse Image;
            public bool ExFat;
            public int ClusterSize;
            public long Clusters;
            /// <summary>Folders and files on it (the root not counted), the files' bytes and their whole clusters.</summary>
            public int Folders, Files;
            public long Bytes, Allocated;
            /// <summary>Every name with its parent's name and its size, added up: a scan that reads them all the same has the same sum.</summary>
            public ulong NameSum;
            /// <summary>The folders' own clusters, how many folders have more than one, and how many of those not in one piece.</summary>
            public long FolderClusters;
            public int LongFolders, FoldersInPieces;
            /// <summary>Folders whose entries take more than the 4 KB a scan reads of each first.</summary>
            public int OverHead;

            /// <summary>What a scan's list has differently from the volume as made (every folder and file, their sizes,
            /// whole clusters and names); null when nothing.</summary>
            public string Wrong(List<Core.Scanning.FatVolume.Entry> list)
            {
                int folders = 0, files = 0;
                long bytes = 0, allocated = 0;
                ulong names = 0;
                for (int i = 1; i < list.Count; i++)
                {
                    var e = list[i];
                    if (e.IsDirectory) folders++;
                    else files++;
                    bytes += e.Size;
                    allocated += e.Allocated;
                    names += NameTerm(list[e.Parent].Name, e.Name, e.Size);
                }
                return folders != Folders ? $"{folders:N0} folders, not {Folders:N0}" : files != Files ? $"{files:N0} files, not {Files:N0}"
                     : bytes != Bytes ? "the files' sizes add up differently" : allocated != Allocated ? "the files' clusters add up differently"
                     : names != NameSum ? "the names (with their folders and sizes) add up differently" : null;
            }
        }

        /// <summary>What <see cref="Big.NameSum"/> adds for one entry.</summary>
        public static ulong NameTerm(string parent, string name, long size)
        {
            ulong h = 14695981039346656037;
            foreach (char c in parent) h = (h ^ c) * 1099511628211;
            h = (h ^ '\\') * 1099511628211;
            foreach (char c in name) h = (h ^ c) * 1099511628211;
            return h * 31 + (ulong)size;
        }

        /// <summary>
        /// A FAT32 volume (32 KB clusters) or an exFAT one (128 KB clusters) with this many folders and files, laid out
        /// the way copying a tree onto an empty drive lays it out: a folder gets its first cluster when it is made, its
        /// files' clusters follow, each sub folder is made and filled in turn - so folders lie scattered among the
        /// files, and a folder that outgrows its cluster continues wherever the drive has got to (in pieces, with a
        /// chain in the allocation table).  Most folders are small, a few hold thousands of files; names are a mix of
        /// camera files, documents, source code and music, long and 8.3.  The same seed gives the same volume.
        /// The files' chains are not written to the allocation table (no scan reads them).
        /// </summary>
        public static Big MakeBig(bool exfat, int folders, int files, int seed = 20240715)
        {
            const int bps = 512;
            int cs = exfat ? 128 << 10 : 32 << 10;
            var rng = new Random(seed);
            var t0 = new DateTime(2016, 1, 1, 8, 0, 0, DateTimeKind.Utc);
            DateTime When() => t0.AddSeconds(rng.Next(0, 270_000_000) & ~1);   // even seconds, as FAT keeps them

            // the tree: each new folder goes into one made before it (not deeper than 12)
            var root = new Item { Name = "", Dir = true, Attr = 0x10, Modified = t0, Created = t0 };
            var all = new List<Item> { root };
            var depth = new List<int> { 0 };
            var subfolders = new List<List<Item>> { new List<Item>() };
            string[] folderNames = { "Photos", "Documents", "Projects", "Music", "Backup", "2024-07 Lisbon", "src", "Invoices and receipts", "DCIM", "Old laptop" };
            for (int i = 1; i <= folders; i++)
            {
                int p;
                do p = rng.Next(all.Count); while (depth[p] >= 12);
                var f = new Item { Name = folderNames[rng.Next(folderNames.Length)] + " " + i, Dir = true, Attr = 0x10, Modified = When() };
                f.Created = f.Modified;
                all.Add(f);
                depth.Add(depth[p] + 1);
                subfolders.Add(new List<Item>());
                subfolders[p].Add(f);
            }

            // how many files each holds: most few, some dozens, a few hundreds, one in two hundred thousands -
            // then brought to the number asked for
            var counts = new double[all.Count];
            double sum = 0;
            for (int i = 0; i < all.Count; i++)
            {
                double r = rng.NextDouble();
                counts[i] = r < 0.72 ? rng.Next(0, 7) : r < 0.94 ? rng.Next(6, 31) : r < 0.995 ? rng.Next(30, 251) : rng.Next(500, 4001);
                sum += counts[i];
            }
            var big = new Big { ExFat = exfat, ClusterSize = cs, Folders = folders };
            int left = files;
            for (int i = 0; i < all.Count; i++)
            {
                int n = i == all.Count - 1 ? left : (int)Math.Min(left, Math.Round(counts[i] * files / Math.Max(1, sum)));
                left -= n;
                int theme = rng.Next(100);
                var folder = all[i];
                for (int k = 0; k < n; k++)
                {
                    string name;
                    long size;
                    if (theme < 15)
                    {
                        // a camera: long names from a phone, or 8.3 names from a camera
                        name = (i & 1) == 0 ? $"IMG_2024{1 + k % 12:00}{1 + k % 28:00}_{k:000000}.jpg" : $"DSC{k:00000}.JPG";
                        size = rng.Next(1_500_000, 5_500_000);
                    }
                    else if (theme < 20)
                    {
                        name = $"{k + 1:00} Some artist - A song with a long title {k}.mp3";
                        size = rng.Next(3_000_000, 9_000_000);
                    }
                    else if (theme < 60)
                    {
                        name = k % 5 == 0 ? $"notes{k}.txt" : k % 5 == 1 ? $"Budget 2025 v{k}.xlsx" : $"Quarterly report {k} - final version.docx";
                        size = rng.Next(4_000, 700_000);
                    }
                    else
                    {
                        name = k % 4 == 0 ? $"mod{k}.cs" : k % 4 == 1 ? $"README{k}.MD" : k % 4 == 2 ? $"component_{k}.designer.cs" : $"index{k}.html";
                        size = rng.Next(0, 60_000);
                    }
                    var file = new Item { Name = name, Size = size, Modified = When(), Attr = k % 37 == 0 ? 0x21 : k % 53 == 0 ? 0x22 : 0x20 };
                    file.Created = file.Modified.AddMinutes(-4);
                    folder.Children.Add(file);
                    big.Files++;
                    big.Bytes += size;
                    big.Allocated += (size + cs - 1) / cs * cs;
                    big.NameSum += NameTerm(folder.Name, name, size);
                }
                // its files first, then its folders
                foreach (var sub in subfolders[i])
                {
                    folder.Children.Add(sub);
                    big.NameSum += NameTerm(folder.Name, sub.Name, 0);
                }
            }

            // where everything lies: cluster numbers only, in the order a copy would hand them out
            uint next = 2;
            int perCluster = cs / 32;
            root.First = next++;
            root.Chain = new List<uint> { root.First };
            void LayOut(Item folder, bool isRoot)
            {
                int used = exfat ? (isRoot ? 3 : 0) : (isRoot ? 1 : 2);   // exFAT's root: label, bitmap, up-case table; FAT: the label, or . and ..
                foreach (var c in folder.Children)
                {
                    int need = exfat ? SetEntries(c) : LongParts(c.Name) + 1;
                    while (used + need > folder.Chain.Count * perCluster) folder.Chain.Add(next++);
                    used += need;
                    if (c.Dir)
                    {
                        c.First = next++;
                        c.Chain = new List<uint> { c.First };
                        LayOut(c, false);
                    }
                    else if (c.Size > 0)
                    {
                        c.Clusters = (int)((c.Size + cs - 1) / cs);
                        c.First = next;
                        c.Contiguous = true;
                        next += (uint)c.Clusters;
                    }
                }
                folder.Clusters = folder.Chain.Count;
                bool onePiece = true;
                for (int k = 1; k < folder.Chain.Count; k++) onePiece &= folder.Chain[k] == folder.Chain[k - 1] + 1;
                folder.Contiguous = exfat && onePiece && !isRoot;   // exFAT writes no chain for a folder in one piece (the root always has one)
                big.FolderClusters += folder.Clusters;
                if (used * 32 >= Core.Scanning.FatVolume.HeadBytes) big.OverHead++;   // no end mark within the first 4 KB
                if (folder.Clusters > 1) big.LongFolders++;
                if (!onePiece) big.FoldersInPieces++;
            }
            LayOut(root, true);

            // the volume around them, with a seventh of it free
            long clusters = (long)(next - 2) * 8 / 7 + 1024;
            int spc = cs / bps;
            long fatSectors = ((clusters + 2) * 4 + bps - 1) / bps;
            long fatSector = exfat ? 2048 : 32;
            long heapSector = exfat ? (fatSector + fatSectors + spc - 1) / spc * spc : fatSector + 2 * fatSectors;
            long total = heapSector + clusters * spc;
            var img = new Sparse { Length = total * bps };
            big.Image = img;
            big.Clusters = clusters;
            var boot = new byte[512];
            if (exfat)
            {
                boot[0] = 0xEB; boot[1] = 0x76; boot[2] = 0x90;
                Encoding.ASCII.GetBytes("EXFAT   ").CopyTo(boot, 3);
                W64(boot, 72, (ulong)total);
                W32(boot, 80, (uint)fatSector); W32(boot, 84, (uint)fatSectors); W32(boot, 88, (uint)heapSector);
                W32(boot, 92, (uint)clusters); W32(boot, 96, root.First); W32(boot, 100, 0x5A5A1234); W16(boot, 104, 0x0100);
                boot[108] = 9; boot[109] = 8; boot[110] = 1; boot[111] = 0x80;   // 512-byte sectors, 256 of them a cluster
            }
            else
            {
                boot[0] = 0xEB; boot[1] = 0x58; boot[2] = 0x90;
                Encoding.ASCII.GetBytes("MSDOS5.0").CopyTo(boot, 3);
                W16(boot, 11, bps); boot[13] = (byte)spc; W16(boot, 14, (int)fatSector); boot[16] = 2;
                W32(boot, 32, (uint)total); boot[21] = 0xF8;
                W32(boot, 36, (uint)fatSectors); W32(boot, 44, root.First); W16(boot, 48, 1); W16(boot, 50, 6);
                boot[64] = 0x80; boot[66] = 0x29; W32(boot, 67, 0x1234ABCD);
                Encoding.ASCII.GetBytes("MADE UP    ").CopyTo(boot, 71);
                Encoding.ASCII.GetBytes("FAT32   ").CopyTo(boot, 82);
            }
            boot[510] = 0x55; boot[511] = 0xAA;
            img.Write(0, boot, 0, 512);

            // the folders' entries along their clusters, and their chains in the (first) allocation table
            long fatAt = fatSector * bps, heapAt = heapSector * bps;
            img.Write32(fatAt, exfat ? 0xFFFFFFF8 : 0x0FFFFFF8);
            img.Write32(fatAt + 4, exfat ? 0xFFFFFFFF : 0x0FFFFFFF);
            var todo = new Stack<(Item Folder, Item Parent)>();
            todo.Push((root, null));
            while (todo.Count > 0)
            {
                var (folder, parent) = todo.Pop();
                int at = 0;
                void Put(byte[] entry)
                {
                    img.Write(heapAt + (long)(folder.Chain[at / cs] - 2) * cs + at % cs, entry, 0, 32);
                    at += 32;
                }
                if (exfat)
                {
                    if (parent == null)
                    {
                        var labelEntry = new byte[32]; labelEntry[0] = 0x83; labelEntry[1] = 7;
                        Encoding.Unicode.GetBytes("MADE UP").CopyTo(labelEntry, 2);
                        var bitmap = new byte[32]; bitmap[0] = 0x81;
                        var upcase = new byte[32]; upcase[0] = 0x82;
                        Put(labelEntry); Put(bitmap); Put(upcase);
                    }
                    foreach (var c in folder.Children)
                        foreach (var e in EntrySet(c, cs)) Put(e);
                }
                else
                {
                    if (parent == null) Put(ShortEntry(Encoding.ASCII.GetBytes("MADE UP    "), 0x08, 0, 0, 0, folder.Modified, folder.Modified));
                    else
                    {
                        Put(ShortEntry(Encoding.ASCII.GetBytes(".          "), 0x10, 0, folder.First, 0, folder.Modified, folder.Modified));
                        Put(ShortEntry(Encoding.ASCII.GetBytes("..         "), 0x10, 0, parent == root ? 0 : parent.First, 0, folder.Modified, folder.Modified));
                    }
                    int alias = 0;
                    foreach (var c in folder.Children)
                    {
                        byte[] shortName;
                        int caseFlags;
                        int dot = c.Name.LastIndexOf('.');
                        string ext = dot < 0 ? "" : c.Name.Substring(dot + 1).ToUpperInvariant();
                        if (IsPlainShort(c.Name, out caseFlags))
                            shortName = Encoding.ASCII.GetBytes((dot < 0 ? c.Name : c.Name.Substring(0, dot)).ToUpperInvariant().PadRight(8) + ext.PadRight(3));
                        else
                        {
                            // as Windows names the 8.3 twin of a long name once a folder has several alike: two letters, four hex digits, ~1
                            caseFlags = 0;
                            shortName = Encoding.ASCII.GetBytes(((char)('A' + alias % 26)).ToString() + (char)('A' + alias / 26 % 26) + (alias++ & 0xFFFF).ToString("X4") + "~1" +
                                                                (ext.Length > 3 ? ext.Substring(0, 3) : ext).PadRight(3));
                            int parts = LongParts(c.Name);
                            byte check = Checksum(shortName);
                            for (int p = parts; p >= 1; p--) Put(LongEntry(c.Name, p, p == parts, check));
                        }
                        Put(ShortEntry(shortName, c.Attr, caseFlags, c.First, c.Dir ? 0 : c.Size, c.Modified, c.Created));
                    }
                }
                if (!folder.Contiguous)
                    for (int k = 0; k < folder.Chain.Count; k++)
                        img.Write32(fatAt + folder.Chain[k] * 4L, k + 1 < folder.Chain.Count ? folder.Chain[k + 1] : exfat ? 0xFFFFFFFF : 0x0FFFFFFF);
                foreach (var c in folder.Children) if (c.Dir) todo.Push((c, folder));
            }
            return big;
        }

        // ------------------------------------------------------------------ bytes

        static void W16(byte[] b, int at, int v) { b[at] = (byte)v; b[at + 1] = (byte)(v >> 8); }
        static void W32(byte[] b, int at, uint v) { for (int i = 0; i < 4; i++) b[at + i] = (byte)(v >> (8 * i)); }
        static void W64(byte[] b, int at, ulong v) { for (int i = 0; i < 8; i++) b[at + i] = (byte)(v >> (8 * i)); }
    }
}
