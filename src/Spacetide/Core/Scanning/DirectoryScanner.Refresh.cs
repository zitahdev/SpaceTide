using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Spacetide.Core.Scanning
{
    /// <summary>
    /// Incremental refresh of an earlier directory-enumeration scan.  The NTFS change journal names every folder in
    /// which something changed since that scan; only those folders (and their parents, whose totals move with them)
    /// are listed again, new folders are scanned, and the totals are rebuilt.  Folders are opened by path and checked
    /// against the file id recorded in the scan, so a renamed or replaced folder is never mistaken for the old one.
    /// Whenever the journal cannot vouch for the whole period the method declines and the caller does a full scan.
    /// </summary>
    public sealed unsafe partial class DirectoryScanner
    {
        /// <summary>After this many refreshes, or this long, everything is listed from scratch again.</summary>
        public const int MaxRefreshesBetweenFullScans = 50;
        public static readonly TimeSpan MaxAgeOfFullScan = TimeSpan.FromDays(3);
        public const int MaxRefreshesOfFolderScan = 15;
        public static readonly TimeSpan MaxAgeOfFolderScan = TimeSpan.FromHours(24);
        /// <summary>Whole-drive scans: how far the drive's used space may move away from the scan total (compared with
        /// the last full scan) before a refresh is distrusted.  Measured noise over half an hour was about 20 MB.</summary>
        public const long SpaceDriftLimit = 256L << 20;
        /// <summary>The folders of this many largest files (of at least <see cref="LargeFileBytes"/>) are looked at on every
        /// refresh: a virtual disk or database can be held open for days, which the change journal never mentions.</summary>
        public const int LargestFilesWatched = 1000;
        public const long LargeFileBytes = 16L << 20;
        /// <summary>Test hook: spare room given to the copied scan (-1 = normal), to force the arrays to grow mid-refresh.</summary>
        internal static int SlackForTests = -1;

        sealed class Listing
        {
            public int Status;     // 0 listed, 1 access denied, 2 gone or replaced, 3 could not be listed, 4 device lost
            public Entry[] Entries;
            public int Count;
            public byte[] Names;   // as the worker read them (Entry.NameOfs)
            public char[] Wide;
            public long SelfMtime;
        }

        /// <summary>Why <paramref name="old"/> cannot be refreshed from the change journal, or null when it can be tried.</summary>
        public static string WhyNotRefreshable(FileTree old, VolumeInfo vol)
        {
            if (old == null) return "there is no earlier scan";
            if (old.FileId == null || old.JournalId == 0) return "the earlier scan did not record a change-journal position";
            if (vol == null || !vol.IsNtfs || !vol.IsLocal) return "the drive is not a local NTFS drive";
            if (old.ScanMethod == null || !old.ScanMethod.StartsWith("Directory enumeration", StringComparison.Ordinal))
                return "the earlier scan read the Master File Table";
            // A whole-drive scan is cross-checked against the drive's used space on every refresh; a folder scan has no
            // such check, so it is listed from scratch much sooner.
            bool wholeDrive = old.GapAtFullScan != long.MinValue;
            if (old.RefreshCount >= (wholeDrive ? MaxRefreshesBetweenFullScans : MaxRefreshesOfFolderScan) ||
                DateTime.Now - old.FullScanAt > (wholeDrive ? MaxAgeOfFullScan : MaxAgeOfFolderScan))
                return "a full scan is due";
            // replaced entries leave unused slots behind; once they are a third of a large scan, start afresh
            if (old.Count - old.ReachableCount > Math.Max(50_000, old.Count / 3)) return "a full scan is due";
            if (FolderVirtualization.Affects(old.RootPath)) return "this app is running inside a packaged (virtualized) environment";
            return null;
        }

        static int OpenByPathStatus(string path, out IntPtr h)
        {
            string nt = NtPath(path);
            fixed (char* p = nt)
                return Native.OpenDirectory(IntPtr.Zero, p, nt.Length, out h);
        }

        public static FileTree Refresh(FileTree old, VolumeInfo vol, int threads, ScanProgress progress,
            CancellationToken ct, SizeMetric metric, int recentDays, out string whyNot, Action verifySource = null)
        {
            whyNot = WhyNotRefreshable(old, vol);
            if (whyNot != null) return null;
            var sw = Stopwatch.StartNew();
            progress.Method = "Change journal";
            progress.Phase = "Checking what changed";
            var changes = UsnJournal.ReadSince(vol.Root, old.JournalId, old.JournalUsn, old.OpenFiles, out whyNot);
            bool bridged = false;
            if (changes == null)
            {
                // The journal itself no longer reaches back to this scan.  If the background follower kept a record of
                // the stretch in between, the refresh can still be done; otherwise it is a full scan.
                string journalWhy = whyNot;
                changes = JournalFollower.Bridge(vol.Root, old.JournalId, old.JournalUsn, out string bridgeWhy);
                if (changes == null)
                {
                    whyNot = journalWhy;
                    return null;
                }
                whyNot = null;
                bridged = true;
            }
            long journalMs = sw.ElapsedMilliseconds;
            int bufferSize = 256 * 1024;
            threads = Math.Max(1, Math.Min(threads, 64));

            int root = old.Root;
            string rootPath = old.RootPath;
            if (OpenByPathStatus(rootPath, out IntPtr rootHandle) != 0) { whyNot = "the scanned folder could not be opened"; return null; }
            long rootId = Native.FileIdOf(rootHandle);
            Native.NtClose(rootHandle);
            if (rootId == 0 || rootId != old.FileId[root]) { whyNot = "the scanned folder is not the same folder any more"; return null; }

            // 1. Which folders to list again: those the journal names, plus their ancestors up to the root.
            int n = old.Count;
            var alive = old.AllReachable ? null : old.Reachable();
            var oflags = old.Flags;
            var oids = old.FileId;
            var oparent = old.Parent;
            var list = new List<int>();
            int dirCount = 0, changed = 0, grew = 0;
            const NodeFlags NotListable = NodeFlags.Junction | NodeFlags.Virtual | NodeFlags.Metadata;

            // Folders the journal will NOT speak for: those of files that are open with changes already recorded
            // (nothing more is recorded until they are closed) and those of the largest files. They are listed and
            // compared with the scan on every refresh.
            var watchedIds = new HashSet<long>(old.OpenFiles.Values);
            foreach (long folder in changes.OpenFiles.Values) watchedIds.Add(folder);
            var watched = new List<int>();
            using (var inListBuf = new NativeScratch<byte>(n))
            {
                byte* inList = inListBuf.Ptr;
                using (var watchedNodeBuf = new NativeScratch<byte>(n))
                {
                    byte* watchedNode = watchedNodeBuf.Ptr;
                    MarkFoldersOfLargestFiles(old, alive, watchedNode);
                    for (int i = 0; i < n; i++)
                    {
                        if ((alive != null && !alive[i]) || (oflags[i] & NodeFlags.Directory) == 0) continue;
                        dirCount++;
                        if ((oflags[i] & NotListable) != 0) continue;
                        if (!changes.Parents.Contains(oids[i]))
                        {
                            if (watchedNode[i] != 0 || watchedIds.Contains(oids[i])) watched.Add(i);
                            continue;
                        }
                        changed++;
                        for (int v = i; v >= 0 && inList[v] == 0; v = oparent[v])
                        {
                            inList[v] = 1;
                            list.Add(v);
                            if (v == root) break;
                        }
                    }
                }
                // of the watched folders, only those whose listing differs from the scan need to be applied
                progress.Phase = "Checking files that are being written";
                foreach (int w in FoldersThatDiffer(old, watched, threads, bufferSize, ct))
                {
                    grew++;
                    for (int v = w; v >= 0 && inList[v] == 0; v = oparent[v])
                    {
                        inList[v] = 1;
                        list.Add(v);
                        if (v == root) break;
                    }
                }
                long watchMs = sw.ElapsedMilliseconds - journalMs;
                if (list.Count == 0)
                {
                    // nothing inside the scanned folder changed: the scan is current, only its journal position moves on
                    whyNot = SpaceDrift(old, vol, old.Alloc[root]);
                    if (whyNot != null) return null;
                    ct.ThrowIfCancellationRequested();
                    verifySource?.Invoke();
                    old.JournalUsn = changes.End.Usn;
                    old.OpenFiles = changes.OpenFiles;
                    old.ScannedAt = DateTime.Now;
                    old.RefreshNote = $"No changes ({changes.Records:N0} journal records, none inside {rootPath}; {watched.Count:N0} folders with open or very large files checked)";
                    return old;
                }
                if (list.Count > Math.Max(1000, dirCount / 2)) { whyNot = "most folders changed"; return null; }

                // group by depth: a folder is listed only after its parent was applied (names may have changed)
                var depth = new Dictionary<int, int>(list.Count);
                int maxDepth = 0;
                foreach (int v in list)
                {
                    int d = 0;
                    for (int x = v; x != root && x >= 0; x = oparent[x]) d++;
                    depth[v] = d;
                    if (d > maxDepth) maxDepth = d;
                }
                var levels = new List<int>[maxDepth + 1];
                foreach (int v in list) (levels[depth[v]] ?? (levels[depth[v]] = new List<int>())).Add(v);

                progress.Phase = "Listing changed folders";
                var b = SlackForTests >= 0
                    ? TreeBuilder.FromTree(old, SlackForTests, SlackForTests)
                    : TreeBuilder.FromTree(old, Math.Max(1 << 16, n / 4), Math.Max(1 << 20, old.Names.Length / 4));
                try
                {
                    try { b.Modified[root] = Directory.GetLastWriteTimeUtc(rootPath).ToFileTimeUtc(); } catch { }
                    var newDirs = new List<int>();
                    long filesListed = 0;
                    int removedDirs = 0, failed = 0;
                    var pool = new System.Collections.Concurrent.ConcurrentBag<Worker>();
                    var oldDirs = new List<int>();
                    var matched = new List<bool>();
                    try
                    {
                        for (int level = 0; level <= maxDepth; level++)
                        {
                            var nodes = levels[level];
                            if (nodes == null) continue;
                            ct.ThrowIfCancellationRequested();
                            // a. list this level in parallel (read-only on the builder)
                            var results = new Listing[nodes.Count];
                            var bflags = b.Flags;
                            Parallel.For(0, nodes.Count, new ParallelOptions { MaxDegreeOfParallelism = threads }, k =>
                            {
                                int node = nodes[k];
                                if ((bflags[node] & NodeFlags.Exists) == 0) return; // removed by its parent's listing
                                progress.WaitWhilePaused(ct);
                                if (!pool.TryTake(out Worker w)) w = new Worker { Buffer = Marshal.AllocHGlobal(bufferSize) };
                                try { results[k] = ListForRefresh(b, node, root, rootPath, old.FileId[node], w, bufferSize); }
                                finally { pool.Add(w); }
                            });

                            // b. apply, single-threaded
                            for (int k = 0; k < nodes.Count; k++)
                            {
                                int d = nodes[k];
                                var r = results[k];
                                if (r == null || (b.Flags[d] & NodeFlags.Exists) == 0) continue;
                                if (r.Status == 4) throw ScanUnavailableException.ForPath(rootPath);
                                if (r.Status == 3) { failed++; continue; }
                                if (r.Status == 1)
                                {
                                    // no longer readable: what a full scan would show
                                    b.Flags[d] |= NodeFlags.Denied;
                                    KillChildren(old, d, b.Flags);
                                    continue;
                                }
                                if (r.Status == 2)
                                {
                                    // Gone or replaced since its parent was listed a moment ago. Whatever happened is later in
                                    // the journal than this refresh's end point, so the next refresh sorts it out.
                                    if (d == root) { whyNot = "the scanned folder changed while it was being read"; return null; }
                                    KillSubtree(old, d, b.Flags);
                                    removedDirs++;
                                    continue;
                                }
                                b.Flags[d] &= ~NodeFlags.Denied;
                                if (r.SelfMtime != 0) b.Modified[d] = r.SelfMtime; // its own time; Build adds its children's again

                                // old children: files are replaced by the fresh listing, folders are matched by file id
                                oldDirs.Clear();
                                matched.Clear();
                                int cs = old.ChildStart[d], cc = old.ChildCount[d];
                                var flags = b.Flags;
                                for (int j = 0; j < cc; j++)
                                {
                                    int c = old.ChildList[cs + j];
                                    if ((flags[c] & NodeFlags.Exists) == 0) continue;
                                    if ((flags[c] & NodeFlags.Directory) != 0) { oldDirs.Add(c); matched.Add(false); }
                                    else flags[c] = NodeFlags.None;
                                }
                                Dictionary<long, int> byId = null;
                                if (oldDirs.Count > 16)
                                {
                                    byId = new Dictionary<long, int>(oldDirs.Count);
                                    for (int j = 0; j < oldDirs.Count; j++) byId[b.FileId[oldDirs[j]]] = j;
                                }

                                // how many new entries?
                                int fresh = 0, freshChars = 0, freshWide = 0;
                                for (int j = 0; j < r.Count; j++)
                                {
                                    ref Entry e = ref r.Entries[j];
                                    if (e.NameOfs >= 0) freshChars += e.NameLen;
                                    else freshWide += e.NameLen;
                                    bool isDir = (e.Attr & Native.FILE_ATTRIBUTE_DIRECTORY) != 0;
                                    if (isDir && FindOldDir(b, oldDirs, byId, e.FileId) >= 0) continue;
                                    fresh++;
                                }
                                int baseId = fresh > 0 ? b.ReserveNodes(fresh) : 0;
                                int nameBase = b.ReserveNames(freshChars);
                                int wideBase = b.ReserveWide(freshWide);
                                int nextId = baseId, namePos = nameBase, widePos = wideBase;
                                flags = b.Flags;
                                var parent = b.Parent;
                                var nameStart = b.NameStart;
                                var nameLen = b.NameLen;
                                var size = b.Size;
                                var alloc = b.Alloc;
                                var mod = b.Modified;
                                var fileIds = b.FileId;
                                var names = b.Names;
                                var wideNames = b.WideNames;
                                // a listed name into the scan's names: where it now starts
                                int Put(ref Entry e)
                                {
                                    if (e.NameOfs >= 0)
                                    {
                                        names.CopyFrom(r.Names, e.NameOfs, namePos, e.NameLen);
                                        namePos += e.NameLen;
                                        return namePos - e.NameLen;
                                    }
                                    wideNames.CopyFrom(r.Wide, ~e.NameOfs, widePos, e.NameLen);
                                    widePos += e.NameLen;
                                    return ~(widePos - e.NameLen);
                                }
                                for (int j = 0; j < r.Count; j++)
                                {
                                    ref Entry e = ref r.Entries[j];
                                    bool isDir = (e.Attr & Native.FILE_ATTRIBUTE_DIRECTORY) != 0;
                                    NodeFlags f = NodeFlags.Exists | MapAttributes(e.Attr, e.Tag);
                                    if (isDir)
                                    {
                                        bool link = (e.Attr & Native.FILE_ATTRIBUTE_REPARSE_POINT) != 0 && IsLinkTag(e.Tag);
                                        f |= NodeFlags.Directory;
                                        if (link) f |= NodeFlags.Junction;
                                        int oi = FindOldDir(b, oldDirs, byId, e.FileId);
                                        if (oi >= 0 && !matched[oi])
                                        {
                                            // the same folder as before (possibly renamed): keep it and everything below it
                                            matched[oi] = true;
                                            int c = oldDirs[oi];
                                            if (!SameName(b, nameStart[c], nameLen[c], r, e.NameOfs, e.NameLen))
                                            {
                                                nameStart[c] = Put(ref e);
                                                nameLen[c] = e.NameLen;
                                            }
                                            bool wasLink = (flags[c] & NodeFlags.Junction) != 0;
                                            if (link) { if (!wasLink) KillChildren(old, c, flags); }
                                            else if (wasLink) newDirs.Add(c);
                                            else if (inList[c] == 0) f |= flags[c] & NodeFlags.Denied; // not looked at again: keep what is known
                                            flags[c] = f;
                                            if (inList[c] != 0 || link || wasLink) mod[c] = e.Mtime; // its own time; Build adds its children's again
                                            continue;
                                        }
                                        if (nextId >= baseId + fresh) { failed++; continue; } // two entries with one id: not a listing to trust
                                        int id = nextId++;
                                        parent[id] = d;
                                        nameStart[id] = Put(ref e);
                                        nameLen[id] = e.NameLen;
                                        mod[id] = e.Mtime;
                                        size[id] = 0;
                                        alloc[id] = 0;
                                        fileIds[id] = e.FileId;
                                        flags[id] = f;
                                        if (!link) newDirs.Add(id);
                                    }
                                    else
                                    {
                                        if (nextId >= baseId + fresh) { failed++; continue; }
                                        int id = nextId++;
                                        parent[id] = d;
                                        nameStart[id] = Put(ref e);
                                        nameLen[id] = e.NameLen;
                                        mod[id] = e.Mtime;
                                        size[id] = e.Size;
                                        alloc[id] = e.Alloc;
                                        fileIds[id] = e.FileId;
                                        flags[id] = f;
                                        filesListed++;
                                    }
                                }
                                for (int j = 0; j < oldDirs.Count; j++)
                                    if (!matched[j]) { KillSubtree(old, oldDirs[j], flags); removedDirs++; }
                            }
                        }
                    }
                    finally
                    {
                        while (pool.TryTake(out Worker w)) Marshal.FreeHGlobal(w.Buffer);
                    }
                    if (failed > 0) { whyNot = "a changed folder could not be listed"; return null; }
                    long listMs = sw.ElapsedMilliseconds - journalMs;

                    // 2. New folders (created, moved in, or no longer a link) are scanned like in a full scan.
                    if (newDirs.Count > 0)
                    {
                        progress.Phase = "Scanning new folders";
                        var s = new DirectoryScanner(b, progress, ct, bufferSize) { _root = root, _rootPath = rootPath };
                        foreach (int id in newDirs) s._stack.Push(new Work { Id = id, Handle = IntPtr.Zero });
                        int workers = Math.Min(threads, Math.Max(1, newDirs.Count));
                        try
                        {
                            using (ct.Register(() => { lock (s._q) { s._done = true; Monitor.PulseAll(s._q); } }))
                            {
                                var ts = new Thread[workers];
                                for (int i = 0; i < workers; i++)
                                {
                                    ts[i] = new Thread(s.WorkerLoop) { IsBackground = true, Name = "refresh-" + i, Priority = progress.WorkerPriority };
                                    ts[i].Start();
                                }
                                foreach (var t in ts) t.Join();
                            }
                        }
                        finally
                        {
                            while (s._stack.Count > 0)
                            {
                                var w = s._stack.Pop();
                                if (w.Handle != IntPtr.Zero) Native.NtClose(w.Handle);
                            }
                        }
                        ct.ThrowIfCancellationRequested();
                        if (s._sourceLost) throw ScanUnavailableException.ForPath(rootPath);
                    }
                    long scanMs = sw.ElapsedMilliseconds - journalMs - listMs;

                    // 3. Totals.
                    progress.Phase = "Building tree";
                    int links = DedupeHardLinks(b, root, rootPath, out long dupBytes, restore: true);
                    var tree = FileTree.Build(b, root, rootPath, metric, recentDays);
                    b = null;
                    if (tree.OrphanCount > 0) { whyNot = "the refreshed scan failed its consistency check"; return null; }
                    whyNot = SpaceDrift(old, vol, tree.Alloc[tree.Root]);
                    if (whyNot != null) return null;
                    tree.OpenFiles = changes.OpenFiles;
                    tree.GapAtFullScan = old.GapAtFullScan;
                    tree.HardLinkDuplicateBytes = dupBytes;
                    sw.Stop();
                    tree.Elapsed = sw.Elapsed;
                    tree.ScanMethod = "Directory enumeration";
                    tree.ScanThreads = threads;
                    tree.FileSystem = vol.FileSystem;
                    tree.VolumeRoot = vol.Root;
                    tree.VolumeTotalBytes = vol.TotalBytes;
                    tree.VolumeFreeBytes = vol.FreeBytes;
                    tree.RequestedPath = old.RequestedPath;
                    tree.JournalId = old.JournalId;
                    tree.JournalUsn = changes.End.Usn;
                    tree.FullScanAt = old.FullScanAt;
                    tree.RefreshCount = old.RefreshCount + 1;
                    tree.RefreshFolders = changed + grew;
                    tree.RefreshNote = $"{changed:N0} changed folders ({list.Count:N0} listed again, {newDirs.Count:N0} new, {removedDirs:N0} removed), " +
                                       $"{grew:N0} of {watched.Count:N0} folders with open or very large files had changes, {changes.Records:N0} journal records";
                    if (bridged) tree.RefreshNote += " (older changes from the background record)";
                    tree.Notes.Add("Refreshed from the change journal: " + tree.RefreshNote + ".");
                    tree.Notes.Add($"Phases: journal {journalMs:N0} ms, open-file check {watchMs:N0} ms, list {listMs - watchMs:N0} ms, new folders {scanMs:N0} ms, " +
                                   $"totals {sw.ElapsedMilliseconds - journalMs - listMs - scanMs:N0} ms");
                    if (links > 0) tree.Notes.Add($"{links:N0} hard-linked files counted once.");
                    progress.Phase = "Done";
                    return tree;
                }
                finally { b?.Dispose(); }
            }
        }

        /// <summary>
        /// Whole-drive scans only: the drive's used space minus the scan total must stay about where it was at the last
        /// full scan.  If it moved, something grew or shrank that neither the journal nor the watched folders showed
        /// (a file some program has held open since before the journal's history began) - so do a full scan.
        /// </summary>
        static string SpaceDrift(FileTree old, VolumeInfo vol, long scanTotal)
        {
            if (old.GapAtFullScan == long.MinValue || !UsedBytesNow(vol, out long used)) return null;
            return SpaceDriftMessage(old.GapAtFullScan, used, scanTotal);
        }

        internal static string SpaceDriftMessage(long gapAtFullScan, long usedNow, long scanTotal)
        {
            long drift = usedNow - scanTotal - gapAtFullScan;
            return Math.Abs(drift) <= SpaceDriftLimit ? null
                : $"the drive's used space moved {Format.Bytes(Math.Abs(drift))} {(drift > 0 ? "more" : "less")} than the changed folders explain";
        }

        /// <summary>Marks the folders that hold the largest files of the scan.</summary>
        static void MarkFoldersOfLargestFiles(FileTree old, bool[] alive, byte* mark)
        {
            var big = new List<KeyValuePair<long, int>>();
            var flags = old.Flags;
            var alloc = old.Alloc;
            var size = old.Size;
            for (int i = 0; i < old.Count; i++)
            {
                if ((alive != null && !alive[i]) || (flags[i] & NodeFlags.Directory) != 0) continue;
                long bytes = Math.Max(alloc[i], size[i]);
                if (bytes >= LargeFileBytes) big.Add(new KeyValuePair<long, int>(bytes, i));
            }
            big.Sort((x, y) => y.Key.CompareTo(x.Key));
            for (int k = 0; k < big.Count && k < LargestFilesWatched; k++)
            {
                int p = old.Parent[big[k].Value];
                if (p >= 0) mark[p] = 1;
            }
        }

        const NodeFlags ListedAttributes = NodeFlags.Hidden | NodeFlags.System | NodeFlags.ReadOnly | NodeFlags.Compressed | NodeFlags.Sparse |
                                           NodeFlags.Reparse | NodeFlags.Offline | NodeFlags.Encrypted;

        /// <summary>
        /// Lists the given folders and returns those whose entries are not exactly what the scan has: a file grew, shrank
        /// or was touched without the journal saying so.  Unreadable or replaced folders are returned too, so the normal
        /// path deals with them.
        /// </summary>
        static List<int> FoldersThatDiffer(FileTree old, List<int> folders, int threads, int bufferSize, CancellationToken ct)
        {
            var differ = new List<int>();
            if (folders.Count == 0) return differ;
            var pool = new System.Collections.Concurrent.ConcurrentBag<Worker>();
            try
            {
                Parallel.For(0, folders.Count, new ParallelOptions { MaxDegreeOfParallelism = threads, CancellationToken = ct }, k =>
                {
                    int node = folders[k];
                    if (!pool.TryTake(out Worker w)) w = new Worker { Buffer = Marshal.AllocHGlobal(bufferSize) };
                    bool same;
                    try { same = ListingMatchesScan(old, node, w, bufferSize); }
                    finally { pool.Add(w); }
                    if (!same) lock (differ) differ.Add(node);
                });
            }
            finally
            {
                while (pool.TryTake(out Worker w)) Marshal.FreeHGlobal(w.Buffer);
            }
            differ.Sort();
            return differ;
        }

        static bool ListingMatchesScan(FileTree old, int node, Worker w, int bufferSize)
        {
            if (OpenByPathStatus(old.GetPath(node), out IntPtr h) != 0) return false;
            try
            {
                if (Native.FileIdOf(h) != old.FileId[node]) return false;
                w.Count = 0;
                w.NameLen = 0;
                w.WideLen = 0;
                w.SelfMtime = 0;
                byte restart = 1;
                while (true)
                {
                    int status = Native.NtQueryDirectoryFile(h, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out _,
                        (void*)w.Buffer, (uint)bufferSize, Native.FileIdFullDirectoryInformation, 0, IntPtr.Zero, restart);
                    restart = 0;
                    if (status == Native.STATUS_NO_MORE_FILES || status == Native.STATUS_NO_SUCH_FILE) break;
                    if (status != Native.STATUS_SUCCESS) return false;
                    Parse(w, (byte*)w.Buffer, Native.FileIdFullDirectoryInformation);
                }
            }
            finally { Native.NtClose(h); }

            int cs = old.ChildStart[node], cc = old.ChildCount[node];
            if (cc != w.Count) return false;
            // entries by name (two names of one hard-linked file in the same folder share a file id, so not by id)
            var byName = new Dictionary<string, int>(cc, StringComparer.Ordinal);
            for (int k = 0; k < cc; k++)
            {
                int c = old.ChildList[cs + k];
                byName[old.GetName(c)] = c;
            }
            for (int j = 0; j < w.Count; j++)
            {
                ref Entry e = ref w.Entries[j];
                if (!byName.TryGetValue(Letters.Text(w.NameBuf, w.WideBuf, e.NameOfs, e.NameLen), out int c)) return false;
                var f = old.Flags[c];
                bool isDir = (e.Attr & Native.FILE_ATTRIBUTE_DIRECTORY) != 0;
                if (isDir != ((f & NodeFlags.Directory) != 0) || old.FileId[c] != e.FileId) return false;
                if ((MapAttributes(e.Attr, e.Tag) & ListedAttributes) != (f & ListedAttributes)) return false;
                if (isDir)
                {
                    bool link = (e.Attr & Native.FILE_ATTRIBUTE_REPARSE_POINT) != 0 && IsLinkTag(e.Tag);
                    if (link != ((f & NodeFlags.Junction) != 0)) return false;
                    continue; // a folder's contents are its own business: the journal names it when they change
                }
                if (old.Modified[c] != e.Mtime) return false;
                // a secondary name of a hard-linked file carries no size in the scan (it is counted at another name)
                if ((f & NodeFlags.LinkDuplicate) == 0 && (old.Size[c] != e.Size || old.Alloc[c] != e.Alloc)) return false;
            }
            return true;
        }

        static int FindOldDir(TreeBuilder b, List<int> oldDirs, Dictionary<long, int> byId, long fileId)
        {
            if (fileId == 0 || fileId == -1) return -1;
            if (byId != null) return byId.TryGetValue(fileId, out int j) ? j : -1;
            var ids = b.FileId;
            for (int j = 0; j < oldDirs.Count; j++)
                if (ids[oldDirs[j]] == fileId) return j;
            return -1;
        }

        /// <summary>A name of the scan and a listed one have the same letters.</summary>
        static bool SameName(TreeBuilder a, int aStart, int aLen, Listing b, int bStart, int bLen)
        {
            if (aLen != bLen) return false;
            for (int i = 0; i < aLen; i++)
                if (a.LetterAt(aStart, i) != (bStart >= 0 ? (char)b.Names[bStart + i] : b.Wide[~bStart + i])) return false;
            return true;
        }

        /// <summary>Clears every entry below <paramref name="dir"/> (as the earlier scan knew it).</summary>
        static void KillChildren(FileTree old, int dir, NativeGrowBuffer<NodeFlags> flags)
        {
            int s = old.ChildStart[dir], c = old.ChildCount[dir];
            for (int k = 0; k < c; k++) KillSubtree(old, old.ChildList[s + k], flags);
        }

        static void KillSubtree(FileTree old, int node, NativeGrowBuffer<NodeFlags> flags)
        {
            var stack = new Stack<int>();
            stack.Push(node);
            while (stack.Count > 0)
            {
                int v = stack.Pop();
                flags[v] = NodeFlags.None;
                int s = old.ChildStart[v], c = old.ChildCount[v];
                for (int k = 0; k < c; k++) stack.Push(old.ChildList[s + k]);
            }
        }

        static Listing ListForRefresh(TreeBuilder b, int node, int root, string rootPath, long expectedId, Worker w, int bufferSize)
        {
            var r = new Listing();
            string path = b.PathOf(node, root, rootPath);
            int st = OpenByPathStatus(path, out IntPtr h);
            if (st != 0)
            {
                r.Status = DeviceLost(st) ? 4 : st == Native.STATUS_ACCESS_DENIED ? 1 : 2;
                return r;
            }
            try
            {
                if (Native.FileIdOf(h) != expectedId) { r.Status = 2; return r; }
                w.Count = 0;
                w.NameLen = 0;
                w.WideLen = 0;
                w.SelfMtime = 0;
                byte restart = 1;
                while (true)
                {
                    int status = Native.NtQueryDirectoryFile(h, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out _,
                        (void*)w.Buffer, (uint)bufferSize, Native.FileIdFullDirectoryInformation, 0, IntPtr.Zero, restart);
                    restart = 0;
                    if (status == Native.STATUS_NO_MORE_FILES || status == Native.STATUS_NO_SUCH_FILE) break;
                    if (status != Native.STATUS_SUCCESS)
                    {
                        r.Status = DeviceLost(status) ? 4 : status == Native.STATUS_ACCESS_DENIED && w.Count == 0 ? 1 : 3;
                        return r;
                    }
                    Parse(w, (byte*)w.Buffer, Native.FileIdFullDirectoryInformation);
                }
                r.Count = w.Count;
                r.SelfMtime = w.SelfMtime;
                r.Entries = new Entry[w.Count];
                Array.Copy(w.Entries, r.Entries, w.Count);
                r.Names = new byte[w.NameLen];
                Array.Copy(w.NameBuf, r.Names, w.NameLen);
                r.Wide = new char[w.WideLen];
                if (w.WideLen > 0) Array.Copy(w.WideBuf, r.Wide, w.WideLen);
                return r;
            }
            finally
            {
                Native.NtClose(h);
            }
        }
    }

    /// <summary>
    /// Detects folder virtualisation: an app started from a packaged (MSIX) program sees a merged view of AppData, in
    /// which a folder's listing does not correspond to one folder on disk.  The change journal describes the disk, not
    /// that view, so incremental refreshes are not attempted there.
    /// </summary>
    public static unsafe class FolderVirtualization
    {
        static int _state; // 0 unknown, 1 plain, 2 virtualised

        public static bool IsActive
        {
            get
            {
                if (_state == 0) _state = Detect() ? 2 : 1;
                return _state == 2;
            }
        }

        /// <summary>True when the scanned folder contains, or lies inside, the virtualised part of the profile.</summary>
        public static bool Affects(string rootPath)
        {
            if (!IsActive) return false;
            string appData = AppDataRoot();
            if (appData == null) return true;
            string a = appData.TrimEnd('\\') + "\\", r = rootPath.TrimEnd('\\') + "\\";
            if (a.StartsWith(r, StringComparison.OrdinalIgnoreCase)) return true;   // the scan contains AppData
            if (!r.StartsWith(a, StringComparison.OrdinalIgnoreCase)) return false; // elsewhere on the drive
            return !LooksPlain(rootPath);                                            // inside AppData: only a plain folder qualifies
        }

        /// <summary>A folder that lists the same by name and by file id is an ordinary folder on disk.</summary>
        static bool LooksPlain(string dir)
        {
            const int Size = 64 * 1024;
            IntPtr byName = Open(dir);
            if (byName == IntPtr.Zero) return false;
            IntPtr buffer = Marshal.AllocHGlobal(Size);
            try
            {
                long id = Native.FileIdOf(byName);
                if (id == 0 || Native.OpenDirectoryById(byName, id, out IntPtr byId) != 0) return false;
                try
                {
                    int x = CountEntries(byName, buffer, Size), y = CountEntries(byId, buffer, Size);
                    return x >= 0 && x == y;
                }
                finally { Native.NtClose(byId); }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
                Native.NtClose(byName);
            }
        }

        static string AppDataRoot()
        {
            try
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return string.IsNullOrEmpty(local) ? null : Path.GetDirectoryName(local.TrimEnd('\\'));
            }
            catch { return null; }
        }

        static IntPtr Open(string path)
        {
            string nt = @"\??\" + path;
            fixed (char* p = nt)
                return Native.OpenDirectory(IntPtr.Zero, p, nt.Length, out IntPtr h) == 0 ? h : IntPtr.Zero;
        }

        static int CountEntries(IntPtr h, IntPtr buffer, int size)
        {
            int count = 0;
            byte restart = 1;
            while (true)
            {
                int st = Native.NtQueryDirectoryFile(h, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out _, (void*)buffer, (uint)size,
                    Native.FileIdFullDirectoryInformation, 0, IntPtr.Zero, restart);
                restart = 0;
                if (st != 0) return st == Native.STATUS_NO_MORE_FILES ? count : -1;
                byte* p = (byte*)buffer;
                while (true)
                {
                    count++;
                    uint next = *(uint*)p;
                    if (next == 0) break;
                    p += next;
                }
            }
        }

        /// <summary>Opens AppData and AppData\Local by name and by file id: without virtualisation both give the same listing.</summary>
        static bool Detect()
        {
            string appData = AppDataRoot();
            if (appData == null) return false;
            const int Size = 64 * 1024;
            IntPtr buffer = Marshal.AllocHGlobal(Size);
            try
            {
                foreach (string dir in new[] { appData, Path.Combine(appData, "Local") })
                {
                    IntPtr byName = Open(dir);
                    if (byName == IntPtr.Zero) continue;
                    try
                    {
                        long id = Native.FileIdOf(byName);
                        if (id == 0) continue;
                        int st = Native.OpenDirectoryById(byName, id, out IntPtr byId);
                        if (st == Native.STATUS_NOT_SUPPORTED) return true;
                        if (st != 0) continue;
                        try
                        {
                            int a = CountEntries(byName, buffer, Size), b = CountEntries(byId, buffer, Size);
                            if (a >= 0 && b >= 0 && a != b) return true;
                        }
                        finally { Native.NtClose(byId); }
                    }
                    finally { Native.NtClose(byName); }
                }
            }
            catch { }
            finally { Marshal.FreeHGlobal(buffer); }
            return false;
        }
    }
}
