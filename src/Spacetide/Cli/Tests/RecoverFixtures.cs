using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Recover;
using Spacetide.Core.Scanning;
using static Spacetide.Cli.FatImages;

namespace Spacetide.Cli
{
    /// <summary>
    /// Deleted files (--find-deleted), on made-up volumes held in memory and without administrator rights: an NTFS
    /// index with deleted records of every kind, FAT16/32 and exFAT volumes with files and a whole folder deleted the
    /// way Windows deletes them.  Each checks that what is deleted is found, that nothing still there is taken for
    /// deleted, and that every file is sorted by what became of its clusters - free, partly another file's, all
    /// another file's.  Also the Recycle Bin's notes (in the test folder) and the wording about SSDs.
    /// <para>What this proves is the bookkeeping.  That Windows leaves deleted records and entries the way they are
    /// made up here is checked on a real drive, by --find-deleted as an administrator.</para>
    /// </summary>
    static class RecoverFixtures
    {
        public static void Run(StringBuilder sb, string dir, Action<bool, string> check)
        {
            sb.AppendLine("-- deleted files: what a drive's own records still say (made-up volumes) --");
            Ntfs(check, dir);
            foreach (int bits in new[] { 12, 16, 32 }) Fat(check, bits);
            ExFat(check, 0);
            ExFat(check, 3);
            ExFatExtensions(check);
            Bin(System.IO.Path.Combine(dir, "bin"), check);
            Wording(check);
        }

        // ------------------------------------------------------------------ NTFS

        /// <summary>A small NTFS volume: 64 index records in clusters 4-19, files' contents from cluster 32 on.</summary>
        internal sealed class NtfsLab
        {
            public const int Rec = SyntheticMft.Rec, Cluster = 4096, Records = 64, MftAt = 4;
            public readonly int Clusters;
            public readonly byte[] Volume, ClustersInUse;
            public readonly byte[] RecordsInUse = new byte[Records / 8];

            public NtfsLab(int clusters = 256)
            {
                Clusters = clusters;
                Volume = new byte[clusters * Cluster];
                ClustersInUse = new byte[clusters / 8];
                for (int c = 0; c < MftAt + Records * Rec / Cluster; c++) Use(c);
                // every cluster a file could have holds something, unless a test blanks it
                for (int i = 32 * Cluster; i < Volume.Length; i++) Volume[i] = (byte)(i % 251 + 1);
            }

            public void Use(int cluster, int count = 1)
            {
                for (int c = cluster; c < cluster + count; c++) ClustersInUse[c >> 3] |= (byte)(1 << (c & 7));
            }

            public void Fill(int cluster, params byte[] start) => Array.Copy(start, 0, Volume, cluster * Cluster, start.Length);

            public void Blank(int cluster, int count = 1) => Array.Clear(Volume, cluster * Cluster, count * Cluster);

            public static ulong Ref(int record, ushort seq) => (uint)record | (ulong)seq << 48;

            /// <summary>A record with its dates and one name (none for a further part of a file).</summary>
            public SyntheticMft.Writer Begin(int no, ushort seq, bool inUse, bool dir, ulong parent, string name, ulong baseRef = 0, byte space = 1, long nameSize = 0, long lsn = 0)
            {
                var w = new SyntheticMft.Writer(no, seq, (ushort)((inUse ? 1 : 0) | (dir ? 2 : 0)), baseRef);
                w.Put(8, lsn, 8);
                if (inUse) RecordsInUse[no >> 3] |= (byte)(1 << (no & 7));
                if (name == null) return w;
                var info = new byte[0x30];
                long time = new DateTime(2025, 3, 1, 12, 0, 0, DateTimeKind.Utc).AddDays(no).ToFileTimeUtc();
                for (int k = 0; k < 4; k++) BitConverter.GetBytes(time).CopyTo(info, k * 8);
                w.Resident(0x10, info);
                var v = new byte[0x42 + name.Length * 2];
                BitConverter.GetBytes(parent).CopyTo(v, 0);
                BitConverter.GetBytes(nameSize).CopyTo(v, 0x30);
                v[0x40] = (byte)name.Length;
                v[0x41] = space;
                Encoding.Unicode.GetBytes(name, 0, name.Length, v, 0x42);
                w.Resident(0x30, v);
                return w;
            }

            public void End(SyntheticMft.Writer w, bool torn = false)
            {
                var b = w.Done();
                if (torn) b[510] ^= 0xFF;       // the first sector's check value: a record caught half-written
                Array.Copy(b, 0, Volume, MftAt * Cluster + BitConverter.ToInt32(b, 0x2C) * Rec, Rec);
            }

            /// <summary>A whole file: its record with contents of <paramref name="clusters"/> clusters at <paramref name="lcn"/>.</summary>
            public void File(int no, ushort seq, bool inUse, ulong parent, string name, int lcn, int clusters, long size = -1, long lsn = 0)
            {
                var w = Begin(no, seq, inUse, false, parent, name, lsn: lsn);
                w.Outside(0x80, (long)clusters * Cluster, size >= 0 ? size : (long)clusters * Cluster - 100, null, lcn, clusters);
                End(w);
                if (inUse) Use(lcn, clusters);
            }

            static int LastData(byte[] b)
            {
                int found = -1;
                for (int at = 0x38; at + 8 < b.Length;)
                {
                    int len = BitConverter.ToInt32(b, at + 4);
                    if (len <= 0) break;
                    if (BitConverter.ToUInt32(b, at) == 0x80) found = at;
                    at += len;
                }
                return found;
            }

            /// <summary>Rewrites where the record's contents lie: runs as NTFS packs them (a length and a distance from
            /// the run before, here a byte each), for the part of the contents from <paramref name="startVcn"/> on.</summary>
            public static void Runs(SyntheticMft.Writer w, long startVcn, long lastVcn, params byte[] packed)
            {
                int a = LastData(w.B), at = a + BitConverter.ToUInt16(w.B, a + 0x20);
                Array.Clear(w.B, at, 8);
                packed.CopyTo(w.B, at);
                w.Put(a + 0x10, startVcn, 8);
                w.Put(a + 0x18, lastVcn, 8);
            }

            public static void AttributeFlags(SyntheticMft.Writer w, int flags) => w.Put(LastData(w.B) + 0x0C, flags, 2);

            public MftImage Image(bool withMap = true) =>
                new MftImage { Bytes = Volume, Records = Records, MftRuns = new[] { new long[] { 0, MftAt, Records * Rec / Cluster } }, Bitmap = withMap ? RecordsInUse : null, TotalClusters = Clusters };
        }

        /// <summary>The Recycle Bin's note about an item, in the layout of Windows 10 and later (2) or before (1).</summary>
        internal static byte[] BinNote(int version, long size, DateTime recycledUtc, string original)
        {
            var b = new byte[version == 2 ? 28 + (original.Length + 1) * 2 : 544];
            BitConverter.GetBytes((long)version).CopyTo(b, 0);
            BitConverter.GetBytes(size).CopyTo(b, 8);
            BitConverter.GetBytes(recycledUtc.ToFileTimeUtc()).CopyTo(b, 16);
            if (version == 2) BitConverter.GetBytes(original.Length + 1).CopyTo(b, 24);
            Encoding.Unicode.GetBytes(original, 0, original.Length, b, version == 2 ? 28 : 24);
            return b;
        }

        static void Ntfs(Action<bool, string> check, string dir)
        {
            var lab = new NtfsLab();
            ulong root = NtfsLab.Ref(5, 5), docs = NtfsLab.Ref(16, 3), userBin = NtfsLab.Ref(42, 1);
            string[] system = { "$MFT", "$MFTMirr", "$LogFile", "$Volume", "$AttrDef", ".", "$Bitmap", "$Boot", "$BadClus", "$Secure", "$UpCase", "$Extend" };
            for (int r = 0; r < 16; r++) lab.End(lab.Begin(r, (ushort)(r == 0 ? 1 : r), true, r == 5 || r == 11, root, r < system.Length ? system[r] : null));

            // what is there: none of it may be listed
            lab.End(lab.Begin(16, 3, true, true, root, "Docs"));
            lab.File(17, 1, true, docs, "keep.txt", 40, 2);
            var reuser = lab.Begin(30, 9, true, false, docs, "reuser.bin");     // a record that was another file's before
            reuser.Resident(0x80, new byte[20]);
            lab.End(reuser);
            lab.File(39, 1, true, docs, "taker.bin", 62, 2);
            lab.File(40, 1, true, docs, "squatter.bin", 70, 2);
            lab.End(lab.Begin(41, 1, true, true, root, "$Recycle.Bin"));
            lab.End(lab.Begin(42, 1, true, true, NtfsLab.Ref(41, 1), "S-1-5-21-1"));

            // deleted, by what became of the clusters (a record freed counts one up: these were use 1, are 2 now)
            lab.File(18, 2, false, docs, "free.jpg", 50, 3, lsn: 500);
            lab.Fill(50, 0xFF, 0xD8, 0xFF, 0xE0);
            lab.File(19, 2, false, docs, "partly.bin", 60, 4);                  // 62 and 63 are taker.bin's now
            lab.File(20, 2, false, docs, "gone.bin", 70, 2);                    // both are squatter.bin's now
            var tiny = lab.Begin(21, 2, false, false, docs, "tiny.txt");
            tiny.Resident(0x80, Encoding.ASCII.GetBytes("a note small enough to sit inside its index record"));
            lab.End(tiny);
            var empty = lab.Begin(25, 2, false, false, docs, "empty.txt");
            empty.Resident(0x80, new byte[0]);
            lab.End(empty);
            var two = lab.Begin(26, 2, false, false, docs, "twopieces.bin");
            two.Outside(0x80, 4 * 4096, 4 * 4096 - 7, null, 80, 2);
            NtfsLab.Runs(two, 0, 3, 0x11, 2, 80, 0x11, 2, 10);                  // 2 clusters at 80, 2 more 10 further on
            lab.End(two);
            lab.File(27, 2, false, docs, "trimmed.png", 100, 2);
            lab.Blank(100, 2);                                                  // as an SSD leaves them
            lab.File(53, 2, false, docs, "wrong.jpg", 160, 1);
            lab.Fill(160, (byte)'P', (byte)'K', 3, 4);                          // a zip archive lies there now
            lab.File(54, 2, false, docs, "halfzero.png", 164, 2);
            lab.Blank(164);

            // two deleted files that both had clusters 111 and 112: the one changed later is the one still there
            lab.File(28, 2, false, docs, "older.doc", 110, 3, lsn: 100);
            lab.File(29, 2, false, docs, "newer.doc", 111, 2, lsn: 200);
            lab.Fill(111, 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1);

            // where they were: a deleted folder still named, and a folder whose record is another file's now
            lab.End(lab.Begin(22, 5, false, true, docs, "Old"));
            lab.File(23, 2, false, NtfsLab.Ref(22, 4), "inside.dat", 76, 1);
            lab.File(24, 2, false, NtfsLab.Ref(30, 2), "orphan.dat", 78, 1);

            // a file in so many pieces that its list of clusters is in two further records, deleted with it
            var many = lab.Begin(31, 3, false, false, docs, "manypieces.iso");
            many.Resident(0x20, new byte[0x20]);
            lab.End(many);
            var part1 = lab.Begin(32, 2, false, false, 0, null, NtfsLab.Ref(31, 2));
            part1.Outside(0x80, 5 * 4096, 5 * 4096 - 480, null, 120, 2);
            NtfsLab.Runs(part1, 0, 1, 0x11, 2, 120);
            lab.End(part1);
            var part2 = lab.Begin(33, 2, false, false, 0, null, NtfsLab.Ref(31, 2));
            part2.Outside(0x80, 0, 0, null, 130, 3);
            NtfsLab.Runs(part2, 2, 4, 0x21, 3, 130, 0);                         // 3 clusters at 130 (two bytes: one alone would read as negative)
            lab.End(part2);
            var stale = lab.Begin(50, 2, false, false, 0, null, NtfsLab.Ref(31, 0x55));   // of an earlier file in record 31
            stale.Outside(0x80, 4096, 4096, null, 200, 1);
            lab.End(stale);
            var lost = lab.Begin(34, 2, false, false, docs, "lostlist.bin", nameSize: 90000);
            lost.Resident(0x20, new byte[0x20]);                                // its further records are gone
            lab.End(lost);

            // an emptied Recycle Bin: a file and a folder, each with the note that says where it came from
            var note = lab.Begin(38, 2, false, false, userBin, "$IABC123.jpg");
            note.Resident(0x80, BinNote(2, 8000, DateTime.UtcNow, @"X:\Photos\beach.jpg"));
            lab.End(note);
            lab.File(43, 2, false, userBin, "$RABC123.jpg", 140, 2, 8000);
            lab.Fill(140, 0xFF, 0xD8, 0xFF, 0xE1);
            lab.End(lab.Begin(44, 2, false, true, userBin, "$RDEF456"));
            var note2 = lab.Begin(45, 2, false, false, userBin, "$IDEF456");
            note2.Resident(0x80, BinNote(1, 123456, DateTime.UtcNow, @"X:\Projects\old"));
            lab.End(note2);
            var inBin = lab.Begin(46, 2, false, false, NtfsLab.Ref(44, 1), "notes.txt");
            inBin.Resident(0x80, new byte[300]);
            lab.End(inBin);

            // odd ones
            var packed = lab.Begin(47, 2, false, false, docs, "packed.log");
            packed.Outside(0x80, 2 * 4096, 7000, null, 150, 2);
            NtfsLab.AttributeFlags(packed, 1);                                  // compressed by NTFS
            lab.End(packed);
            var norun = lab.Begin(48, 2, false, false, docs, "norun.dat", nameSize: 5000);
            norun.Outside(0x80, 0, 0);                                          // had contents once; the record no longer says where
            lab.End(norun);
            lab.File(49, 2, false, docs, "faraway.bin", 5000, 1);               // clusters the volume does not have
            var dos = lab.Begin(51, 2, false, false, docs, "SHORTN~1.TXT", space: 2);
            dos.Resident(0x80, new byte[40]);
            lab.End(dos);

            // not to be taken for deleted files
            lab.End(lab.Begin(35, 1, false, false, 0, null));                   // never used
            var between = lab.Begin(36, 2, false, false, docs, "between.tmp");  // the record says free, the map of records in use
            between.Resident(0x80, new byte[10]);
            lab.End(between);
            lab.RecordsInUse[36 >> 3] |= 1 << (36 & 7);
            var torn = lab.Begin(37, 2, false, false, docs, "torn.tmp");
            torn.Resident(0x80, new byte[10]);
            lab.End(torn, torn: true);

            var want = new Dictionary<string, Verdict>
            {
                ["free.jpg"] = Verdict.AllFree, ["partly.bin"] = Verdict.PartlyReused, ["gone.bin"] = Verdict.AllReused, ["tiny.txt"] = Verdict.InRecord,
                ["empty.txt"] = Verdict.Empty, ["twopieces.bin"] = Verdict.AllFree, ["trimmed.png"] = Verdict.AllFree, ["wrong.jpg"] = Verdict.AllFree,
                ["halfzero.png"] = Verdict.AllFree, ["older.doc"] = Verdict.Superseded, ["newer.doc"] = Verdict.AllFree, ["Old"] = Verdict.Folder,
                ["inside.dat"] = Verdict.AllFree, ["orphan.dat"] = Verdict.AllFree, ["manypieces.iso"] = Verdict.AllFree, ["lostlist.bin"] = Verdict.NotRecorded,
                ["$IABC123.jpg"] = Verdict.InRecord, ["$RABC123.jpg"] = Verdict.AllFree, ["$RDEF456"] = Verdict.Folder, ["$IDEF456"] = Verdict.InRecord,
                ["notes.txt"] = Verdict.InRecord, ["packed.log"] = Verdict.AllFree, ["norun.dat"] = Verdict.NotRecorded, ["faraway.bin"] = Verdict.NotRecorded,
                ["SHORTN~1.TXT"] = Verdict.InRecord,
            };

            var scan = NtfsMftScanner.FindDeletedInImage(lab.Image(), lab.ClustersInUse);
            var d = scan.Files;
            var at = new Dictionary<string, int>();
            for (int i = 0; i < d.Count; i++) at[d.NameOf(i)] = i;
            string Listing(DeletedFiles f) => string.Join("|", Enumerable.Range(0, f.Count).Select(i => f.Record[i] + " " + f.NameOf(i) + " " + f.Class[i] + " " + f.PathOf(i, out _)));

            var extra = at.Keys.Where(n => !want.ContainsKey(n)).ToList();
            var missing = want.Keys.Where(n => !at.ContainsKey(n)).ToList();
            check(extra.Count == 0 && missing.Count == 0 && d.Count == want.Count,
                  $"NTFS: all {want.Count} deleted files and folders of a made-up index are found, and none of the 23 records in use is taken for one" +
                  (extra.Count + missing.Count == 0 ? "" : $" - not expected: {string.Join(", ", extra)}; missing: {string.Join(", ", missing)}"));
            if (missing.Count > 0) return;
            var candidates = DeletedSearch.From(scan).Candidates();
            int emptyAt = at["empty.txt"];
            var emptyCopy = candidates.Contains(emptyAt) ? Recovery.Restore(d, emptyAt, scan.ClusterSize, scan.Read, dir) : null;
            check(emptyCopy?.Path == System.IO.Path.Combine(dir, "Docs", "empty.txt") && new System.IO.FileInfo(emptyCopy.Path).Length == 0 &&
                  emptyCopy.Whole && !candidates.Contains(at["Old"]), "a deleted empty file is offered and restored under its original name and folder");
            var wrong = want.Where(kv => d.Class[at[kv.Key]] != kv.Value).Select(kv => $"{kv.Key} is {d.Class[at[kv.Key]]}, not {kv.Value}").ToList();
            check(wrong.Count == 0, "NTFS: each is sorted by what became of its clusters - inside the record, all free, partly another file's, all another file's, no longer recorded" +
                                    (wrong.Count == 0 ? "" : " - " + string.Join("; ", wrong)));
            int partly = at["partly.bin"], twoAt = at["twopieces.bin"], manyAt = at["manypieces.iso"];
            check(d.ClustersHad[partly] == 4 && d.InUseNow[partly] == 2 && d.ClustersHad[twoAt] == 4 && d.RunCount[twoAt] == 2 && d.InUseNow[twoAt] == 0,
                  $"NTFS: the clusters are counted one by one ({d.InUseNow[partly]} of {d.ClustersHad[partly]} of a file in one piece are another file's now; a file in two pieces has {d.ClustersHad[twoAt]}, all free)");
            check(d.TakenLater[at["older.doc"]] == 2 && d.TakenLater[at["newer.doc"]] == 0,
                  "NTFS: of two deleted files that had the same clusters, only the one changed later can still have its contents there");
            check(scan.FromExtensions == 1 && d.ClustersHad[manyAt] == 5 && d.RunCount[manyAt] == 2 && d.Size[manyAt] == 5 * 4096 - 480 && scan.ListIncomplete == 1 && scan.Extensions == 3,
                  $"NTFS: a file whose list of clusters is in further records is put together from them ({d.ClustersHad[manyAt]} clusters), leftovers of an earlier file in the same record left out; one whose further records are gone is not guessed at");
            check(scan.NeverUsed == 1 && scan.Disagree == 1 && scan.Damaged == 1 && scan.NoRuns == 1 && d.Size[at["norun.dat"]] == 5000,
                  $"NTFS: left alone - a record never used, one whose mark and the map of records disagree, one caught half-written ({scan.NeverUsed}, {scan.Disagree}, {scan.Damaged}); a record that no longer says where the contents were is counted as such");
            check(d.Has(at["packed.log"], DeletedFiles.Compressed) && !d.Has(at["free.jpg"], DeletedFiles.Compressed), "NTFS: a file NTFS had compressed is marked as such");

            string P(string name, out int kind) => d.PathOf(at[name], out kind);
            bool paths = P("free.jpg", out int k1) == @"X:\Docs\free.jpg" && k1 == DeletedFiles.PathKnown &&
                         P("inside.dat", out int k2) == @"X:\Docs\Old\inside.dat" && k2 == DeletedFiles.PathThroughDeleted &&
                         P("orphan.dat", out int k3) == @"?\orphan.dat" && k3 == DeletedFiles.PathLost &&
                         P("Old", out int k4) == @"X:\Docs\Old" && k4 == DeletedFiles.PathKnown;
            check(paths, "NTFS: the path is given in full when the folder is still there, through a deleted folder that is still named, and not at all when the folder's record is another file's now" +
                         (paths ? "" : $" - {P("free.jpg", out _)} | {P("inside.dat", out _)} | {P("orphan.dat", out _)} | {P("Old", out _)}"));
            bool binNames = scan.BinNames == 2 && P("$RABC123.jpg", out int k5) == @"X:\Photos\beach.jpg" && k5 == DeletedFiles.PathKnown && P("notes.txt", out _) == @"X:\Projects\old\notes.txt";
            check(binNames, "NTFS: items of an emptied Recycle Bin get their old name and place back from the bin's own notes, what was inside a recycled folder too" +
                            (binNames ? "" : $" - {scan.BinNames}: {P("$RABC123.jpg", out _)} | {P("notes.txt", out _)}"));

            var s = scan.Sample;
            check(s != null && s.Files == 11 && s.Zeros == 1 && s.FirstZero == 1 && s.Matches == 3 && s.Differs == 1 && s.OtherData == 5 && s.Unreadable == 0,
                  "NTFS: reading the first and last cluster of the \"all free\" files tells an erased one, a half-erased one, three that begin as their type does (one by the name the bin's note gave it), and one written over by something else" +
                  (s == null ? " - no sample" : $" ({s.Files} read: {s.Zeros} zeros, {s.FirstZero} zeros at the start, {s.Matches} match, {s.Differs} differ, {s.OtherData} other)"));

            // several readers, the index handed out a cluster at a time: the same list every time
            string first = Listing(d);
            int differing = 0;
            NtfsMftScanner.ChunkBytesForTests = 4096;
            try
            {
                for (int i = 0; i < 6; i++)
                    if (Listing(NtfsMftScanner.FindDeletedInImage(lab.Image(), lab.ClustersInUse, 0).Files) != first) differing++;
            }
            finally { NtfsMftScanner.ChunkBytesForTests = 0; }
            check(differing == 0, "NTFS: read in small pieces by several readers at once, six times over: the same list every time" + (differing == 0 ? "" : $" - {differing} of 6 differ"));

            // Cluster 6 of the index (records 24-27) cannot be read. The other clusters are unchanged.
            var gap = lab.Image();
            gap.MftRuns = new[] { new long[] { 0, NtfsLab.MftAt, 6 }, new long[] { 6, lab.Clusters, 1 }, new long[] { 7, NtfsLab.MftAt + 7, 9 } };
            using (var partial = NtfsMftScanner.FindDeletedInImage(gap, lab.ClustersInUse, 0))
                check(partial.ReadErrors == 1 && partial.BytesRead == 15 * NtfsLab.Cluster &&
                      partial.Files.Record.Take(partial.Files.Count).SequenceEqual(d.Record.Take(d.Count).Where(r => r < 24 || r >= 28)),
                      "an unreadable cluster in the NTFS index leaves every readable deleted record on both sides available");
            gap.MftRuns = new[] { new long[] { 0, NtfsLab.MftAt, 6 }, new long[] { 6, lab.Clusters, 5 }, new long[] { 11, NtfsLab.MftAt + 11, 5 } };
            NtfsMftScanner.ChunkBytesForTests = NtfsLab.Cluster;
            try
            {
                using (var partial = NtfsMftScanner.FindDeletedInImage(gap, lab.ClustersInUse, 0))
                    check(partial.ReadErrors == 5 && partial.BytesRead == 11 * NtfsLab.Cluster &&
                          partial.Files.Record.Take(partial.Files.Count).SequenceEqual(d.Record.Take(d.Count).Where(r => r < 24 || r >= 44)),
                          "NTFS: an index with five of sixteen reads entirely unavailable still returns the surviving records");
            }
            finally { NtfsMftScanner.ChunkBytesForTests = 0; }

            // an index without its map of records in use goes by the records' own marks
            var noMap = NtfsMftScanner.FindDeletedInImage(lab.Image(withMap: false), lab.ClustersInUse, 0).Files;
            var noMapNames = Enumerable.Range(0, noMap.Count).Select(noMap.NameOf).ToList();
            check(noMap.Count == want.Count + 1 && noMapNames.Contains("between.tmp") && !noMapNames.Contains("keep.txt"),
                  "NTFS: without the map of records in use, the records' own marks decide (one more deleted file, still none that is there)");

            // Windows' record of changes: the time of deletion goes to the file whose record is still its own
            var j = new DeleteJournal();
            long now = DateTime.UtcNow.ToFileTimeUtc(), minute = 600_000_000L;
            j.Add((long)NtfsLab.Ref(18, 1), (long)docs, now - 5 * minute, false);          // free.jpg, deleted as use 1 of record 18
            j.Add((long)NtfsLab.Ref(30, 2), (long)docs, now - 120 * minute, false);        // its record is reuser.bin's now
            j.Add((long)NtfsLab.Ref(19, 7), (long)docs, now - 3 * 24 * 60 * minute, false); // record 19 is a later file's leftover
            j.Add((long)NtfsLab.Ref(22, 4), (long)docs, now - 5 * minute, true);           // a folder
            var joined = j.Join(d, now);
            check(joined.Deleted.SequenceEqual(new[] { 1, 1, 1, 0 }) && joined.RecordThere.SequenceEqual(new[] { 1, 0, 0, 0 }) && joined.CountedUp == 1 &&
                  joined.ByVerdict[0, (int)Verdict.AllFree] == 1 && d.DeletedAt[at["free.jpg"]] == now - 5 * minute && d.DeletedAt[at["partly.bin"]] == 0,
                  "NTFS: a deletion named by Windows' record of changes gives its time to the file whose record is still its own, and to no other");

            // ... and it still names a deleted folder whose own record is another file's by now (record 30 here)
            j.Add((long)NtfsLab.Ref(30, 2), (long)NtfsLab.Ref(22, 4), now - 5 * minute, true, "Trip");
            d.Journal = j;
            bool named = P("orphan.dat", out int k6) == @"X:\Docs\Old\Trip\orphan.dat" && k6 == DeletedFiles.PathThroughDeleted && P("free.jpg", out _) == @"X:\Docs\free.jpg";
            d.Journal = new DeleteJournal();
            bool notNamed = P("orphan.dat", out int k7) == @"?\orphan.dat" && k7 == DeletedFiles.PathLost;
            d.Journal = null;
            check(named && notNamed, "NTFS: a deleted folder whose record is another file's by now is still named by Windows' record of changes, and the folders above it by their own records; " +
                                     "when the record of changes does not name it either, the folder is said to be not known");
        }

        // ------------------------------------------------------------------ FAT12/16/32

        internal static readonly DateTime T0 = new DateTime(2024, 7, 15, 14, 32, 6, DateTimeKind.Utc);

        internal sealed class FatLab
        {
            public readonly byte[] Img;
            public readonly int Bits;
            readonly long _fat, _first, _data;

            public FatLab(byte[] img, int bits)
            {
                Img = img;
                Bits = bits;
                int reserved = U16(14), fats = img[16], rootEntries = U16(17);
                long fatSectors = U16(22) != 0 ? U16(22) : U32(36);
                _fat = reserved * 512L;
                _first = (reserved + fats * fatSectors) * 512;         // the fixed root folder of FAT12/16, else the clusters
                _data = _first + rootEntries * 32L;
            }

            int U16(long at) => Img[at] | Img[at + 1] << 8;
            long U32(long at) => (uint)(Img[at] | Img[at + 1] << 8 | Img[at + 2] << 16 | Img[at + 3] << 24);
            uint EndMark => Bits == 12 ? 0xFFFu : Bits == 16 ? 0xFFFFu : 0x0FFFFFFFu;

            uint Next(uint c)
            {
                if (Bits == 12) { int raw = U16(_fat + c + c / 2); return (uint)((c & 1) != 0 ? raw >> 4 : raw & 0xFFF); }
                return Bits == 16 ? (uint)U16(_fat + c * 2) : (uint)U32(_fat + c * 4) & 0x0FFFFFFF;
            }

            public long ClusterOffset(uint c) => _data + (c - 2) * 512L;

            int Find(Item item)
            {
                for (long at = _first; at + 32 <= Img.Length; at += 32)
                {
                    int attr = Img[at + 11];
                    if (Img[at] == 0 || Img[at] == 0xE5 || Img[at] == '.' || (attr & 0x3F) == 0x0F || (attr & 0x08) != 0 || ((attr & 0x10) != 0) != item.Dir) continue;
                    if (U16(at + 26) != (item.First & 0xFFFF) || (Bits == 32 && U16(at + 20) != item.First >> 16) || U32(at + 28) != (item.Dir ? 0 : item.Size)) continue;
                    return (int)at;
                }
                throw new InvalidOperationException("the test's own file " + item.Name + " is not on the made-up volume");
            }

            /// <summary>Deletes as Windows does on FAT: E5 over the first byte of the entry and of each part of its
            /// long name, and the chain wiped from the table.</summary>
            public void Delete(Item item)
            {
                int at = Find(item);
                Img[at] = 0xE5;
                for (int p = at - 32; p >= 0 && (Img[p + 11] & 0x3F) == 0x0F && Img[p] != 0xE5; p -= 32)
                {
                    bool last = (Img[p] & 0x40) != 0;
                    Img[p] = 0xE5;
                    if (last) break;
                }
                for (uint c = item.First; c >= 2;)
                {
                    uint next = Next(c);
                    SetFatEntry(Img, Bits, c, 0);
                    if (next < 2 || next >= (EndMark & ~7u)) break;
                    c = next;
                }
            }

            /// <summary>A cluster given to another file since.</summary>
            public void Reuse(uint cluster) => SetFatEntry(Img, Bits, cluster, EndMark);
        }

        internal static FatDeleted ReadFat(byte[] img, out string why) =>
            FatDeleted.Read((offset, buffer, count) => Buffer.BlockCopy(img, (int)offset, buffer, 0, count), @"X:\", CancellationToken.None, 200, out why);

        static void Fat(Action<bool, string> check, int bits)
        {
            Item readme = File("README.TXT", 1200, T0), report = File("report final.docx", 5000, T0), lower = File("lower.txt", 900, T0), note = File("NOTE.TXT", 300, T0);
            Item img1 = File("IMG_0001.jpg", 3000, T0), img2 = File("IMG_0002 long name.jpg", 2500, T0), keepMe = File("keep me.txt", 700, T0);
            Item photos = Folder("Holiday photos", T0, img1, img2, keepMe);
            var root = Folder("", T0, readme, report, lower, note, File("stays.bin", 2000, T0), photos, Folder("Kept", T0, File("inside.txt", 600, T0)));
            var lab = new FatLab(FatImages.Fat(bits, root, fragment: false), bits);
            string what = "FAT" + bits;

            var before = ReadFat(lab.Img, out string why);
            // FatImages leaves one deleted, empty entry in every folder: those are all there is to find so far
            check(before != null && before.Files.Count == 3 && before.Files.CountBy[(int)Verdict.Empty] == 3,
                  $"{what}: before anything is deleted, none of the files that are there is taken for deleted" + (before == null ? " - " + why : $" ({before.Files.Count} old empty entries)"));

            lab.Delete(readme);
            lab.Delete(report);
            for (uint c = report.First + 2; c < report.First + 5; c++) lab.Reuse(c);
            lab.Delete(lower);
            lab.Reuse(lower.First);
            lab.Reuse(lower.First + 1);
            lab.Delete(note);
            foreach (var f in new[] { img1, img2, keepMe }) lab.Delete(f);
            lab.Delete(photos);
            Array.Copy(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }, 0, lab.Img, lab.ClusterOffset(img2.First), 4);    // the only file here with contents written

            var res = ReadFat(lab.Img, out why);
            check(res != null, $"{what}: the volume with deleted files is read" + (res == null ? " - " + why : ""));
            if (res == null) return;
            var d = res.Files;
            var at = new Dictionary<string, int>();
            for (int i = 0; i < d.Count; i++) at[d.PathOf(i, out _)] = i;
            var want = new Dictionary<string, Verdict>
            {
                [@"X:\_EADME.TXT"] = Verdict.AllFree, [@"X:\report final.docx"] = Verdict.PartlyReused, [@"X:\_ower.txt"] = Verdict.AllReused, [@"X:\_OTE.TXT"] = Verdict.AllFree,
                [@"X:\Holiday photos"] = Verdict.Folder, [@"X:\Holiday photos\_MG_0001.jpg"] = Verdict.AllFree, [@"X:\Holiday photos\IMG_0002 long name.jpg"] = Verdict.AllFree,
                [@"X:\Holiday photos\keep me.txt"] = Verdict.AllFree,
                [@"X:\_DELETED.TXT"] = Verdict.Empty, [@"X:\Holiday photos\_DELETED.TXT"] = Verdict.Empty, [@"X:\Kept\_DELETED.TXT"] = Verdict.Empty,
            };
            var wrong = want.Where(kv => !at.TryGetValue(kv.Key, out int i) || d.Class[i] != kv.Value)
                            .Select(kv => kv.Key + (at.TryGetValue(kv.Key, out int i) ? " is " + d.Class[i] : " missing")).ToList();
            var extra = at.Keys.Where(p => !want.ContainsKey(p)).ToList();
            check(wrong.Count == 0 && extra.Count == 0,
                  $"{what}: four deleted files and a deleted folder with its three files are found - long names whole, 8.3 names without their first letter - each sorted by what became of its clusters, and nothing that is there is listed" +
                  (wrong.Count + extra.Count == 0 ? "" : $" - {string.Join("; ", wrong)}; not expected: {string.Join(", ", extra)}"));
            if (wrong.Count > 0) return;
            int rep = at[@"X:\report final.docx"], rd = at[@"X:\_EADME.TXT"], nt = at[@"X:\_OTE.TXT"], inFolder = at[@"X:\Holiday photos\keep me.txt"];
            d.PathOf(inFolder, out int kind);
            check(d.ClustersHad[rep] == 10 && d.InUseNow[rep] == 3 && d.Has(rd, DeletedFiles.FirstLetterLost) && !d.Has(rep, DeletedFiles.FirstLetterLost) &&
                  d.Has(rd, DeletedFiles.OnePieceAssumed) && !d.Has(nt, DeletedFiles.OnePieceAssumed) && kind == DeletedFiles.PathThroughDeleted && res.DeletedFolders == 1,
                  $"{what}: 3 of a file's 10 clusters are another file's now; a file of more than one cluster is marked \"if it was in one piece\", one of a single cluster is not; files of a deleted folder are found in what its clusters still hold");
            check(res.Sample != null && res.Sample.Matches == 1 && res.Sample.Zeros == res.Sample.Files - 1 && res.Sample.Files == 5,
                  $"{what}: of the \"all free\" files read, the one whose clusters hold a picture begins as one, the others (never written here) are zeros" +
                  (res.Sample == null ? "" : $" ({res.Sample.Files} read, {res.Sample.Matches} match, {res.Sample.Zeros} zeros)"));
            if (bits == 32)
                check(res.DeletedWithData == 7 && res.DeletedUpperZero == 7 && res.LiveWithData == 2,
                      $"FAT32: the upper halves of first clusters are counted, deleted and not ({res.DeletedUpperZero} of {res.DeletedWithData}, {res.LiveUpperZero} of {res.LiveWithData})");

            // folders in pieces: a file that is there is still never listed
            var root2 = Folder("", T0, File("a.txt", 800, T0), File("gone soon.txt", 800, T0), Folder("Many", T0, Enumerable.Range(0, 60).Select(i => File($"file number {i}.dat", 600, T0)).ToArray()));
            var lab2 = new FatLab(FatImages.Fat(bits, root2, fragment: true), bits);
            lab2.Delete(root2.Children[1]);
            lab2.Delete(root2.Children[2].Children[7]);
            var res2 = ReadFat(lab2.Img, out why);
            var paths2 = res2 == null ? new List<string>() : Enumerable.Range(0, res2.Files.Count).Where(i => res2.Files.Size[i] > 0).Select(i => res2.Files.PathOf(i, out _)).ToList();
            check(paths2.Count == 2 && paths2.Contains(@"X:\gone soon.txt") && paths2.Contains(@"X:\Many\file number 7.dat"),
                  $"{what}, folders in pieces: the two deleted files are found, in a folder of 60 too, and none of the 60 others" + (res2 == null ? " - " + why : " (" + string.Join(", ", paths2) + ")"));
        }

        // ------------------------------------------------------------------ exFAT

        internal sealed class ExLab
        {
            public readonly byte[] Img;
            readonly int _cs;
            readonly long _fat, _heap, _map;
            readonly uint _clusters;

            /// <summary>FatImages writes no map of the clusters in use (the scan does not need one): made here, from
            /// where the items were put, in the volume's last clusters, and named in the root folder as exFAT does.</summary>
            public ExLab(byte[] img, Item root)
            {
                Img = img;
                _cs = 512 << img[109];
                _fat = U32(80) * 512;
                _heap = U32(88) * 512;
                _clusters = (uint)U32(92);
                int mapBytes = (int)(_clusters + 7) / 8, mapClusters = (mapBytes + _cs - 1) / _cs;
                uint first = _clusters + 2 - (uint)mapClusters;
                _map = Offset(first);
                for (uint c = first; c < first + mapClusters; c++)
                {
                    W32(_fat + c * 4, c + 1 < first + mapClusters ? c + 1 : 0xFFFFFFFF);
                    Mark(c, true);
                }
                void Walk(Item item)
                {
                    foreach (uint c in ClustersOf(item)) Mark(c, true);
                    foreach (var child in item.Children) Walk(child);
                }
                Walk(root);
                for (long at = Offset(root.First); ; at += 32)
                {
                    if (Img[at] != 0x81) continue;
                    W32(at + 20, first);
                    W32(at + 24, (uint)mapBytes);
                    break;
                }
            }

            long U32(long at) => (uint)(Img[at] | Img[at + 1] << 8 | Img[at + 2] << 16 | Img[at + 3] << 24);
            void W32(long at, uint v) { for (int i = 0; i < 4; i++) Img[at + i] = (byte)(v >> (8 * i)); }
            public long Offset(uint c) => _heap + (c - 2) * (long)_cs;

            public void Mark(uint cluster, bool inUse)
            {
                long at = _map + (cluster - 2) / 8;
                if (inUse) Img[at] |= (byte)(1 << (int)((cluster - 2) & 7));
                else Img[at] &= (byte)~(1 << (int)((cluster - 2) & 7));
            }

            IEnumerable<uint> ClustersOf(Item item)
            {
                if (item.Clusters == 0) yield break;
                if (item.Contiguous) { for (uint c = item.First; c < item.First + item.Clusters; c++) yield return c; yield break; }
                for (uint c = item.First; c >= 2 && c != 0xFFFFFFFF; c = (uint)U32(_fat + c * 4)) yield return c;
            }

            /// <summary>Where the item's entry set begins: a file entry followed by a stream entry naming its first cluster.</summary>
            public long Find(Item item)
            {
                long length = item.Dir ? (long)item.Clusters * _cs : item.Size;
                for (long at = _heap; at + 64 <= _map; at += 32)
                    if (Img[at] == 0x85 && Img[at + 32] == 0xC0 && U32(at + 52) == item.First && U32(at + 56) == length) return at;
                throw new InvalidOperationException("the test's own file " + item.Name + " is not on the made-up volume");
            }

            public void Checksum(long at)
            {
                int sum = 0, n = (Img[at + 1] + 1) * 32;
                for (int i = 0; i < n; i++)
                {
                    if (i == 2 || i == 3) continue;
                    sum = (((sum & 1) != 0 ? 0x8000 : 0) + (sum >> 1) + Img[at + i]) & 0xFFFF;
                }
                Img[at + 2] = (byte)sum;
                Img[at + 3] = (byte)(sum >> 8);
            }

            /// <summary>Makes a file one with a chain in the table instead of "in one piece" (as a file in several
            /// pieces is kept); <paramref name="writeChain"/> false leaves the table without it.</summary>
            public void Chained(Item item, bool writeChain)
            {
                long at = Find(item);
                Img[at + 33] &= 0xFD;
                Checksum(at);
                item.Contiguous = false;
                if (!writeChain) return;
                for (uint c = item.First; c < item.First + item.Clusters; c++) W32(_fat + c * 4, c + 1 < item.First + item.Clusters ? c + 1 : 0xFFFFFFFF);
            }

            /// <summary>Deletes as exFAT does: the "in use" bit of each entry of the set cleared, and the clusters'
            /// bits in the map.  Everything else stays, a chain in the table too.</summary>
            public void Delete(Item item, int clusters = -1)
            {
                long at = Find(item);
                for (int k = Img[at + 1]; k >= 0; k--) Img[at + k * 32] &= 0x7F;
                for (uint c = item.First; c < item.First + (clusters >= 0 ? clusters : item.Clusters); c++) Mark(c, false);
            }
        }

        static void ExFat(Action<bool, string> check, int shift)
        {
            int cs = 512 << shift;
            Item alpha = File("alpha.jpg", 5 * cs + 100, T0), beta = File("beta with a long name beyond fifteen letters.txt", 3 * cs - 9, T0);
            Item gamma = File("gamma.bin", 4 * cs, T0), delta = File("delta.bin", 2 * cs + 1, T0), epsilon = File("epsilon.txt", 700, T0);
            Item one = File("one.png", 700, T0), two = File("two.png", 2 * cs, T0);
            Item trip = Folder("+Trip", T0, one, two);
            var root = Folder("", T0, alpha, beta, gamma, delta, epsilon, File("stays.dat", 800, T0), trip, Folder("Kept", T0, File("k.txt", 100, T0)));
            var lab = new ExLab(FatImages.ExFat(root, shift, fragment: false, damage: false), root);
            string what = $"exFAT, {cs}-byte clusters";

            var before = ReadFat(lab.Img, out string why);
            check(before != null && before.Files.Count == 0, $"{what}: before anything is deleted, nothing is listed" + (before == null ? " - " + why : $" ({before.Files.Count})"));

            lab.Delete(alpha);
            lab.Delete(beta);
            lab.Mark(beta.First + 1, true);                 // one of its three clusters is another file's now
            lab.Chained(gamma, writeChain: true);
            lab.Delete(gamma);
            lab.Chained(delta, writeChain: false);
            lab.Delete(delta);
            long epsilonAt = lab.Find(epsilon);
            lab.Delete(epsilon);
            lab.Img[epsilonAt + 64 + 2] ^= 0x20;            // a letter of its name changed since: the set no longer adds up
            lab.Delete(one);
            lab.Delete(two);
            lab.Delete(trip);
            Array.Copy(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, 0, lab.Img, lab.Offset(two.First), 8);

            var res = ReadFat(lab.Img, out why);
            check(res != null, $"{what}: the volume with deleted files is read" + (res == null ? " - " + why : ""));
            if (res == null) return;
            var d = res.Files;
            var at = new Dictionary<string, int>();
            for (int i = 0; i < d.Count; i++) at[d.PathOf(i, out _)] = i;
            var want = new Dictionary<string, Verdict>
            {
                [@"X:\alpha.jpg"] = Verdict.AllFree, [@"X:\beta with a long name beyond fifteen letters.txt"] = Verdict.PartlyReused, [@"X:\gamma.bin"] = Verdict.AllFree,
                [@"X:\delta.bin"] = Verdict.AllFree, [@"X:\Trip"] = Verdict.Folder, [@"X:\Trip\one.png"] = Verdict.AllFree, [@"X:\Trip\two.png"] = Verdict.AllFree,
            };
            var wrong = want.Where(kv => !at.TryGetValue(kv.Key, out int i) || d.Class[i] != kv.Value)
                            .Select(kv => kv.Key + (at.TryGetValue(kv.Key, out int i) ? " is " + d.Class[i] : " missing")).ToList();
            var extra = at.Keys.Where(p => !want.ContainsKey(p)).ToList();
            check(wrong.Count == 0 && extra.Count == 0 && res.Damaged == 1,
                  $"{what}: four deleted files and a deleted folder with its two files are found under their full names, each sorted by what became of its clusters; a deleted set that no longer adds up is left out, and nothing that is there is listed" +
                  (wrong.Count + extra.Count == 0 ? $" ({res.Damaged} left out)" : $" - {string.Join("; ", wrong)}; not expected: {string.Join(", ", extra)}"));
            if (wrong.Count > 0) return;
            int a = at[@"X:\alpha.jpg"], b = at[@"X:\beta with a long name beyond fifteen letters.txt"], g = at[@"X:\gamma.bin"], dl = at[@"X:\delta.bin"];
            d.PathOf(at[@"X:\Trip\one.png"], out int kind);
            check(d.ClustersHad[a] == 6 && !d.Has(a, DeletedFiles.OnePieceAssumed) && d.ClustersHad[b] == 3 && d.InUseNow[b] == 1 &&
                  res.ChainKept == 1 && !d.Has(g, DeletedFiles.OnePieceAssumed) && res.ChainGone == 1 && d.Has(dl, DeletedFiles.OnePieceAssumed) && kind == DeletedFiles.PathThroughDeleted,
                  $"{what}: a file kept \"in one piece\" has its clusters known for certain, so has one whose chain is still in the table; one whose chain is gone is marked \"if it was in one piece\"");
            check(res.Sample != null && res.Sample.Matches == 1 && res.Sample.Files == 5 && res.Sample.Zeros == 4,
                  $"{what}: of the \"all free\" files read, the one whose clusters hold a picture begins as one" + (res.Sample == null ? "" : $" ({res.Sample.Files} read, {res.Sample.Matches} match, {res.Sample.Zeros} zeros)"));
        }

        static void ExFatExtensions(Action<bool, string> check)
        {
            var file = File(new string('a', 251) + ".txt", 700, T0);
            var root = Folder("", T0, file);
            var lab = new ExLab(FatImages.ExFat(root, 3, fragment: false, damage: false), root);
            long at = lab.Find(file), vendor = at + (++lab.Img[at + 1]) * 32;
            lab.Img[vendor] = 0xE0;
            lab.Img[vendor + 2] = 17;
            lab.Checksum(at);
            lab.Delete(file);
            var bytes = SampleFiles.Random(42, 700);
            Array.Copy(bytes, 0, lab.Img, lab.Offset(file.First), bytes.Length);
            var found = ReadFat(lab.Img, out _);
            bool same = found != null && found.Files.Count == 1 && found.Files.NameOf(0) == file.Name && found.Files.Class[0] == Verdict.AllFree;
            if (same)
                using (var stream = new DeletedStream(found.Files, 0, found.ClusterSize, found.ReadClusters))
                using (var copy = new System.IO.MemoryStream())
                {
                    stream.CopyTo(copy);
                    same = copy.ToArray().SequenceEqual(bytes);
                }
            lab.Img[vendor] |= 0x80; // the old checksum would still match after restoring all in-use bits
            var reused = ReadFat(lab.Img, out _);
            check(same && reused?.Files.Count == 0 && reused.Damaged == 1,
                  "exFAT: a 255-character name with a vendor extension is found with its original contents. A reused extension invalidates the deleted set");
            for (int k = 0; k <= lab.Img[at + 1]; k++) lab.Img[at + 32 * k] |= 0x80;
            lab.Img[at + 32 + 31] = 0x80; // a claimed length larger than the entire volume, even with a matching checksum
            lab.Checksum(at);
            for (int k = 0; k <= lab.Img[at + 1]; k++) lab.Img[at + 32 * k] &= 0x7F;
            var impossible = ReadFat(lab.Img, out _);
            check(impossible?.Files.Count == 0 && impossible.Damaged == 1, "exFAT: an impossible length with a valid checksum cannot be restored as an empty file");
        }

        // ------------------------------------------------------------------ the Recycle Bin, and what people are told

        static void Bin(string dir, Action<bool, string> check)
        {
            System.IO.Directory.CreateDirectory(dir);
            var when = new DateTime(2026, 5, 4, 9, 30, 0, DateTimeKind.Utc);
            void Write(string name, byte[] bytes) => System.IO.File.WriteAllBytes(System.IO.Path.Combine(dir, name), bytes);
            Write("$IAAAAAA.txt", BinNote(2, 1234, when, @"C:\Users\me\Documents\letter.txt"));
            Write("$RAAAAAA.txt", new byte[1234]);
            Write("$IBBBBBB", BinNote(1, 99999, when.AddDays(1), @"D:\Old\folder"));
            System.IO.Directory.CreateDirectory(System.IO.Path.Combine(dir, "$RBBBBBB"));
            Write("$ICCCCCC.jpg", BinNote(2, 500, when, @"C:\Photos\lost.jpg"));    // its contents are gone
            Write("$IDDDDDD.bin", new byte[10]);                                    // not a note
            Write("desktop.ini", new byte[20]);
            var bin = RecycleBinList.ReadFolder(dir);
            var by = bin.Items.ToDictionary(i => i.Original);
            bool ok = bin.Items.Count == 3 && bin.Unreadable == 1 &&
                      by.TryGetValue(@"C:\Users\me\Documents\letter.txt", out var letter) && letter.Present && !letter.IsFolder && letter.Size == 1234 && letter.RecycledAt == when.ToFileTimeUtc() &&
                      by.TryGetValue(@"D:\Old\folder", out var folder) && folder.Present && folder.IsFolder && folder.Size == 99999 &&
                      by.TryGetValue(@"C:\Photos\lost.jpg", out var lostOne) && !lostOne.Present;
            check(ok, $"Recycle Bin: the bin's notes are read in both layouts - where each item came from, its size and when it was recycled - and whether the item itself is still there ({bin.Items.Count} items, {bin.Unreadable} not a note)");
        }

        static void Wording(Action<bool, string> check)
        {
            VolumeInfo V(string fs, bool? trim) => new VolumeInfo { Root = @"C:\", Letter = 'C', FileSystem = fs, Trim = trim };
            check(TrimStatus.ErasesDeleted(V("NTFS", true), true) == true && TrimStatus.Warning(V("NTFS", true), true) != null,
                  "an SSD with TRIM on is said to erase what is deleted, before anyone counts on getting a file back");
            check(TrimStatus.ErasesDeleted(V("NTFS", false), true) == false && TrimStatus.Warning(V("NTFS", false), true) == null &&
                  TrimStatus.ErasesDeleted(V("NTFS", true), false) == false && TrimStatus.Warning(V("NTFS", true), false) == null,
                  "a hard disk, or an SSD with TRIM switched off in Windows, gets no such warning");
            check(TrimStatus.ErasesDeleted(V("exFAT", true), true) == null && TrimStatus.Warning(V("exFAT", true), true) != null &&
                  TrimStatus.ErasesDeleted(V("NTFS", null), true) == null && TrimStatus.Warning(V("NTFS", null), true) == null,
                  "where it is not known whether deleted contents are erased, that is what is said - neither promised nor ruled out");
            // what "Delete permanently?" adds: one sentence on an SSD known to erase what is deleted, nothing anywhere else
            string here = AppDomain.CurrentDomain.BaseDirectory;
            check(TrimStatus.DeleteNote(V("NTFS", true), true) == TrimStatus.ErasedSentence && TrimStatus.DeleteNote(V("ReFS", true), true) == TrimStatus.ErasedSentence &&
                  TrimStatus.DeleteNote(V("NTFS", false), true) == null && TrimStatus.DeleteNote(V("NTFS", true), false) == null &&
                  TrimStatus.DeleteNote(V("NTFS", null), true) == null && TrimStatus.DeleteNote(V("NTFS", true), null) == null && TrimStatus.DeleteNote(V("exFAT", true), true) == null &&
                  TrimStatus.DeleteNote(here) == TrimStatus.DeleteNote(VolumeInfo.ForPath(here), TrimStatus.WindowsSendsTrim()),
                  "\"Delete permanently?\" says that recovery programs cannot help only on an SSD known to erase what is deleted - not on a hard disk, with TRIM off, or where it is not known" +
                  $" (the drive this copy runs from: {(TrimStatus.DeleteNote(here) == null ? "nothing added" : "the sentence is added")})");

            var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10 };
            var mp4 = new byte[] { 0, 0, 0, 0x20, (byte)'f', (byte)'t', (byte)'y', (byte)'p' };
            check(FileSignatures.Check(@"X:\a\photo.JPG", jpeg, jpeg.Length) == FileSignatures.Matches && FileSignatures.Check("photo.png", jpeg, jpeg.Length) == FileSignatures.Differs &&
                  FileSignatures.Check("clip.mp4", mp4, mp4.Length) == FileSignatures.Matches && FileSignatures.Check("notes.txt", jpeg, jpeg.Length) == FileSignatures.NotKnown &&
                  FileSignatures.Check(@"X:\folder.jpg\noextension", jpeg, jpeg.Length) == FileSignatures.NotKnown,
                  "a file's beginning is compared with how its type begins; a type with no fixed beginning is not judged");
        }
    }
}
