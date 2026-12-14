using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Duplicates;
using Spacetide.Core.Recover;

namespace Spacetide.Cli
{
    /// <summary>
    /// The search of a drive's free space, two ways.
    /// <para>--search-free-space X: (administrator) - the real thing: every free cluster of the drive is read, and
    /// the files found whole in it are counted by kind; with --to, they are written to a folder on another drive.
    /// --max-gb stops it after so much was read.  The drive is only read.</para>
    /// <para>--free-space-trial &lt;folder&gt; (no administrator rights) - how well the search finds real files:
    /// files that are there and whole are laid out, in memory, as the free space of a made-up drive - one after
    /// another from cluster to cluster, with other data between them, every fifth split in two around clusters
    /// "another file uses" - and searched for.  Each must be found where it lies, with its exact length and its
    /// bytes.  Files are only read.</para>
    /// </summary>
    static class FreeSpaceCheck
    {
        sealed class OpenFile
        {
            public FileStream Stream;
            public int Of = -1;
        }

        public static bool Search(StringBuilder sb, string drive, int maxGb, string to, bool oneAtATime = false, int bridgeKb = -1, int checkers = 0, int readsAtOnce = 0)
        {
            string root = drive.TrimEnd('\\', ':') + ":\\";
            var vol = root.Length == 3 ? VolumeInfo.Query(root) : null;
            if (vol == null || !vol.IsReady) { sb.AppendLine($"There is no drive {drive} (give a drive letter such as D:)."); return false; }
            sb.AppendLine($"=== Files found whole in the free space of {vol.Root} - {vol.FileSystem}, {vol.DeviceDescription}{(vol.Model.Length > 0 ? " (" + vol.Model + ")" : "")} ===");
            string warning = TrimStatus.Warning(vol, TrimStatus.WindowsSendsTrim());
            if (warning != null) sb.AppendLine("NOTE: " + warning + " Free space on such a drive is mostly zeros.");
            if (!Elevation.IsAdministrator) { sb.AppendLine("NOT RUN: reading a drive's free space means reading the drive itself, which needs administrator rights."); return true; }
            if (to != null)
            {
                to = Path.GetFullPath(to);
                if (string.Equals(VolumeInfo.GetVolumeRoot(to + "\\"), vol.Root, StringComparison.OrdinalIgnoreCase)) { sb.AppendLine($"NOT RUN: {to} is on {vol.Root} itself. Restoring writes only to another drive."); return false; }
            }
            using (var found = DeletedSearch.Open(vol, CancellationToken.None, out string why))
            {
                if (found == null) { sb.AppendLine("Not searched: " + why + "."); return false; }
                long most = maxGb > 0 ? (long)maxGb << 30 : long.MaxValue;
                // (--one-at-a-time: as the search read before it asked for several stretches at once; --reads-at-once: how
                // many it asks for; --bridge-kb: how long a run of clusters in use between free ones may be to be read along
                // - to hold the ways against each other)
                int bridge = bridgeKb >= 0 ? bridgeKb << 10 : found.Bridge;
                // (--checkers: on so many threads the beginnings of files are followed up - 1 as it was before they were)
                var free = oneAtATime || readsAtOnce > 0 || bridgeKb >= 0 || checkers > 0
                    ? FreeSpace.Search(found.ClusterSize, found.FirstCluster, found.EndCluster, found.InUse, found.Read, found.Files, CancellationToken.None, null, most, null,
                                       bridge, oneAtATime ? null : found.ReadersAhead(readsAtOnce),
                                       checkers > 0 ? checkers : DeletedSearch.Checkers, found.CheckerReaders())
                    : found.SearchFreeSpace(CancellationToken.None, null, most);
                long read = free.ClustersRead * found.ClusterSize;
                sb.AppendLine($"{Format.Bytes(free.ClustersFree * found.ClusterSize)} of free space gone through, {Format.Bytes(read)} of it read in {free.Ms / 1000.0:0.0} s " +
                              $"({read / 1048576.0 / Math.Max(1, free.Ms) * 1000:N0} MB/s){(free.Stopped ? " - stopped before the end of the drive" : "")}.");
                if (free.UnreadableClusters > 0) sb.AppendLine($"  {free.UnreadableClusters:N0} free clusters could not be read.");
                // How fast the drive itself went by: the free space lies in a stretch of the drive that had to pass under
                // the head whole, the clusters in use between the free ones too.
                long surface = free.Surface * found.ClusterSize;
                sb.AppendLine($"  That free space lay in {Format.Bytes(surface)} of the drive ({(surface == 0 ? 0 : 100.0 * read / surface):0}% of it free): the drive went by at " +
                              $"{surface / 1048576.0 / Math.Max(1, free.Ms) * 1000:N0} MB/s.");
                // where the time went: a drive is as fast as its reads are long, and every beginning of a file is followed up
                sb.AppendLine((free.AtOnce > 0 ? $"  {free.AtOnce} stretches were asked for at once, {(found.AheadOnDisk ? "of the disk under the volume" : "through the volume")}; "
                                               : "  One stretch was read after another; ") +
                              $"runs of clusters in use of up to {Format.Bytes(Math.Max(bridge, found.ClusterSize))} between free ones were read along - " +
                              $"{Format.Bytes(free.ClustersSpanned * found.ClusterSize)} read from the drive in all; the search waited {free.WaitedMs / 1000.0:0.0} s for it.");
                sb.AppendLine($"  {free.Stretches:N0} stretches of free clusters read, {(free.Stretches == 0 ? "0 B" : Format.Bytes(read / free.Stretches))} each on average (clusters in use lie between them and are not read); " +
                              $"{free.Beginnings:N0} beginnings of files followed up in {free.BeginningsMs / 1000.0:0.0} s of work on {free.Checkers} thread{(free.Checkers == 1 ? "" : "s")} " +
                              $"(the search waited {free.CheckersWaitedMs / 1000.0:0.0} s for them); the second time round {free.SecondMs / 1000.0:0.0} s.");
                int pieces = Enumerable.Range(0, free.Count).Count(k => free.Pieces[k] > 1);
                sb.AppendLine($"{free.Count:N0} files found whole{(pieces > 0 ? $", {pieces:N0} of them put together from pieces that lay around other files" : "")}. Their names were in their records; " +
                              $"of themselves {Enumerable.Range(0, free.Count).Count(k => free.Made[k] > 0):N0} say when they were made and {Enumerable.Range(0, free.Count).Count(k => free.Title[k] != null):N0} what they are (FoundMeta).");
                foreach (var g in Enumerable.Range(0, free.Count).GroupBy(k => free.Type[k]).OrderByDescending(g => g.Count()))
                    sb.AppendLine($"  {g.Count(),7:N0}  .{g.Key,-5} {Format.Bytes(g.Sum(k => free.Bytes[k])),10}   {g.Count(k => free.Proof[k] == Proof.EveryByte):N0} with every byte checked, {g.Count(k => free.Proof[k] == Proof.Structure):N0} by their structure");
                if (to == null) { sb.AppendLine("Nothing was written. To restore them: the same command with --to <a folder on another drive>."); return true; }
                int written = 0, not = 0;
                for (int k = 0; k < free.Count; k++)
                {
                    var o = Recovery.RestoreFound(free, k, found.Files.Root, found.ClusterSize, to);
                    if (o.Path != null) written++; else not++;
                }
                sb.AppendLine($"RESTORED: {written:N0} files written below {Path.Combine(to, Recovery.FoundFolder)}, each read back and checked again" + (not > 0 ? $"; {not:N0} were no longer whole when they were read again (the drive is in use)" : "") + ".");
            }
            return true;
        }

        /// <summary>
        /// The search's own time where the drive costs nothing: a made-up drive held as its map alone, free space in holes
        /// of 1 to 79 clusters with 1 to 1,919 in use between them (40 and 960 on average - as on the test PC's SSD,
        /// whose free space lay in holes of 158 KB, 4% of what it passed), every free cluster zeros, as an SSD leaves
        /// them.  A read is clearing the memory it fills.  So what is timed is laying the stretches out, handing them
        /// to the readers, taking them back and looking at them - the part that is the same on any drive.
        /// <para>With <paramref name="fromFile"/> (a file of a few gigabytes on the SSD to time, written with anything
        /// but zeros), every read is a read of that file instead, past Windows' cache as the search reads a drive -
        /// each reader, and each checker, with a handle and memory of its own.  The stretches are read where they
        /// would lie, wrapped round the file's length.  No administrator rights are needed.</para>
        /// </summary>
        public static unsafe bool Bench(StringBuilder sb, int gb, int readsAtOnce, string fromFile = null)
        {
            long want = Math.Max(1L, gb) << 30, freeClusters = 0, c = 16;
            var holes = new List<long>();
            var rnd = new Random(7);
            while (freeClusters * Cluster < want)
            {
                int hole = 1 + rnd.Next(79), gap = 1 + rnd.Next(1919);
                holes.Add(c);
                holes.Add(hole);
                freeClusters += hole;
                c += hole + gap;
            }
            long end = c + 16;
            var used = new byte[end / 8 + 2];
            for (int i = 0; i < used.Length; i++) used[i] = 0xFF;
            for (int h = 0; h < holes.Count; h += 2)
                for (long x = holes[h]; x < holes[h] + holes[h + 1]; x++) used[x >> 3] &= (byte)~(1 << (int)(x & 7));
            ClusterBits bits = (first, into) =>
            {
                long from = first >> 3;
                if (from >= used.Length) return 0;
                int n = (int)Math.Min(into.Length, used.Length - from);
                Buffer.BlockCopy(used, (int)from, into, 0, n);
                return Math.Min(n * 8L, end - first);
            };
            var opened = new List<(Microsoft.Win32.SafeHandles.SafeFileHandle Handle, IntPtr Mem)>();
            long fileBytes = fromFile == null ? 0 : new FileInfo(fromFile).Length / Cluster * Cluster;
            if (fromFile != null && fileBytes < 2 * DeletedFiles.MaxRead) { sb.AppendLine($"{fromFile} is too short: give a file of a few gigabytes."); return false; }
            ClusterRead Reader()
            {
                if (fromFile == null)
                    return (cluster, count, into) =>
                    {
                        Array.Clear(into, 0, count * Cluster);
                        return true;
                    };
                var h = Native.CreateFileW(fromFile, Native.GENERIC_READ, Native.FILE_SHARE_READ, IntPtr.Zero, Native.OPEN_EXISTING, Native.FILE_FLAG_NO_BUFFERING, IntPtr.Zero);
                if (h.IsInvalid) throw new IOException($"{fromFile} could not be opened (error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");
                var mem = Native.VirtualAlloc(IntPtr.Zero, (UIntPtr)(uint)DeletedFiles.MaxRead, Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_READWRITE);
                opened.Add((h, mem));
                var gate = new object();
                return (cluster, count, into) =>
                {
                    int len = count * Cluster;
                    long at = cluster * Cluster % (fileBytes - DeletedFiles.MaxRead);
                    lock (gate)
                    {
                        var ov = new NativeOverlapped { OffsetLow = (int)(at & 0xFFFFFFFF), OffsetHigh = (int)(at >> 32) };
                        if (!Native.ReadFile(h, (byte*)mem, (uint)len, out uint got, &ov) || got != len) return false;
                        System.Runtime.InteropServices.Marshal.Copy(mem, into, 0, len);
                    }
                    return true;
                };
            }
            try
            {
                var read = Reader();
                var ahead = readsAtOnce > 0 ? Enumerable.Range(0, readsAtOnce).Select(_ => Reader()).ToArray() : null;
                var checking = fromFile != null ? Enumerable.Range(0, DeletedSearch.Checkers).Select(_ => Reader()).ToArray() : null;
                sb.AppendLine($"=== The search of free space on a made-up drive: {Format.Bytes(freeClusters * Cluster)} free in {holes.Count / 2:N0} holes over {Format.Bytes(end * Cluster)}, " +
                              $"{(readsAtOnce > 0 ? readsAtOnce + " stretches asked for at once" : "one stretch after another")}, " +
                              $"{(fromFile == null ? "reads that cost nothing" : $"read from a file of {Format.Bytes(fileBytes)} past Windows' cache")} ===");
                for (int run = 1; run <= 3; run++)
                {
                    var found = FreeSpace.Search(Cluster, 0, end, bits, read, null, CancellationToken.None, null, long.MaxValue, null, 64 << 10, ahead, 0, checking);
                    sb.AppendLine($"  run {run}: {found.Ms / 1000.0:0.00} s ({found.ClustersFree * (double)Cluster / 1048576 / Math.Max(1, found.Ms) * 1000:N0} MB/s of free space); " +
                                  $"{found.Stretches:N0} stretches, waited for them {found.WaitedMs / 1000.0:0.00} s; {found.Beginnings:N0} beginnings followed up in {found.BeginningsMs / 1000.0:0.00} s; {found.Count} files found.");
                }
            }
            finally
            {
                foreach (var (handle, mem) in opened)
                {
                    handle.Dispose();
                    Native.VirtualFree(mem, UIntPtr.Zero, Native.MEM_RELEASE);
                }
            }
            return true;
        }

        const int Cluster = 4096;
        static readonly string[] Types = "jpg jpeg png gif zip docx xlsx pptx jar apk epub pdf mp4 mov m4a m4v heic wav avi webp flac ogg opus mp3 aac mkv webm 7z gz tif tiff cr2 cr3 nef arw dng wmv wma".Split(' ');

        sealed class Laid
        {
            public string Path, Type;
            public long Bytes, At, SecondAt;    // At: its first cluster; SecondAt: where its second piece begins (0: in one piece)
            public int Head;                    // clusters in its first piece
            public bool Around;                 // split around the next file laid out (which is deleted too), not around clusters in use
            public ulong Hash;
        }

        public static bool Trial(StringBuilder sb, string folder, int perType, int maxMb, int checkers = 0)
        {
            var sw = Stopwatch.StartNew();
            var byType = Types.ToDictionary(t => t, t => new List<string>());
            var todo = new Stack<string>();
            todo.Push(Path.GetFullPath(folder));
            while (todo.Count > 0)
            {
                try
                {
                    foreach (var e in new DirectoryInfo(todo.Pop()).EnumerateFileSystemInfos())
                    {
                        if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if ((e.Attributes & FileAttributes.Directory) != 0) { todo.Push(e.FullName); continue; }
                        string ext = e.Extension.Length > 1 ? e.Extension.Substring(1).ToLowerInvariant() : "";
                        if (byType.TryGetValue(ext, out var list) && list.Count < perType && ((FileInfo)e).Length > 0 && ((FileInfo)e).Length <= (long)maxMb << 20) list.Add(e.FullName);
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException) { }
            }

            // only files that are whole by the checks are laid out: a file the checks do not call complete is not expected to be found
            var laid = new List<Laid>();
            var starts = new List<long>();          // per piece: its first cluster, how many, which file, and where in the file it begins
            var counts = new List<long>();
            var owner = new List<int>();
            var offset = new List<long>();
            long next = 16;
            int notWhole = 0;
            Laid pending = null;        // a file whose rest is still to be laid, behind the file after it
            int pendingAt = 0;
            void Piece(long at, long clusters, int whose, long from) { starts.Add(at); counts.Add(clusters); owner.Add(whose); offset.Add(from); }
            foreach (var pair in byType)
                foreach (string path in pair.Value)
                {
                    try
                    {
                        Recovery.Outcome o;
                        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16)) o = Recovery.Judge(path, fs, Cluster, false);
                        if (!o.Whole) { notWhole++; continue; }
                        long clusters = (o.Bytes + Cluster - 1) / Cluster;
                        var f = new Laid { Path = path, Type = pair.Key, Bytes = o.Bytes, At = next, Hash = o.Hash };
                        // Every fifth file of more than six clusters: its first three, then four clusters "another file
                        // uses", then the rest.  Every seventh: its first three, then the whole next file - which is
                        // deleted too - then the rest.
                        bool inUse = pending == null && laid.Count % 5 == 4 && clusters > 6;
                        bool around = pending == null && !inUse && laid.Count % 7 == 3 && clusters > 6;
                        f.Head = inUse || around ? 3 : (int)Math.Min(clusters, int.MaxValue);
                        Piece(next, f.Head, laid.Count, 0);
                        next += f.Head;
                        if (inUse)
                        {
                            Piece(next, 4, -2, 0);       // in use by another file
                            next += 4;
                            f.SecondAt = next;
                            Piece(next, clusters - f.Head, laid.Count, (long)f.Head * Cluster);
                            next += clusters - f.Head;
                        }
                        laid.Add(f);
                        if (around)
                        {
                            pending = f;
                            pendingAt = laid.Count - 1;
                            continue;                    // (the next file begins right behind its first piece)
                        }
                        if (pending != null)
                        {
                            long rest = (pending.Bytes + Cluster - 1) / Cluster - pending.Head;
                            pending.SecondAt = next;
                            pending.Around = true;
                            Piece(next, rest, pendingAt, (long)pending.Head * Cluster);
                            next += rest;
                            pending = null;
                        }
                        next += 1 + laid.Count % 3;      // other data between two files
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
                }
            if (pending != null)
            {
                // (no file came behind it: it lies in one piece after all)
                long rest = (pending.Bytes + Cluster - 1) / Cluster - pending.Head;
                Piece(next, rest, pendingAt, (long)pending.Head * Cluster);
                next += rest;
            }
            long end = next + 16;
            var used = new byte[end / 8 + 2];
            for (int p = 0; p < starts.Count; p++)
                if (owner[p] == -2)
                    for (long c = starts[p]; c < starts[p] + counts[p]; c++) used[c >> 3] |= (byte)(1 << (int)(c & 7));

            // the made-up drive: a cluster is a file's piece, or other data (never zeros, never the beginning of a file)
            // (a file opened for each thread that reads the made-up drive: the search follows beginnings up on several)
            var opened = new ThreadLocal<OpenFile>(() => new OpenFile(), true);
            // (the other data: byte i of cluster c is 0x60 + (c + i) % 23 - copied from a row made once, not worked out
            // byte by byte, so that the made-up drive hands its clusters over about as fast as a drive)
            var other = new byte[Cluster + 23];
            for (int i = 0; i < other.Length; i++) other[i] = (byte)(0x60 + i % 23);
            ClusterRead readOne = (cluster, count, into) =>
            {
                for (int k = 0; k < count;)
                {
                    long c = cluster + k;
                    int lo = 0, hi = starts.Count - 1, at = k * Cluster;
                    while (lo < hi)
                    {
                        int mid = (lo + hi + 1) / 2;
                        if (starts[mid] <= c) lo = mid; else hi = mid - 1;
                    }
                    if (starts.Count == 0 || c < starts[lo] || c >= starts[lo] + counts[lo] || owner[lo] < 0)
                    {
                        Buffer.BlockCopy(other, (int)(c % 23), into, at, Cluster);
                        k++;
                        continue;
                    }
                    // (the clusters of this piece that this read asks for, in one go)
                    int run = (int)Math.Min(count - k, starts[lo] + counts[lo] - c);
                    var o = opened.Value;
                    if (o.Of != owner[lo])
                    {
                        o.Stream?.Dispose();
                        o.Stream = new FileStream(laid[owner[lo]].Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
                        o.Of = owner[lo];
                    }
                    var open = o.Stream;
                    open.Position = offset[lo] + (c - starts[lo]) * Cluster;
                    int got = 0, want = run * Cluster;
                    for (int n; got < want && (n = open.Read(into, at + got, want - got)) > 0; got += n) { }
                    Array.Clear(into, at + got, want - got);     // (behind a file's end its last cluster is blank, as Windows leaves it)
                    k += run;
                }
                return true;
            };
            long readTicks = 0;     // (how long the made-up drive took to hand its clusters over, all threads added up: not the search's own time)
            ClusterRead read = (cluster, count, into) =>
            {
                long t0 = Stopwatch.GetTimestamp();
                bool ok = readOne(cluster, count, into);
                Interlocked.Add(ref readTicks, Stopwatch.GetTimestamp() - t0);
                return ok;
            };
            ClusterBits bits = (first, into) =>
            {
                long from = first >> 3;
                if (from >= used.Length) return 0;
                int n = (int)Math.Min(into.Length, used.Length - from);
                Buffer.BlockCopy(used, (int)from, into, 0, n);
                return Math.Min(n * 8L, end - first);
            };
            long layMs = sw.ElapsedMilliseconds;
            var found = FreeSpace.Search(Cluster, 0, end, bits, read, null, CancellationToken.None, null, long.MaxValue, null, 256 << 10, null, checkers);

            sb.AppendLine($"=== How well the search of free space finds real files, under {folder} ===");
            sb.AppendLine($"{laid.Count:N0} files that are there and whole ({Format.Bytes(laid.Sum(f => f.Bytes))}; {notWhole:N0} more were not called complete by the checks and left out) laid out as the free space of a made-up drive of " +
                          $"{Format.Bytes(end * Cluster)}, {laid.Count(f => f.SecondAt > 0 && !f.Around):N0} of them split in two around clusters another file uses, {laid.Count(f => f.Around):N0} around another of these files. Searched in {found.Ms / 1000.0:0.0} s " +
                          $"({found.ClustersFree * (double)Cluster / 1048576 / Math.Max(1, found.Ms) * 1000:N0} MB/s). Files were only read.");
            sb.AppendLine($"  The first time round took {(found.Ms - found.SecondMs) / 1000.0:0.0} s, the second {found.SecondMs / 1000.0:0.0} s; the made-up drive took {readTicks / (double)Stopwatch.Frequency:0.0} s " +
                          $"of it to hand its clusters over (all threads added up); {found.Beginnings:N0} beginnings of files were followed up in {found.BeginningsMs / 1000.0:0.0} s of work on {found.Checkers} threads " +
                          $"(the search waited {found.CheckersWaitedMs / 1000.0:0.0} s for them).");
            var at0 = new Dictionary<long, int>();
            for (int k = 0; k < found.Count; k++) at0[found.Cluster[k]] = k;
            var exact = new HashSet<int>();
            var rows = new SortedDictionary<string, int[]>(StringComparer.Ordinal);       // per type: laid, found exactly, found otherwise, not found; split around clusters in use: laid, found; around another file: laid, found
            var examples = new List<string>();
            var buf = new byte[1 << 16];
            foreach (var f in laid)
            {
                if (!rows.TryGetValue(f.Type, out var row)) rows[f.Type] = row = new int[8];
                row[0]++;
                string split = f.Around ? " [split around the next file]" : f.SecondAt > 0 ? " [split]" : "";
                if (f.SecondAt > 0) row[f.Around ? 6 : 4]++;
                if (!at0.TryGetValue(f.At, out int k))
                {
                    row[3]++;
                    if (examples.Count < 400) examples.Add($"not found: {f.Path} ({Format.Bytes(f.Bytes)}){split}");
                    continue;
                }
                bool same = found.Bytes[k] == f.Bytes;
                if (same)
                {
                    var x = new XxHash64();
                    using (var s = found.Open(k))
                        for (int n; (n = s.Read(buf, 0, buf.Length)) > 0;) x.Update(buf, 0, n);
                    same = x.Digest() == f.Hash;
                }
                if (same) { row[1]++; exact.Add(k); if (f.SecondAt > 0) row[f.Around ? 7 : 5]++; }
                else
                {
                    row[2]++;
                    if (examples.Count < 400) examples.Add((found.Bytes[k] == f.Bytes ? $"found with other bytes ({f.Bytes:N0} of them)" : $"found with {found.Bytes[k]:N0} bytes, not {f.Bytes:N0}") + $": {f.Path}{split}");
                }
            }
            // what was noted while searching must be what the file says when it is read again on its own (while the
            // made-up drive is still there to be read)
            var unlike = new List<string>();
            for (int k = 0; k < found.Count; k++)
            {
                string t;
                long m;
                using (var again = found.Open(k)) FoundMeta.Of(again, found.Type[k], out t, out m);
                if (t != found.Title[k] || m != found.Made[k]) unlike.Add($"{found.NameOf(k)}: noted \"{found.Title[k]}\" {found.Made[k]}, read again \"{t}\" {m}");
            }
            foreach (var o in opened.Values) o.Stream?.Dispose();
            opened.Dispose();
            int inside = Enumerable.Range(0, found.Count).Count(k => !laid.Any(f => f.At == found.Cluster[k]));
            sb.AppendLine();
            sb.AppendLine($"{"type",-6} {"laid out",8} {"found, the same bytes",22} {"found otherwise",15} {"not found",10}   {"split around clusters in use",-28}   split around another of the files");
            foreach (var kv in rows)
                sb.AppendLine($"{kv.Key,-6} {kv.Value[0],8:N0} {kv.Value[1],16:N0} ({100.0 * kv.Value[1] / kv.Value[0],3:0}%) {kv.Value[2],15:N0} {kv.Value[3],10:N0}   {(kv.Value[4] > 0 ? kv.Value[5] + " of " + kv.Value[4] : "-"),-28}   {(kv.Value[6] > 0 ? kv.Value[7] + " of " + kv.Value[6] : "-")}");
            int all = laid.Count, right = rows.Values.Sum(r => r[1]);
            sb.AppendLine($"{"all",-6} {all,8:N0} {right,16:N0} ({(all == 0 ? 0 : 100.0 * right / all),3:0}%) {rows.Values.Sum(r => r[2]),15:N0} {rows.Values.Sum(r => r[3]),10:N0}   {rows.Values.Sum(r => r[5]) + " of " + rows.Values.Sum(r => r[4]),-28}   {rows.Values.Sum(r => r[7])} of {rows.Values.Sum(r => r[6])}");
            sb.AppendLine($"{inside:N0} more files were found that begin inside one of the files laid out (a picture kept in a document, a film in a picture): whole files of their own.");
            // what the files found say of themselves, for their names and dates
            sb.AppendLine();
            sb.AppendLine("What the files found say of themselves (their names and dates were in their records):");
            foreach (var g in Enumerable.Range(0, found.Count).GroupBy(k => found.Type[k]).OrderByDescending(g => g.Count()))
                sb.AppendLine($"  .{g.Key,-5} {g.Count(),6:N0} found   {g.Count(k => found.Made[k] > 0),6:N0} say when they were made   {g.Count(k => found.Title[k] != null),6:N0} what they are" +
                              (g.Any(k => found.FileName(k) != found.NameOf(k)) ? "   e.g. \"" + found.FileName(g.First(k => found.FileName(k) != found.NameOf(k))) + "\"" : ""));
            sb.AppendLine($"  all   {found.Count,6:N0} found   {Enumerable.Range(0, found.Count).Count(k => found.Made[k] > 0),6:N0} say when they were made   {Enumerable.Range(0, found.Count).Count(k => found.Title[k] != null),6:N0} what they are");
            sb.AppendLine(unlike.Count == 0 ? "  Read again on its own, every file says the same of itself as was noted while searching."
                                            : $"  NOT THE SAME read again on its own, {unlike.Count:N0} files: " + string.Join("; ", unlike.Take(8)));
            if (examples.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Not found, or found otherwise - with another length, or other bytes (up to 400):");
                foreach (string line in examples) sb.AppendLine("  " + line);
            }
            sb.AppendLine($"Done in {sw.Elapsed.TotalSeconds:0.0} s.");
            return true;
        }
    }
}
