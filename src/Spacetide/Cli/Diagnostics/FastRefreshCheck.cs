using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Scanning;

namespace Spacetide.Cli
{
    /// <summary>
    /// --verify-fast-refresh (administrator): the Fast refresh against a real drive.  A Fast scan is made; then, round
    /// after round, files are created, written, renamed, moved, hard-linked and deleted in a test folder of its own,
    /// the scan is refreshed, and the result is checked twice: against the test folder as Windows lists it (every
    /// entry must be there with its size, every deleted one gone), and record by record against a full Fast scan made
    /// right afterwards.  The last round makes its changes immediately before the refresh, to see whether a change
    /// can be too fresh to be in the index yet.
    ///
    /// The rest of the drive keeps changing meanwhile, so differences there are sorted: changed after the refresh
    /// (Windows recorded it - excused), a file being written that the refresh did read (it simply moved on), and a
    /// file written without any record that the refresh did not read - a file some program has kept open for longer
    /// than Windows' record reaches back.  Only the last kind is a gap, and it is reported with its bytes.
    /// </summary>
    static class FastRefreshCheck
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern uint GetLongPathNameW(string shortPath, StringBuilder longPath, uint size);

        /// <param name="dry">Rehearsal without administrator rights: the same rounds on this folder with a standard scan
        /// and the standard refresh, to prove the test's own steps (the record-by-record part needs a Fast scan).</param>
        public static bool Run(StringBuilder sb, string drive, int waitSeconds, int rounds, string dry = null)
        {
            var vol = VolumeInfo.ForPath(dry ?? drive);
            if (dry == null && !ScanEngine.CanUseMft(vol))
            {
                sb.AppendLine("This check needs an administrator prompt and an NTFS drive.");
                return false;
            }
            rounds = Math.Max(2, rounds);
            string what = dry == null ? "Fast refresh" : "Refresh";
            sb.AppendLine($"{what} check on {dry ?? vol.Root}: {rounds} rounds, about {(dry == null ? 40 : 15) + rounds * (waitSeconds + 6)} seconds.");
            var opts = dry == null ? new ScanOptions { Path = vol.Root, Method = ScanMethod.Mft } : new ScanOptions { Path = dry, Method = ScanMethod.Enumerate };
            // The times printed are the scanner's own (FileTree.Elapsed).  Memory is tidied between the steps, outside
            // them: with three whole-drive scans alive that takes longer than a refresh.
            bool oldDefer = ScanEngine.DeferTidyUp;
            ScanEngine.DeferTidyUp = true;
            string dir = null;
            try
            {
                var current = ScanEngine.Scan(opts, new ScanProgress(), CancellationToken.None);
                long used = current.VolumeTotalBytes - current.VolumeFreeBytes;
                double coverage = used > 0 ? 100.0 * current.Alloc[current.Root] / used : 0;
                bool ok = dry != null || (coverage >= 97.5 && coverage <= 101);
                sb.AppendLine($"Scan: {current.Files[current.Root]:N0} files, {current.Dirs[current.Root]:N0} folders in {current.Elapsed.TotalMilliseconds:N0} ms" +
                              (dry == null ? $"; it accounts for {coverage:0.00}% of the drive's used space -> {(ok ? "PASS" : "CHECK")}" : ""));
                foreach (var note in current.Notes) if (note.StartsWith("Phases") || note.StartsWith("Kept")) sb.AppendLine("  " + note);
                var noise = new HashSet<int>();
                if (dry == null)
                {
                    if (current.Mft == null)
                    {
                        sb.AppendLine("Nothing was kept for refreshing: the drive has no usable record of changes. A Fast refresh is not possible here.");
                        return false;
                    }
                    // How much do two full scans in a row differ by themselves?  Whatever does is not held against a refresh.
                    GC.Collect();
                    var second = ScanEngine.Scan(opts, new ScanProgress(), CancellationToken.None);
                    sb.AppendLine($"Second full Fast scan: {second.Elapsed.TotalMilliseconds:N0} ms. The two compared, as a measure of what differs without any refresh:");
                    if (second.Mft != null)
                    {
                        Compare(sb, current, second, vol.Root, noise, collect: true);
                        current = second;
                    }
                    second = null;
                    GC.Collect();
                    // The same drive listed the ordinary way, folder by folder: an answer that owes nothing to the
                    // reading of the index.  Everything above and below compares the Fast scan with itself.
                    var standard = ScanEngine.Scan(new ScanOptions { Path = vol.Root, Method = ScanMethod.Enumerate, KeepRefreshState = false }, new ScanProgress(), CancellationToken.None);
                    sb.AppendLine($"Standard scan for comparison: {standard.Files[standard.Root]:N0} files, {standard.Dirs[standard.Root]:N0} folders in {standard.Elapsed.TotalMilliseconds:N0} ms");
                    if (!AgainstStandard(sb, current, standard, vol.Root)) ok = false;
                    standard = null;
                }
                else
                {
                    // rehearsal: the same comparison between two standard scans, to prove its own steps
                    var again = ScanEngine.Scan(opts, new ScanProgress(), CancellationToken.None);
                    if (!AgainstStandard(sb, current, again, vol.Root)) ok = false;
                }

                string home = dry;
                if (home == null)
                {
                    // the temporary folder by its long name: a scan lists long names, the variable may hold a short one
                    string temp = Path.GetTempPath();
                    var longName = new StringBuilder(1024);
                    if (GetLongPathNameW(temp, longName, 1024) is uint got && got > 0 && got < 1024) temp = longName.ToString();
                    home = string.Equals(Path.GetPathRoot(temp), vol.Root, StringComparison.OrdinalIgnoreCase) ? temp : vol.Root;
                }
                dir = Path.Combine(home, "SpaceTide-check-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                var rnd = new Random(5);
                var before = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                double fastest = double.MaxValue, fullMs = current.Elapsed.TotalMilliseconds;
                Directory.CreateDirectory(dir);
                for (int round = 1; round <= rounds; round++)
                {
                    bool last = round == rounds;
                    GC.Collect();
                    int made = Churn(dir, round, rnd);
                    var listed = List(dir);
                    if (!last && waitSeconds > 0) Thread.Sleep(waitSeconds * 1000);
                    var sw = Stopwatch.StartNew();
                    var refreshed = ScanEngine.Refresh(current, opts, new ScanProgress(), CancellationToken.None, out string why);
                    sw.Stop();
                    sb.AppendLine();
                    sb.AppendLine($"Round {round}: {made:N0} changes in the test folder, refresh {(last ? "immediately" : $"after {waitSeconds} s")}");
                    if (refreshed == null)
                    {
                        sb.AppendLine($"  DECLINED after {sw.ElapsedMilliseconds:N0} ms: {why}");
                        ok = false;
                        current = ScanEngine.Scan(opts, new ScanProgress(), CancellationToken.None);
                        before = listed;
                        if (dry == null && current.Mft == null) break;
                        continue;
                    }
                    double ms = ReferenceEquals(refreshed, current) ? sw.ElapsedMilliseconds : refreshed.Elapsed.TotalMilliseconds;
                    fastest = Math.Min(fastest, ms);
                    sb.AppendLine($"  {what}: {ms:N0} ms - {refreshed.RefreshNote}");
                    foreach (var note in refreshed.Notes) if (note.StartsWith("Phases") && !ReferenceEquals(refreshed, current)) sb.AppendLine("  " + note);
                    int wrong = TestFolder(sb, refreshed, listed, before, "the refresh");

                    GC.Collect();
                    var full = ScanEngine.Scan(opts, new ScanProgress(), CancellationToken.None);
                    fullMs = full.Elapsed.TotalMilliseconds;
                    sb.AppendLine($"  full scan right after: {fullMs:N0} ms");
                    foreach (var note in full.Notes) if (note.StartsWith("Phases")) sb.AppendLine("  " + note);
                    int wrongFull = TestFolder(sb, full, listed, before, "the full scan");
                    bool same = refreshed.Mft == null || full.Mft == null || Compare(sb, refreshed, full, vol.Root, noise, collect: false);
                    bool healed = false;
                    if (wrong > 0 && last)
                    {
                        // Too fresh to be in the index yet?  Then the next refresh must have it (it looks at the last
                        // minute before the previous one again).
                        Thread.Sleep(2000);
                        var again = ScanEngine.Refresh(refreshed, opts, new ScanProgress(), CancellationToken.None, out why);
                        int still = again == null ? -1 : TestFolder(sb, again, listed, before, "the next refresh, 2 s later");
                        healed = still == 0;
                        sb.AppendLine(healed
                            ? $"  -> a change made right before a refresh can be missing from the index for a moment ({wrong} entries here; the full scan started right after missed {wrongFull}); the next refresh has them"
                            : "  -> NOT found by the next refresh either" + (again == null ? " (declined: " + why + ")" : ""));
                        if (again != null) refreshed = again;
                    }
                    if (wrong > 0 && !healed) ok = false;
                    if (!same)
                    {
                        if (wrongFull > 0) sb.AppendLine("  (the full scan itself was behind the test folder, so the differences above are not held against the refresh)");
                        else if (!healed) ok = false;
                    }
                    current = refreshed;
                    before = listed;
                }
                sb.AppendLine();
                if (fastest != double.MaxValue)
                    sb.AppendLine($"Fastest refresh {fastest:N0} ms, last full scan {fullMs:N0} ms: {fullMs / Math.Max(1, fastest):0.0}x faster (with only this test's changes and what else happened in those seconds).");
                sb.AppendLine(ok ? "RESULT: PASS" : "RESULT: FAIL");
                return ok;
            }
            finally
            {
                ScanEngine.DeferTidyUp = oldDefer;
                try { if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            }
        }

        // ------------------------------------------------------------------ the test folder

        /// <summary>Makes one round of changes; every handle is closed again before it returns.</summary>
        static int Churn(string dir, int round, Random rnd)
        {
            int n = 0;
            string a = Path.Combine(dir, "a"), b = Path.Combine(dir, "b"), links = Path.Combine(dir, "links");
            void Write(string path, int bytes)
            {
                File.WriteAllBytes(path, new byte[bytes]);
                n++;
            }
            if (round == 1)
            {
                Directory.CreateDirectory(Path.Combine(a, "deep"));
                Directory.CreateDirectory(b);
                Directory.CreateDirectory(links);
                for (int i = 0; i < 120; i++) Write(Path.Combine(a, "file" + i + ".bin"), rnd.Next(0, 200_000));
                for (int i = 0; i < 20; i++) Write(Path.Combine(a, "deep", "inner" + i + ".txt"), rnd.Next(1, 3000));
                for (int i = 0; i < 30; i++) Write(Path.Combine(b, "other" + i + ".dat"), rnd.Next(0, 50_000));
                // one file with so many long names that its record needs extension records and a list of them
                string many = Path.Combine(links, "many.bin");
                Write(many, 300_000);
                for (int i = 0; i < 40; i++)
                    if (CreateHardLinkW(Path.Combine(links, "a rather long name for hard link number " + i.ToString("00") + " of many.bin"), many, IntPtr.Zero)) n++;
                return n;
            }
            string[] inA = Directory.Exists(a) ? Directory.GetFiles(a) : new string[0];
            string[] inB = Directory.GetFiles(b);
            for (int i = 0; i < inA.Length; i++)
            {
                string f = inA[i];
                switch (rnd.Next(8))
                {
                    case 0:
                        var more = new byte[rnd.Next(1, 300_000)];
                        using (var s = new FileStream(f, FileMode.Append)) s.Write(more, 0, more.Length);
                        n++;
                        break;
                    case 1: Write(f, rnd.Next(0, 1000)); break;                                                   // written over, shorter
                    case 2: File.Move(f, Path.Combine(a, "renamed" + round + "-" + i + ".bin")); n++; break;
                    case 3: File.Move(f, Path.Combine(b, "moved" + round + "-" + i + ".bin")); n++; break;
                    case 4: File.Delete(f); n++; break;
                }
            }
            for (int i = 0; i < inB.Length; i += 4) { File.Delete(inB[i]); n++; }
            for (int i = 0; i < 40; i++) Write(Path.Combine(b, "new" + round + "-" + i + ".dat"), rnd.Next(0, 100_000));
            string manyNow = Path.Combine(links, "many.bin");
            if (File.Exists(manyNow))
            {
                // names taken away and added: the file's extension records change
                string[] names = Directory.GetFiles(links, "a rather long name*");
                for (int i = 0; i < names.Length; i += 3) { File.Delete(names[i]); n++; }
                for (int i = 0; i < 6; i++)
                    if (CreateHardLinkW(Path.Combine(links, "a rather long name added in round " + round + " as number " + i + " of many.bin"), manyNow, IntPtr.Zero)) n++;
            }
            if (round == 2)
            {
                Directory.Move(Path.Combine(a, "deep"), Path.Combine(b, "deeper"));     // a folder moved with everything in it
                new DirectoryInfo(b).Attributes |= FileAttributes.Hidden;
                n += 2;
            }
            if (round == 3)
            {
                Directory.Delete(a, true);          // a folder deleted with everything in it
                foreach (string f in Directory.GetFiles(links)) File.Delete(f);         // and the many-named file with every name
                Directory.CreateDirectory(Path.Combine(dir, "late"));
                for (int i = 0; i < 25; i++) Write(Path.Combine(dir, "late", "late" + i + ".tmp"), rnd.Next(0, 9000));
                n += 3;
            }
            return n;
        }

        /// <summary>The test folder as Windows lists it: path -> size (folders: -1).</summary>
        static Dictionary<string, long> List(string dir)
        {
            var d = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
                d[e.FullName] = e is FileInfo f ? f.Length : -1;
            return d;
        }

        /// <summary>Counts what a scan shows differently from the listing; prints the first few.</summary>
        static int TestFolder(StringBuilder sb, FileTree t, Dictionary<string, long> listed, Dictionary<string, long> before, string who)
        {
            int wrong = 0, shown = 0;
            void Bad(string what)
            {
                wrong++;
                if (shown++ < 4) sb.AppendLine("    " + what);
            }
            foreach (var kv in listed)
            {
                int node = t.FindByPath(kv.Key);
                if (node < 0 || !t.IsAlive(node)) Bad("missing: " + kv.Key);
                else if (kv.Value >= 0 && !t.Has(node, NodeFlags.HardLink | NodeFlags.LinkDuplicate) && t.Size[node] != kv.Value)
                    Bad($"size {t.Size[node]:N0} instead of {kv.Value:N0}: {kv.Key}");
            }
            foreach (var kv in before)
            {
                if (listed.ContainsKey(kv.Key)) continue;
                int node = t.FindByPath(kv.Key);
                if (node >= 0 && t.IsAlive(node)) Bad("still listed after it was deleted: " + kv.Key);
            }
            sb.AppendLine($"  test folder in {who}: {listed.Count:N0} entries, {wrong:N0} wrong -> {(wrong == 0 ? "PASS" : "FAIL")}");
            return wrong;
        }

        // ------------------------------------------------------------------ against a standard scan

        /// <summary>
        /// Name by name against a folder-by-folder scan of the same drive: every name one lists, the other must list,
        /// as the same kind of thing.  Left out: folders in which Windows recorded a change since the Fast scan began,
        /// folders the standard scan was not allowed to read, and NTFS' own files (no folder listing shows them).
        /// Sizes are compared too, but only reported: the two scanners count a hard-linked file at different names.
        /// </summary>
        static bool AgainstStandard(StringBuilder sb, FileTree fast, FileTree std, string root)
        {
            // a Fast scan's entries are numbered like the index, so a changed folder is found by its number; a
            // standard scan (the rehearsal) keeps each entry's id
            bool byRecord = fast.Mft != null;
            var later = UsnJournal.ReadSince(root, byRecord ? fast.Mft.JournalId : fast.JournalId, byRecord ? fast.Mft.JournalUsn : fast.JournalUsn, null, out string why, null, 0, collectFiles: true);
            if (later == null)
            {
                sb.AppendLine("  record of changes could not be read for the comparison: " + why);
                return false;
            }
            var changed = new HashSet<int>();
            foreach (long id in later.Parents) changed.Add((int)(id & 0xFFFFFFFFFFFF));
            const NodeFlags NotListed = NodeFlags.Metadata | NodeFlags.Virtual;
            const NodeFlags Linked = NodeFlags.HardLink | NodeFlags.LinkDuplicate;
            long names = 0, onlyFast = 0, onlyStd = 0, kind = 0, sizes = 0, sizeBytes = 0, elsewhere = 0, leftOut = 0;
            int shown = 0;
            var stack = new Stack<KeyValuePair<int, int>>();
            stack.Push(new KeyValuePair<int, int>(fast.Root, std.Root));
            var byName = new Dictionary<string, int>(StringComparer.Ordinal);
            while (stack.Count > 0)
            {
                var pair = stack.Pop();
                int a = pair.Key, b = pair.Value;
                // its own entries may differ; sub folders found in both are still looked at
                bool excused = (byRecord ? changed.Contains(a) : fast.FileId != null && later.Parents.Contains(fast.FileId[a])) || std.Has(b, NodeFlags.Denied);
                if (excused) leftOut++;
                byName.Clear();
                foreach (int cb in std.Children(b)) byName[std.GetName(cb)] = cb;
                foreach (int ca in fast.Children(a))
                {
                    if ((fast.Flags[ca] & NotListed) != 0) continue;
                    string name = fast.GetName(ca);
                    if (!byName.TryGetValue(name, out int cb))
                    {
                        if (excused) continue;
                        onlyFast++;
                        if (shown++ < 12) sb.AppendLine("    only in the Fast scan: " + fast.GetPath(ca));
                        continue;
                    }
                    byName.Remove(name);
                    names++;
                    bool dir = fast.IsDir(ca);
                    if (dir != std.IsDir(cb))
                    {
                        if (excused) continue;
                        kind++;
                        if (shown++ < 12) sb.AppendLine("    a folder in one, a file in the other: " + fast.GetPath(ca));
                        continue;
                    }
                    if (dir)
                    {
                        stack.Push(new KeyValuePair<int, int>(ca, cb));
                        continue;
                    }
                    if (excused || (fast.Size[ca] == std.Size[cb] && fast.Alloc[ca] == std.Alloc[cb])) continue;
                    if (((fast.Flags[ca] | std.Flags[cb]) & Linked) != 0) elsewhere++;
                    else
                    {
                        sizes++;
                        sizeBytes += Math.Abs(fast.Alloc[ca] - std.Alloc[cb]);
                    }
                }
                if (excused) continue;
                foreach (var kv in byName)
                {
                    if ((std.Flags[kv.Value] & NodeFlags.Virtual) != 0) continue;
                    onlyStd++;
                    if (shown++ < 12) sb.AppendLine("    only in the standard scan: " + std.GetPath(kv.Value));
                }
            }
            long wrong = onlyFast + onlyStd + kind;
            // a handful can be entries that came or went without a record while the two scans ran
            bool ok = wrong <= 20;
            sb.AppendLine($"  {names:N0} names found in both; only in the Fast scan {onlyFast:N0}, only in the standard scan {onlyStd:N0}, a folder in one and a file in the other {kind:N0} -> {(wrong == 0 ? "PASS" : ok ? "PASS (within what changes while two scans run)" : "FAIL")}");
            sb.AppendLine($"  not compared: {leftOut:N0} folders that changed meanwhile or that the standard scan may not read. Sizes: {sizes:N0} files with one name differ ({Format.Bytes(sizeBytes)} on disk); " +
                          $"{elsewhere:N0} hard-linked files are counted at another of their names by the two scanners");
            sb.AppendLine($"  totals: Fast scan {fast.Files[fast.Root]:N0} files, {Format.Bytes(fast.Alloc[fast.Root])} / standard scan {std.Files[std.Root]:N0} files, {Format.Bytes(std.Alloc[std.Root])}");
            return ok;
        }

        // ------------------------------------------------------------------ record by record

        /// <summary>Every record's own figures: files as the scan has them, folders from what was kept (the scan holds totals).</summary>
        static void Own(FileTree t, out long[] size, out long[] alloc, out long[] time)
        {
            var st = t.Mft;
            size = new long[st.Records];
            alloc = new long[st.Records];
            time = new long[st.Records];
            t.Size.CopyTo(size, st.Records);
            t.Alloc.CopyTo(alloc, st.Records);
            t.Modified.CopyTo(time, st.Records);
            for (int i = 0; i < st.DirRec.Length; i++)
            {
                int r = st.DirRec[i];
                size[r] = st.DirSize[i];
                alloc[r] = st.DirAlloc[i];
                time[r] = st.DirTime[i];
            }
        }

        /// <summary>A record's name as it was read: where the WinSxS rule exchanged it for another, the scan shows that other.</summary>
        static void NamesAsRead(FileTree t, out int[] start, out ushort[] len)
        {
            var st = t.Mft;
            start = new int[st.Records];
            len = new ushort[st.Records];
            t.NameStart.CopyTo(start, st.Records);
            t.NameLen.CopyTo(len, st.Records);
            for (int i = 0; i < st.Exchanged.Length; i++)
            {
                var x = st.Exchanged[i];
                start[x.Record] = x.Start;
                len[x.Record] = x.Len;
            }
        }

        /// <param name="noise">Records that differ between two full scans in a row; they are collected with
        /// <paramref name="collect"/> and left out of the verdict otherwise.</param>
        static bool Compare(StringBuilder sb, FileTree a, FileTree b, string root, HashSet<int> noise, bool collect)
        {
            var x = a.Mft;
            var y = b.Mft;
            // what Windows recorded after the refresh's end point: those records may differ
            var later = UsnJournal.ReadSince(root, x.JournalId, x.JournalUsn, null, out string why, null, 0, collectFiles: true);
            if (later == null)
            {
                sb.AppendLine("  record of changes could not be read for the comparison: " + why);
                return false;
            }
            var excused = new HashSet<int>();
            foreach (long id in later.Files) excused.Add((int)(id & 0xFFFFFFFFFFFF));
            foreach (long id in later.Parents) excused.Add((int)(id & 0xFFFFFFFFFFFF));
            Own(a, out var sa, out var aa, out var ta);
            Own(b, out var sb2, out var ab, out var tb);
            NamesAsRead(a, out var na, out var la);
            NamesAsRead(b, out var nb, out var lb);
            const NodeFlags Looked = NodeFlags.Exists | NodeFlags.Directory | NodeFlags.Hidden | NodeFlags.System | NodeFlags.ReadOnly | NodeFlags.Compressed |
                                     NodeFlags.Sparse | NodeFlags.Reparse | NodeFlags.Offline | NodeFlags.Encrypted | NodeFlags.HardLink | NodeFlags.Junction | NodeFlags.Metadata;
            var xp = x.RestoreParents(a);
            var yp = y.RestoreParents(b);
            int n = Math.Min(x.Records, y.Records);
            long after = 0, movedOn = 0, movedBytes = 0, unrecorded = 0, unrecordedBytes = 0, wrongEntries = 0, wrongFolders = 0, noisy = 0, oneName = 0;
            int shown = 0;
            for (int r = 0; r < n; r++)
            {
                var fa = a.Flags[r] & Looked;
                var fb = b.Flags[r] & Looked;
                bool ea = (fa & NodeFlags.Exists) != 0, eb = (fb & NodeFlags.Exists) != 0;
                if (!ea && !eb) continue;
                bool entry = ea == eb && xp[r] == yp[r] && x.Seq[r] == y.Seq[r] && x.ParentSeq[r] == y.ParentSeq[r] && la[r] == lb[r];
                if (entry && r != a.Root)
                    for (int i = 0; i < la[r]; i++)
                        if (a.LetterAt(na[r], i) != b.LetterAt(nb[r], i)) { entry = false; break; }
                bool figures = fa == fb && sa[r] == sb2[r] && aa[r] == ab[r] && ta[r] == tb[r];
                if (entry && figures) continue;
                if (excused.Contains(r)) { after++; continue; }
                if (collect) noise.Add(r);
                else if (noise.Contains(r)) { noisy++; continue; }
                bool read = Array.BinarySearch(x.LastRead, r) >= 0;
                string path = ea ? a.GetPath(r) : b.GetPath(r);
                if (!entry)
                {
                    wrongEntries++;
                    if (((fa | fb) & NodeFlags.HardLink) == 0) oneName++;     // not a choice between a file's names
                    if (shown++ < 12) sb.AppendLine($"    WRONG ENTRY (record {r}, {(read ? "read again" : "not read")}): {(ea ? "refresh " + a.GetPath(r) : "not in the refresh")} / {(eb ? "full scan " + b.GetPath(r) : "not in the full scan")}");
                }
                else if ((fa & NodeFlags.Directory) != 0 && !read)
                {
                    wrongFolders++;
                    if (shown++ < 12) sb.AppendLine($"    FOLDER NOT UP TO DATE (record {r}): {path}  on disk {aa[r]:N0} / {ab[r]:N0}, changed {Format.Date(ta[r])} / {Format.Date(tb[r])}, flags {fa} / {fb}");
                }
                else if (read)
                {
                    movedOn++;
                    movedBytes += Math.Abs(aa[r] - ab[r]);
                }
                else
                {
                    unrecorded++;
                    unrecordedBytes += Math.Abs(aa[r] - ab[r]);
                    if (shown++ < 12) sb.AppendLine($"    written without a record, not read: {path}  size {sa[r]:N0} / {sb2[r]:N0}, on disk {aa[r]:N0} / {ab[r]:N0}, changed {Format.Date(ta[r])} / {Format.Date(tb[r])}");
                }
            }
            long extra = Math.Abs(x.Records - y.Records);
            if (collect)
            {
                sb.AppendLine($"  {n:N0} records: {noise.Count:N0} differ without Windows having recorded a change ({wrongEntries:N0} in name or place - {oneName:N0} of them files with one name -, {wrongFolders:N0} folders, " +
                              $"{unrecorded:N0} files in size or time, {Format.Bytes(unrecordedBytes)}); {after:N0} changed in between. These records are left out below.");
                return true;
            }
            sb.AppendLine($"  compared {n:N0} records with the full scan: {wrongEntries:N0} wrong entries ({oneName:N0} of them files with one name), {wrongFolders:N0} folders not up to date; " +
                          $"{after:N0} changed after the refresh (recorded by Windows), {movedOn:N0} being written and read by the refresh ({Format.Bytes(movedBytes)} further on), " +
                          $"{unrecorded:N0} written without a record and not read ({Format.Bytes(unrecordedBytes)})" + (noisy > 0 ? $"; {noisy:N0} left out (they differ between two full scans too)" : "") +
                          (extra > 0 ? $"; the index grew by {extra:N0} records meanwhile" : ""));
            sb.AppendLine($"  totals: refresh {a.Files[a.Root]:N0} files, {Format.Bytes(a.Alloc[a.Root])} / full scan {b.Files[b.Root]:N0} files, {Format.Bytes(b.Alloc[b.Root])} " +
                          $"(difference {Format.Bytes(Math.Abs(a.Alloc[a.Root] - b.Alloc[b.Root]))}); further names {x.Links.Length:N0} / {y.Links.Length:N0}");
            return wrongEntries == 0 && wrongFolders == 0;
        }
    }
}
