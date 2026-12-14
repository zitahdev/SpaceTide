using System;
using System.Diagnostics;
using System.Text;
using Spacetide.Core;
using Spacetide.Core.Scanning;

namespace Spacetide.Cli
{
    /// <summary>
    /// --bench-mft: a Fast scan of a large made-up NTFS index held in memory - every step after the drive is read
    /// (taking the records apart, names and hard links, the checks, the tree) on the scale of a whole system drive,
    /// with no administrator rights and no drive.  "Reading" here is copying from memory, so the figures are the
    /// scan's own work: what is left once the drive has delivered the index.
    /// </summary>
    static class MftBench
    {
        const int Rec = 1024, Cluster = 4096, FirstRecord = 16;

        /// <param name="folder">Also: the index written to a file in this folder and read from there, unbuffered, as a
        /// drive is read - the scan's time on that drive, no administrator rights needed - every scan compared entry for
        /// entry with the scan from memory.  The file is deleted again.</param>
        public static bool Run(StringBuilder sb, int records, int repeat, string folder = null, int readers = 0, bool deleted = false, bool sparse = false)
        {
            NtfsMftScanner.WorkersOverride = readers;   // as many readers as a PC of fewer processors has (0: this PC's)
            // one byte array holds the whole made-up drive, and .NET Framework allows up to 2 GB in one
            records = Math.Max(10_000, Math.Min(records, 2_000_000));
            var clock = Stopwatch.StartNew();
            var img = Make(records, out var made, deleted, sparse);
            sb.AppendLine($"A made-up NTFS index of {records:N0} records ({Format.Bytes((long)records * Rec)}): {made.Folders:N0} folders, {made.Files:N0} files, " +
                          $"{made.Links:N0} further names (hard links; {made.ExtNames:N0} of them in extension records), {made.ShortNames:N0} files with a separate 8.3 name, " +
                          $"{made.Free:N0} records not in use, {made.Stale:N0} extension records left from earlier files. Made in {clock.ElapsedMilliseconds:N0} ms.");
            sb.AppendLine("Each run is a whole Fast scan of it, kept for a Fast refresh as the app keeps it; reading the index is a copy from memory here.");
            sb.AppendLine();
            bool ok = true;
            long best = long.MaxValue;
            for (int i = 0; i <= repeat; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                var sw = Stopwatch.StartNew();
                var t = NtfsMftScanner.ScanImage(img, keepState: true);
                sw.Stop();
                if (i > 0) best = Math.Min(best, sw.ElapsedMilliseconds);
                int files = t.Files[t.Root], dirs = t.Dirs[t.Root];
                // NTFS' own files (ten of them) and $Extend are in the index too; every further name is an entry
                bool right = files == made.Files + made.Links + 10 && dirs == made.Folders + 1 && t.OrphanCount == 0 && t.Alloc[t.Root] == made.Bytes;
                ok &= right;
                sb.AppendLine($"Run {i}: {sw.ElapsedMilliseconds:N0} ms{(i == 0 ? " (the first: the code is compiled on the way)" : "")}, {files:N0} files and {dirs:N0} folders found" +
                              (right ? "" : $" - WRONG: {made.Files + made.Links + 10:N0} files, {made.Folders + 1:N0} folders and {made.Bytes:N0} bytes expected, {t.Alloc[t.Root]:N0} bytes, {t.OrphanCount:N0} orphans"));
                if (!right)
                {
                    int dup = 0, primary = 0;
                    for (int k = 0; k < t.Count; k++)
                    {
                        if ((t.Flags[k] & NodeFlags.LinkDuplicate) != 0) dup++;
                        if ((t.Flags[k] & NodeFlags.HardLink) != 0) primary++;
                    }
                    sb.AppendLine($"  {dup:N0} further names and {primary:N0} files with several names found, {t.HardLinkCount:N0} counted as such");
                    int shown = 0;
                    for (int k = 0; k < made.Kind.Length && shown < 10; k++)
                    {
                        if (made.Kind[k] == 0 || (k < t.Count && (t.Flags[k] & NodeFlags.Exists) != 0 && t.Parent[k] >= 0 && (t.Flags[k] & NodeFlags.Deleted) == 0 && t.IsAlive(k) && t.ChildCount != null && Reached(t, k))) continue;
                        shown++;
                        int at = 2 * Cluster + k * Rec;
                        bool fixups;
                        unsafe { fixed (byte* p = &img.Bytes[at]) fixups = NtfsMftScanner.Protected(p, Rec); }
                        var copy = new byte[Rec];
                        Array.Copy(img.Bytes, at, copy, 0, Rec);
                        var attrs = new StringBuilder();
                        unsafe
                        {
                            fixed (byte* p = copy)
                            {
                                NtfsMftScanner.ApplyFixups(p, Rec);
                                NtfsMftScanner.ForEachAttribute(p, Rec, (a, type) => attrs.Append($" {type:X}/{*(uint*)(a + 4)}/res{a[8]}"));
                            }
                        }
                        sb.AppendLine($"  attributes:{attrs}; first attribute at {BitConverter.ToUInt16(copy, 0x14)}");
                        sb.AppendLine($"  not found: record {k:N0}, kind {made.Kind[k]}, flags {(k < t.Count ? t.Flags[k].ToString() : "-")}, parent {(k < t.Count ? t.Parent[k] : -9)}, name {(k < t.Count ? t.GetName(k) : "")}; " +
                                      $"header flags {BitConverter.ToUInt16(img.Bytes, at + 0x16)}, used {BitConverter.ToUInt32(img.Bytes, at + 0x18)}, in the map {(img.Bitmap[k >> 3] >> (k & 7)) & 1}, fix-ups {fixups}, kind before {made.Kind[k - 1]}, chunk {k / 8192}, {k % 8192} into it");
                    }
                }
                foreach (string note in t.Notes)
                    if (note.StartsWith("Phases:", StringComparison.Ordinal) || note.StartsWith("Kept for", StringComparison.Ordinal) || note.StartsWith("The ", StringComparison.Ordinal) || note.StartsWith("MFT:", StringComparison.Ordinal)) sb.AppendLine("  " + note);
            }
            sb.AppendLine();
            sb.AppendLine($"Fastest run after the first: {best:N0} ms.");
            if (folder != null) ok &= FromFile(sb, img, folder, Math.Max(2, repeat), sparse);
            if (deleted)
                for (int run = 0; run <= repeat; run++)
                {
                    GC.Collect();
                    var sw = Stopwatch.StartNew();
                    var progress = new Core.Recover.DeletedSearchProgress(preview: true);
                    using var scan = NtfsMftScanner.FindDeletedInImage(img, null, 0, progress);
                    sw.Stop();
                    var d = scan.Files;
                    bool right = d.Count == made.Free && scan.BytesRead == img.Bytes.Length - 2 * Cluster &&
                        progress.Read.Fraction == 1 && progress.Read.Files == d.Count &&
                        Array.TrueForAll(progress.Names(), p => p.Name == "gone" + p.Record);
                    int i = 0;
                    for (int r = FirstRecord; right && r < records; r++)
                    {
                        if ((img.Bitmap[r >> 3] & (1 << (r & 7))) != 0) continue;
                        right = i < d.Count && d.Record[i] == r && d.NameOf(i) == "gone" + r &&
                                d.Class[i] == Core.Recover.Verdict.InRecord && d.Size[i] == 4 &&
                                BitConverter.ToInt32(d.Inline, d.InlineStart[i]) == r;
                        if (right && (i & 1023) == 0)
                            right = d.PathOf(i, out int kind) == @"X:\Windows\System32\gone" + r && kind == Core.Recover.DeletedFiles.PathKnown;
                        i++;
                    }
                    ok &= right;
                    sb.AppendLine($"Undelete {run}: {sw.ElapsedMilliseconds:N0} ms (read {scan.ReadMs:N0}, join {scan.JoinMs:N0}, classify {scan.ClassifyMs:N0}); {d.Count:N0} deleted records" +
                                  (right ? ", names and contents checked." : " - WRONG."));
                }
            sb.AppendLine(ok ? "RESULT: PASS - every run found what was made" : "RESULT: FAIL - a run did not find what was made");
            return ok;
        }

        static bool FromFile(StringBuilder sb, MftImage img, string folder, int rounds, bool sparse)
        {
            string file = System.IO.Path.Combine(folder, "spacetide-bench-mft.img");
            if (System.IO.File.Exists(file)) { sb.AppendLine($"{file} is there already: not overwritten."); return false; }
            sb.AppendLine();
            var clock = Stopwatch.StartNew();
            try
            {
                using (var fs = new System.IO.FileStream(file, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.Read, 1 << 20, System.IO.FileOptions.WriteThrough))
                {
                    fs.Write(img.Bytes, 0, img.Bytes.Length);
                    fs.Flush(true);
                }
                sb.AppendLine($"The index written to {file} in {clock.ElapsedMilliseconds:N0} ms; now read from there, unbuffered, as a drive is read:");
                var volume = VolumeInfo.ForPath(file);
                var bitmap = img.Bitmap;
                FileTree reference;
                // Reading every record independently catches any occupied cluster the sparse plan omitted.
                try
                {
                    if (sparse) img.Bitmap = null;
                    reference = NtfsMftScanner.ScanImage(img, keepState: true);
                }
                finally { img.Bitmap = bitmap; }
                bool ok = true;
                var times = new System.Collections.Generic.List<long>();
                for (int round = 0; round <= rounds; round++)
                {
                    GC.Collect();
                    var sw = Stopwatch.StartNew();
                    var t = NtfsMftScanner.ScanImageFile(img, file, volume, keepState: true);
                    sw.Stop();
                    string phases = "";
                    foreach (string note in t.Notes)
                        if (note.StartsWith("Phases:", StringComparison.Ordinal)) phases = note.Substring(note.IndexOf("read+parse", StringComparison.Ordinal)).Split(')')[0] + ")";
                    var diff = TreeDiff.Compare(reference, t);
                    ok &= diff.Same;
                    if (round > 0) times.Add(sw.ElapsedMilliseconds);
                    sb.AppendLine($"  {sw.ElapsedMilliseconds,6:N0} ms  {phases}" + (round == 0 ? "  (the first: written a moment ago, not counted)" : "") +
                                  (diff.Same ? "" : $"  - NOT THE SAME as from memory: {diff.OnlyA:N0} missing, {diff.OnlyB:N0} extra, {diff.Different:N0} different"));
                }
                times.Sort();
                sb.AppendLine($"  Median {times[times.Count / 2]:N0} ms" + (ok ? "; every scan the same as from memory, entry for entry." : "."));
                return ok;
            }
            finally
            {
                try { System.IO.File.Delete(file); } catch { }
            }
        }

        static bool Reached(FileTree t, int k)
        {
            int guard = 0;
            for (int v = k; v >= 0 && guard < 64; v = t.Parent[v], guard++)
            {
                if (v == t.Root) return true;
                int p = t.Parent[v];
                if (p < 0) return false;
                bool listed = false;
                for (int j = 0; j < t.ChildCount[p] && !listed; j++) listed = t.ChildList[t.ChildStart[p] + j] == v;
                if (!listed) return false;
            }
            return false;
        }

        internal sealed class Made
        {
            public int Folders, Files, Links, ExtNames, ShortNames, Free, Stale;
            public long Bytes;
            public byte[] Kind;     // per record: 1 file, 2 folder, +4 a separate 8.3 name, +8 a second name, +16 that in an extension record
        }

        sealed class W
        {
            public readonly byte[] B;
            public int Pos, Start, Id;
            public W(byte[] b) { B = b; }

            public void Put(int at, long v, int bytes)
            {
                for (int i = 0; i < bytes; i++) B[Start + at + i] = (byte)(v >> (8 * i));
            }

            public void Begin(int record, ushort flags, ulong baseRef)
            {
                Start = 2 * Cluster + record * Rec;
                Array.Clear(B, Start, Rec);
                Pos = 0x38;
                Id = 0;
                B[Start] = (byte)'F'; B[Start + 1] = (byte)'I'; B[Start + 2] = (byte)'L'; B[Start + 3] = (byte)'E';
                Put(4, 0x30, 2);
                Put(6, Rec / 512 + 1, 2);
                Put(0x10, 1, 2);            // sequence number
                Put(0x12, 1, 2);
                Put(0x14, 0x38, 2);
                Put(0x16, flags, 2);
                Put(0x1C, Rec, 4);
                Put(0x20, (long)baseRef, 8);
                Put(0x2C, record, 4);
            }

            /// <summary>Whether a value of so many bytes still fits into the record (with the end marker after it).</summary>
            public bool Fits(int headerAndValue) => Pos + ((headerAndValue + 7) & ~7) + 8 <= Rec;

            int Attr(uint type, int headerAndValue, int nameLen)
            {
                int len = (headerAndValue + 7) & ~7;
                if (Pos + len + 8 > Rec) throw new InvalidOperationException("the made-up record is full");
                int a = Pos;
                Put(a, type, 4);
                Put(a + 4, len, 4);
                B[Start + a + 9] = (byte)nameLen;
                Put(a + 0x0E, Id++, 2);
                Pos += len;
                return a;
            }

            public int Resident(uint type, int valueLen)
            {
                int a = Attr(type, 0x18 + valueLen, 0);
                Put(a + 0x0A, 0x18, 2);
                Put(a + 0x10, valueLen, 4);
                Put(a + 0x14, 0x18, 2);
                return a + 0x18;
            }

            public void Info(long time, uint attr)
            {
                int v = Resident(0x10, 0x48);
                for (int k = 0; k < 4; k++) Put(v + k * 8, time, 8);
                Put(v + 0x20, attr, 4);
            }

            public void Name(int parent, string text, byte space)
            {
                int v = Resident(0x30, 0x42 + text.Length * 2);
                Put(v, (long)((ulong)(uint)parent | (1UL << 48)), 8);
                B[Start + v + 0x40] = (byte)text.Length;
                B[Start + v + 0x41] = space;
                for (int i = 0; i < text.Length; i++) Put(v + 0x42 + i * 2, text[i], 2);
            }

            /// <summary>A value stored outside the record (one run): sizes in the header, then where it lies.</summary>
            public void Outside(uint type, long alloc, long size, string name, long lcn)
            {
                int nameBytes = (name?.Length ?? 0) * 2;
                int runs = 0x40 + ((nameBytes + 7) & ~7);
                int a = Attr(type, runs + 8, name?.Length ?? 0);
                B[Start + a + 8] = 1;
                Put(a + 0x0A, 0x40, 2);
                long clusters = Math.Max(1, alloc / Cluster);
                Put(a + 0x18, clusters - 1, 8);
                Put(a + 0x20, runs, 2);
                Put(a + 0x28, alloc, 8);
                Put(a + 0x30, size, 8);
                Put(a + 0x38, size, 8);
                for (int i = 0; i < (name?.Length ?? 0); i++) Put(a + 0x40 + i * 2, name[i], 2);
                B[Start + a + runs] = 0x34;     // a run: 4 bytes of length, 3 bytes of position
                Put(a + runs + 1, clusters, 4);
                Put(a + runs + 5, lcn & 0x7FFFFF, 3);
            }

            public void Done()
            {
                Put(Pos, 0xFFFFFFFF, 4);
                Put(0x18, Pos + 8, 4);
                Put(0x28, Id, 2);
                // sector fix-ups: the last two bytes of each sector are kept in the update sequence array
                Put(0x30, 0x0042, 2);
                for (int k = 1; k <= Rec / 512; k++)
                {
                    B[Start + 0x30 + 2 * k] = B[Start + k * 512 - 2];
                    B[Start + 0x30 + 2 * k + 1] = B[Start + k * 512 - 1];
                    B[Start + k * 512 - 2] = 0x42;
                    B[Start + k * 512 - 1] = 0x00;
                }
            }
        }

        static readonly string[] Extensions = { "dll", "exe", "jpg", "png", "txt", "json", "mui", "cat", "manifest", "js", "cs", "mp4", "pdf", "xml", "log", "dat" };
        static readonly string[] Words = { "Microsoft", "Windows", "setup", "report", "IMG_2024", "data", "cache", "photo", "System", "Program", "node_modules", "library", "update", "Temp", "build", "assets" };

        /// <summary>
        /// The index of a drive shaped like a system drive: a seventh of the entries folders, nested a dozen deep, files
        /// of every size, a third with a separate 8.3 name (long names have one), 3% with a second name in WinSxS (in
        /// a few files' extension records), and 2% of the records not in use.  The same every time.
        /// </summary>
        internal static MftImage Make(int records, out Made made, bool deleted = false, bool sparse = false, bool denseStart = false)
        {
            made = new Made { Kind = new byte[records] };
            var rnd = new Random(20261201);
            long tableBytes = ((long)records * Rec + Cluster - 1) / Cluster * Cluster;
            var bytes = new byte[2 * Cluster + tableBytes];
            var bitmap = new byte[(records + 7) / 8];
            var w = new W(bytes);
            long time = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc).ToFileTimeUtc();
            long lcn = 1000;

            void Use(int r) => bitmap[r >> 3] |= (byte)(1 << (r & 7));

            // NTFS' own files, the root and $Extend
            string[] own = { "$MFT", "$MFTMirr", "$LogFile", "$Volume", "$AttrDef", ".", "$Bitmap", "$Boot", "$BadClus", "$Secure", "$UpCase", "$Extend" };
            for (int r = 0; r < own.Length; r++)
            {
                bool dir = r == 5 || r == 11;
                w.Begin(r, (ushort)(dir ? 3 : 1), 0);
                w.Info(time, 0x06);
                w.Name(5, own[r], 3);
                if (!dir) w.Resident(0x80, 0);
                w.Done();
                Use(r);
            }

            var folders = new int[records / 6 + 16];
            var depth = new byte[records];
            int folderCount = 0;
            int windows = FirstRecord, winsxs = FirstRecord + 1, system32 = FirstRecord + 2;
            var sb = new StringBuilder(64);
            int r0 = FirstRecord;
            for (int r = r0; r < records; r++)
            {
                if (r > system32 + 1 && r % 20_000 == 0 && made.Kind[r - 1] == 1)
                {
                    // in use, but an extension record left from an earlier file in the record before, which a new file
                    // (sequence number 1) has taken since: its name is not the new file's
                    w.Begin(r, 1, (ulong)(uint)(r - 1) | (9UL << 48));
                    w.Name(windows, "stale" + r, 1);
                    w.Done();
                    Use(r);
                    made.Stale++;
                    continue;
                }
                // After mass deletions a long index can retain short islands of live records. Vary their
                // position and width, including islands crossing read-window and cluster boundaries.
                int island = (r - (r / 1024 * 173)) & 1023;
                bool inHole = sparse && island >= 19 + r / 1024 % 67;
                if (r > system32 && !(denseStart && r >= 8192 && r < 32768) && (inHole || (deleted && r % 8192 >= 2048) || rnd.Next(100) < 2))
                {
                    // not in use: what an earlier file left
                    w.Begin(r, 0, 0);
                    w.Info(time, 0x20);
                    w.Name(deleted ? system32 : 5, "gone" + r, 3);
                    if (deleted) w.Put(w.Resident(0x80, 4), r, 4);
                    w.Done();
                    made.Free++;
                    continue;
                }
                bool dir = r <= system32 || folderCount < 64 || rnd.Next(7) == 0;
                int parent;
                if (r == windows) parent = 5;
                else if (r == winsxs || r == system32) parent = windows;
                else if (folderCount < 8) parent = 5;
                else
                {
                    // mostly among the folders made last (a drive's index keeps a folder's files near it), in trees up
                    // to two dozen deep
                    int span = Math.Min(folderCount, dir ? 64 : 4096);
                    parent = folders[folderCount - 1 - rnd.Next(span)];
                    if (depth[parent] >= 24) parent = folders[rnd.Next(folderCount)];
                    if (depth[parent] >= 24) parent = folders[rnd.Next(8)];
                }
                depth[r] = (byte)(parent == 5 ? 1 : depth[parent] + 1);
                sb.Clear();
                string text;
                if (r == windows) text = "Windows";
                else if (r == winsxs) text = "WinSxS";
                else if (r == system32) text = "System32";
                else
                {
                    sb.Append(Words[rnd.Next(Words.Length)]);
                    sb.Append(rnd.Next(2) == 0 ? '_' : ' ');
                    sb.Append(r);      // no two entries share a name: what is found can be counted exactly
                    if (rnd.Next(3) == 0) { sb.Append('-'); sb.Append(Words[rnd.Next(Words.Length)]); }
                    if (!dir) { sb.Append('.'); sb.Append(Extensions[rnd.Next(Extensions.Length)]); }
                    text = sb.ToString();
                }
                bool shortName = text.Length > 12 && rnd.Next(3) == 0;
                bool link = !dir && rnd.Next(100) < 3;
                bool linkInExt = link && rnd.Next(10) == 0 && r + 1 < records;

                w.Begin(r, (ushort)(dir ? 3 : 1), 0);
                w.Info(time - rnd.Next(1_000_000) * 10_000_000L, dir ? 0x10u : 0x20u);
                if (shortName)
                {
                    w.Name(parent, text.Substring(0, 6).ToUpperInvariant() + "~1", 2);
                    w.Name(link ? winsxs : parent, text, 1);
                    made.ShortNames++;
                }
                else w.Name(link ? winsxs : parent, text, 3);
                if (link && !linkInExt) w.Name(parent == winsxs ? system32 : parent, text, 1);
                if (dir)
                {
                    w.Resident(0x90, 0x30);     // the index root
                    if (rnd.Next(2) == 0)
                    {
                        w.Outside(0xA0, Cluster, Cluster, "$I30", lcn);
                        made.Bytes += Cluster;
                        lcn++;
                    }
                    folders[folderCount++] = r;
                    made.Folders++;
                }
                else
                {
                    int kind = rnd.Next(10);
                    int small = rnd.Next(600);
                    if (kind < 3 && w.Fits(0x18 + small))
                    {
                        w.Resident(0x80, small);     // small enough to live in the record: no room of its own
                    }
                    else
                    {
                        long size = kind < 9 ? 1 + rnd.Next(4_000_000) : (long)rnd.Next(1, 4096) * 1048576;
                        long alloc = (size + Cluster - 1) / Cluster * Cluster;
                        w.Outside(0x80, alloc, size, null, lcn);
                        lcn += alloc / Cluster;
                        made.Bytes += alloc;
                    }
                    made.Files++;
                }
                w.Done();
                Use(r);
                made.Kind[r] = (byte)((dir ? 2 : 1) | (shortName ? 4 : 0) | (link ? 8 : 0) | (linkInExt ? 16 : 0));
                if (link) made.Links++;
                if (linkInExt)
                {
                    // the further name in an extension record of its own, right after the file
                    r++;
                    w.Begin(r, 1, (ulong)(uint)(r - 1) | (1UL << 48));
                    w.Name(parent == winsxs ? system32 : parent, text, 1);
                    w.Done();
                    Use(r);
                    made.ExtNames++;
                }
            }
            long total = lcn + 1000;
            return new MftImage
            {
                Bytes = bytes,
                Records = records,
                MftRuns = new[] { new long[] { 0, 2, tableBytes / Cluster } },
                Bitmap = bitmap,
                TotalClusters = total,
                FreeClusters = total / 3,
                Root = "X:\\",
            };
        }
    }
}
