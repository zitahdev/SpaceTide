using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Scanning;
using static Spacetide.Cli.FatImages;

namespace Spacetide.Cli
{
    /// <summary>
    /// Fast scan of FAT12/16/32 and exFAT drives (<see cref="FatVolume"/>, <see cref="FatScanner"/>) on made-up
    /// volumes: every name, size, allocated size, time and attribute as written; one folder on its own; damaged
    /// entries left out; loops, chains off the volume and shared clusters refused; the same tree on FAT32 and on
    /// exFAT giving the same scan.
    /// </summary>
    static class FatFixtures
    {
        static readonly DateTime T0 = new DateTime(2024, 7, 15, 14, 32, 6, DateTimeKind.Utc);   // even seconds: FAT keeps two-second steps

        /// <summary>The made-up drive: names Windows stores in every way, a folder over many clusters, a deep path,
        /// attributes, empty things.</summary>
        static Item Tree(bool exfat)
        {
            var photos = new List<Item>();
            for (int i = 0; i < 70; i++) photos.Add(File($"IMG_20240715_{i:000000}.jpg", 1000 + i * 37, T0.AddMinutes(i)));
            var root = Folder("", T0,
                File("README.TXT", 1200, T0),                                   // 8.3 as it is
                File("readme2.md", 77, T0.AddDays(1)),                          // 8.3 in lower case: case flags, no long name
                File("Ünïcödé 📷 name.txt", 5000, T0.AddDays(2)),              // a long name with letters beyond ASCII
                File(new string('x', 13), 13, T0),                             // a long name of exactly one part
                File(new string('y', 26) + ".bin", 26, T0),                    // more parts
                File("name.with.dots.tar.gz", 9999, T0),
                File("empty.dat", 0, T0),
                File("desktop.ini", 120, T0, 0x26),                            // hidden and system
                File("Locked.doc", 2048, T0, 0x21),                            // read-only
                Folder("Holiday photos", T0.AddDays(3), photos.ToArray()),      // over many clusters
                Folder(exfat ? "+Empty folder" : "Empty folder", T0),
                Folder(exfat ? "+a" : "a", T0, Folder("b", T0, Folder("c", T0, Folder("d", T0, Folder("e", T0, File("deep.bin", 4097, T0.AddHours(5))))))));
            if (exfat) root.Children.Add(File(new string('z', 251) + ".txt", 255, T0));   // the longest name there is
            else root.Children.Add(File(new string('w', 200) + ".txt", 200, T0));
            return root;
        }

        public static void Run(StringBuilder sb, Action<bool, string> check)
        {
            sb.AppendLine("-- Fast scan of FAT and exFAT drives (made-up volumes) --");
            foreach (int bits in new[] { 12, 16, 32 })
                foreach (bool fragment in new[] { false, true })
                {
                    var tree = Tree(false);
                    var img = Fat(bits, tree, fragment);
                    Same(check, img, tree, $"FAT{bits}{(fragment ? ", folders in pieces" : "")}", bits == 12 ? FatVolume.Kind.Fat12 : bits == 16 ? FatVolume.Kind.Fat16 : FatVolume.Kind.Fat32, 512, exfat: false);
                }
            foreach (int shift in new[] { 0, 3 })
            {
                var tree = Tree(true);
                var img = ExFat(tree, shift, fragment: shift == 0, damage: true);
                Same(check, img, tree, $"exFAT, {512 << shift}-byte clusters{(shift == 0 ? ", folders in pieces" : "")}", FatVolume.Kind.ExFat, 512 << shift, exfat: true);
            }
            OneFolder(check);
            Broken(check);
            SameOnBoth(check);
            Reading(check);
            Large(check);
        }

        /// <summary>
        /// Volumes with the cluster sizes of real drives (128 KB on exFAT, 32 KB on FAT32) and folders scattered among
        /// the files, held sparse (<see cref="MakeBig"/>): everything found as made whichever way it is read, and a
        /// folder that outgrows its first 4 KB read on in steps, not to the end of a cluster that is mostly empty.
        /// </summary>
        static void Large(Action<bool, string> check)
        {
            foreach (bool exfat in new[] { true, false })
            {
                var big = MakeBig(exfat, 300, 9000);
                string name = exfat ? "exFAT" : "FAT32";
                string wrong = null, first = null;
                long bytes = 0;
                int reads = 0;
                // as for an SSD, a USB stick and a spinning disk
                foreach (var (parallel, gap) in new[] { (32, 0), (4, 32 << 10), (1, 512 << 10) })
                {
                    var v = FatVolume.Open(big.Image.Read, out _);
                    v.Parallelism = parallel;
                    v.MergeGap = gap;
                    var list = v.ReadTree(CancellationToken.None);
                    wrong ??= big.Wrong(list);
                    string key = string.Join("|", list.Select(e => e.Parent + " " + e.Name + " " + e.Size + " " + e.Modified + " " + e.Attributes));
                    first ??= key;
                    if (key != first) wrong ??= "read " + parallel + " at a time, it is another list";
                    if (gap == 0)
                    {
                        bytes = v.BytesRead;
                        reads = v.Reads;
                    }
                }
                check(wrong == null, $"{name}, {big.ClusterSize / 1024} KB clusters, {big.Folders} folders among {big.Files:N0} files: every one found as made, the same list read as for an SSD, a stick or a spinning disk" +
                                     (wrong == null ? "" : " - " + wrong));
                // every folder's first 4 KB, and each long one to the end of its cluster: the least that reading on in one go takes
                long inOneGo = big.Folders * (long)FatVolume.HeadBytes + big.OverHead * (big.ClusterSize - (long)FatVolume.HeadBytes);
                if (exfat)
                    check(big.OverHead >= 20 && bytes < inOneGo * 2 / 3,
                          $"exFAT, 128 KB clusters: the {big.OverHead} folders that outgrow their first 4 KB are read on in steps ({Format.Bytes(bytes)} read in all, in {reads:N0} reads; " +
                          $"each read on to the end of its cluster would make it {Format.Bytes(inOneGo)} or more)");
                else
                    check(big.FoldersInPieces >= 3 && reads < big.Folders * 2 + 40,
                          $"FAT32, 32 KB clusters: {big.FoldersInPieces} folders in pieces followed through the allocation table, whose pieces are fetched ahead for each level ({reads:N0} reads for {big.Folders} folders, {Format.Bytes(bytes)})");
            }
        }

        /// <summary>One read at a time or eight, neighbours merged or not: the same tree, in fewer reads when merged.</summary>
        static void Reading(Action<bool, string> check)
        {
            foreach (bool exfat in new[] { false, true })
            {
                var img = exfat ? ExFat(Tree(true), 0, true, false) : Fat(32, Tree(false), true);
                string Key(List<FatVolume.Entry> l) =>
                    string.Join("|", Enumerable.Range(1, l.Count - 1).Select(i => PathOf(l, i) + " " + l[i].Size + " " + l[i].Modified).OrderBy(x => x, StringComparer.Ordinal));
                var separate = Open(img);
                separate.MergeGap = -1;   // not even neighbours that touch
                string a = Key(separate.ReadTree(CancellationToken.None));
                var merged = Open(img);
                merged.MergeGap = 1 << 20;   // neighbours within 1 MB in one read, as on a spinning disk
                string b = Key(merged.ReadTree(CancellationToken.None));
                var parallel = Open(img);
                parallel.Parallelism = 8;
                string c = Key(parallel.ReadTree(CancellationToken.None));
                check(a == b && a == c && merged.Reads < separate.Reads,
                      $"{(exfat ? "exFAT" : "FAT32")}: read one piece at a time, neighbors together, or eight at once - the same tree " +
                      $"({separate.Reads} reads, {merged.Reads} merged, {parallel.Reads} eight at once)");
            }

            // 8 KB clusters: a folder of a few files is read only as far as its first 4 KB, not its whole cluster - and
            // the folder of 70 photos, longer than that, to its end
            var small = new List<Item>();
            for (int i = 0; i < 60; i++) small.Add(Folder("+Small " + i, T0, File("a.txt", 10, T0), File("b.txt", 20, T0)));
            var photos = Tree(true).Children.First(c => c.Name == "Holiday photos");
            small.Add(photos);
            var tree8 = Folder("", T0, small.ToArray());
            var v8 = Open(ExFat(tree8, 4, false, false));
            var list8 = v8.ReadTree(CancellationToken.None);
            var photos8 = list8.FindIndex(e => e.Name == "Holiday photos");
            long whole = 61 * 8192L;
            check(list8.Count == 1 + 61 + 120 + 70 && list8.Count(e => e.Parent == photos8) == 70 && v8.BytesRead < whole * 3 / 4,
                  $"exFAT with 8 KB clusters: folders read only as far as they go ({Format.Bytes(v8.BytesRead)} read for 61 folders of at least {Format.Bytes(whole)} in all; {list8.Count - 1} entries)");
        }

        static FatVolume Open(byte[] img) => FatVolume.Open((offset, buffer, count) => Buffer.BlockCopy(img, (int)offset, buffer, 0, count), out _);

        /// <summary>Everything as written, path by path.</summary>
        static void Same(Action<bool, string> check, byte[] img, Item root, string what, FatVolume.Kind kind, int clusterSize, bool exfat)
        {
            var v = Open(img);
            check(v != null && v.Type == kind && v.ClusterSize == clusterSize, $"{what}: read as {kind} with {clusterSize}-byte clusters" + (v == null ? " (not opened)" : $" (read as {v.Type}, {v.ClusterSize})"));
            if (v == null) return;
            var list = v.ReadTree(CancellationToken.None);
            var found = new Dictionary<string, FatVolume.Entry>(StringComparer.Ordinal);
            for (int i = 1; i < list.Count; i++) found[PathOf(list, i)] = list[i];
            var expected = new Dictionary<string, Item>(StringComparer.Ordinal);
            void Walk(Item f, string at) { foreach (var c in f.Children) { string p = at + "\\" + c.Name; expected[p] = c; if (c.Dir) Walk(c, p); } }
            Walk(root, "");
            var wrong = new List<string>();
            foreach (var kv in expected)
            {
                if (!found.TryGetValue(kv.Key, out var e)) { wrong.Add("missing " + kv.Key); continue; }
                var x = kv.Value;
                long alloc = x.Dir ? 0 : (x.Size + clusterSize - 1) / clusterSize * clusterSize;
                long modified = exfat ? x.Modified.ToFileTimeUtc() : x.Modified.AddSeconds(-(x.Modified.Second % 2)).ToFileTimeUtc();
                if (e.Size != (x.Dir ? 0 : x.Size) || e.Allocated != alloc || e.IsDirectory != x.Dir || e.Attributes != x.Attr || e.Modified != modified)
                    wrong.Add($"{kv.Key}: size {e.Size}/{x.Size}, alloc {e.Allocated}/{alloc}, attr {e.Attributes:X}/{x.Attr:X}, time {DateTime.FromFileTimeUtc(e.Modified):o}/{DateTime.FromFileTimeUtc(modified):o}");
            }
            foreach (var p in found.Keys) if (!expected.ContainsKey(p)) wrong.Add("extra " + p);
            check(wrong.Count == 0, $"{what}: {expected.Count} files and folders, every name, size, allocated size, time and attribute as written" +
                                    (wrong.Count == 0 ? "" : " - " + string.Join("; ", wrong.Take(4))));
            check(v.Damaged == (exfat ? 1 : 0), $"{what}: {(exfat ? "the one damaged entry set left out" : "nothing taken for damaged")} ({v.Damaged} damaged)");
            var holiday = list.FindIndex(e => e.Name == "Holiday photos");
            check(holiday > 0 && list.Count(e => e.Parent == holiday) == 70, $"{what}: the folder over many clusters has all 70 files");
        }

        static string PathOf(List<FatVolume.Entry> list, int i)
        {
            var parts = new List<string>();
            for (int k = i; k > 0; k = list[k].Parent) parts.Add(list[k].Name);
            parts.Reverse();
            return "\\" + string.Join("\\", parts);
        }

        static void OneFolder(Action<bool, string> check)
        {
            foreach (bool exfat in new[] { false, true })
            {
                var tree = Tree(exfat);
                var img = exfat ? ExFat(tree, 0, true, false) : Fat(32, tree, true);
                var v = Open(img);
                var deep = v.ReadTree(@"a\b\C", CancellationToken.None);   // any case, as Windows finds folders
                check(deep.Count == 4 && deep[1].Name == "d" && deep[3].Name == "deep.bin" && deep[3].Size == 4097,
                      $"{(exfat ? "exFAT" : "FAT32")}: one folder (a\\b\\c) read on its own: {deep.Count - 1} entries under it");
                var holiday = v.ReadTree("Holiday photos", CancellationToken.None);
                check(holiday.Count == 71 && holiday.Skip(1).All(e => e.Parent == 0), $"{(exfat ? "exFAT" : "FAT32")}: a folder over many clusters on its own: {holiday.Count - 1} files");
                bool refused = false;
                try { v.ReadTree("No such folder", CancellationToken.None); } catch (FatException) { refused = true; }
                check(refused, $"{(exfat ? "exFAT" : "FAT32")}: a folder that is not there is refused (the scan then reads it the standard way)");
            }
        }

        static void Broken(Action<bool, string> check)
        {
            Item Folder1(Item root, string name) => root.Children.First(c => c.Name == name);

            // a folder's chain pointing back at itself
            var t1 = Tree(false);
            var i1 = Fat(32, t1, false);
            var a = Folder1(t1, "a");
            SetFatEntry(i1, 32, a.First, a.First);
            string m1;
            try { Open(i1).ReadTree(CancellationToken.None); m1 = null; } catch (FatException ex) { m1 = ex.Message; }
            check(m1 != null, "FAT32: a folder chain that loops is refused (" + (m1 ?? "read without complaint") + ")");

            // a chain that leaves the volume
            var t2 = Tree(false);
            var i2 = Fat(32, t2, false);
            var b = Folder1(t2, "Holiday photos");
            SetFatEntry(i2, 32, b.First, 0x0FFFFF00);
            string m2;
            try { Open(i2).ReadTree(CancellationToken.None); m2 = null; } catch (FatException ex) { m2 = ex.Message; }
            check(m2 != null, "FAT32: a folder chain that leaves the volume is refused (" + (m2 ?? "read without complaint") + ")");

            // one folder's chain running on into another's: the other's clusters would be counted twice
            var t3 = Tree(false);
            var i3 = Fat(32, t3, false);
            SetFatEntry(i3, 32, Folder1(t3, "Empty folder").First, Folder1(t3, "a").First);
            string m3;
            try { Open(i3).ReadTree(CancellationToken.None); m3 = null; } catch (FatException ex) { m3 = ex.Message; }
            check(m3 != null, "FAT32: two folders sharing clusters are refused (" + (m3 ?? "read without complaint") + ")");

            // FAT32 with its tables not mirrored: the second one is in use and the first is out of date (blanked here)
            var t4 = Tree(false);
            var i4 = Fat(32, t4, true);
            int reserved = i4[14] | i4[15] << 8;
            long fatBytes = (long)(i4[36] | i4[37] << 8 | i4[38] << 16 | i4[39] << 24) * 512;
            Array.Clear(i4, reserved * 512 + 8, (int)fatBytes - 8);
            i4[40] = 0x81;   // mirroring off, table 1 active
            int n4 = -1;
            try { n4 = Open(i4).ReadTree(CancellationToken.None).Count; } catch (FatException) { }
            check(n4 == 89, $"FAT32 with mirroring off: the allocation table marked active is the one read ({n4 - 1} entries)");

            // not FAT at all
            var zeros = new byte[4096];
            check(Open(zeros) == null, "a volume of zeros is not taken for FAT");
            var ntfs = new byte[4096];
            Encoding.ASCII.GetBytes("NTFS    ").CopyTo(ntfs, 3);
            ntfs[11] = 0; ntfs[12] = 2; ntfs[13] = 8; ntfs[510] = 0x55; ntfs[511] = 0xAA;
            check(Open(ntfs) == null, "an NTFS boot sector is not taken for FAT");
        }

        /// <summary>The same files on FAT32 and on exFAT with the same cluster size: the same scan, entry for entry
        /// (through the tree the app shows, compared as two scans of one drive are).</summary>
        static void SameOnBoth(Action<bool, string> check)
        {
            var onFat = Tree(false);
            var onExFat = Tree(true);
            onFat.Children.RemoveAll(c => c.Name.StartsWith("www"));
            onExFat.Children.RemoveAll(c => c.Name.StartsWith("zzz"));
            var fat = Open(Fat(32, onFat, true)).ReadTree(CancellationToken.None);
            var ex = Open(ExFat(onExFat, 0, true, false)).ReadTree(CancellationToken.None);
            var a = FatScanner.Build(fat, @"F:\", SizeMetric.OnDisk, 30);
            var b = FatScanner.Build(ex, @"F:\", SizeMetric.OnDisk, 30);
            var diff = TreeDiff.Compare(a, b);
            check(diff.Same && a.Count == b.Count && a.Files[a.Root] == 80, $"the same files on FAT32 and exFAT: the same scan ({diff.Compared:N0} compared, {diff.Different} different, {diff.OnlyA}/{diff.OnlyB} on one side only; {a.Files[a.Root]} files)" +
                                     (diff.Same ? "" : " - " + string.Join("; ", diff.Samples.Take(3))));
            int deep = a.FindByPath(@"F:\a\b\c\d\e\deep.bin");
            check(deep >= 0 && a.Size[deep] == 4097, "the scan finds a file five folders deep by its path");
            // a name with a letter beyond Latin-1 is kept apart (two bytes a letter), the others one byte a letter: each
            // whole, the ones read after it too
            int wide = a.FindByPath(@"F:\Ünïcödé 📷 name.txt");
            var names = a.Children(a.Root).Select(a.GetName).OrderBy(s => s, StringComparer.Ordinal);
            var made = onFat.Children.Select(c => c.Name).OrderBy(s => s, StringComparer.Ordinal);
            check(wide >= 0 && a.NameStart[wide] < 0 && a.Children(a.Root).Count(c => a.NameStart[c] >= 0) == onFat.Children.Count - 1 &&
                  names.SequenceEqual(made), "names beyond Latin-1 are kept apart, whole, and every other name one byte a letter as it was made");
        }
    }
}
