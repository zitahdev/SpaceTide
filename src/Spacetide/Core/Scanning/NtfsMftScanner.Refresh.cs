using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Spacetide.Core.Scanning
{
    /// <summary>
    /// What a Fast scan keeps so that it can be brought up to date without reading the whole index again: for every
    /// record the parts the finished scan no longer shows (a folder's own size and time - the scan holds totals -, the
    /// folder a name was read in, the record's use count), every further name of hard-linked files, and where
    /// Windows' record of changes stood.  Everything else is taken from the scan itself.  Roughly 20 bytes per record;
    /// also kept with a saved scan when rereading the rotating disk would be expensive.
    /// </summary>
    public sealed unsafe class MftState
    {
        internal NativeArena _arena;
        internal int Records, RecSize;
        internal bool SaveWithTree;
        internal long ClusterSize, Serial;
        internal NativeArray<int> ParentDiffRec = NativeArray<int>.Empty; // records whose captured parent differs from FileTree.Parent, ascending
        internal NativeArray<int> ParentDiffVal = NativeArray<int>.Empty; // the folder record each such record's name was read in
        internal NativeArray<ushort> Seq = NativeArray<ushort>.Empty, ParentSeq = NativeArray<ushort>.Empty; // per record: its use count, and the use count its name expects of that folder
        internal NativeArray<int> DirRec = NativeArray<int>.Empty;        // every folder record, ascending ...
        internal CompactLongs DirSize, DirAlloc;                          // ... with the folder's own figures
        internal NativeArray<long> DirTime = NativeArray<long>.Empty;
        internal NativeArray<NtfsMftScanner.Link> Links = NativeArray<NtfsMftScanner.Link>.Empty;     // every further name (hard links), as read
        internal NativeArray<NtfsMftScanner.Link> Exchanged = NativeArray<NtfsMftScanner.Link>.Empty; // first names the WinSxS rule replaced, as read
        internal int NamesLength;              // how much of the scan's name pool all of this refers to
        internal int WideLength;               //   and of its pool of names with letters beyond U+00FF
        internal int LinkNodes;                // entries the scan has for further names (to size the next one)
        internal long Gap = long.MinValue;     // drive's used space minus the scan total at the last full scan
        public ulong JournalId;                // Windows' record of changes: which one,
        public long JournalUsn;                //   where it stood when the scan began,
        public long OverlapUsn;                //   and from where the next refresh reads it (a little earlier)
        /// <summary>Records the last refresh read again, ascending (for checks).</summary>
        public int[] LastRead = new int[0];

        internal void TrimWorkingSet()
        {
            _arena?.TrimWorkingSet();
            if (ParentDiffRec?.Owner != null && ParentDiffRec.Owner != _arena) ParentDiffRec.Owner.TrimWorkingSet();
            if (ParentDiffVal?.Owner != null && ParentDiffVal.Owner != _arena) ParentDiffVal.Owner.TrimWorkingSet();
            if (Exchanged?.Owner != null && Exchanged.Owner != _arena) Exchanged.Owner.TrimWorkingSet();
        }

        /// <summary>Restores the per-record captured parent array by overlaying <see cref="ParentDiffRec"/> on <paramref name="tree"/>.Parent.</summary>
        internal void CopyParentsTo(FileTree tree, int* dst, int n)
        {
            if (n > 0) NativeArray<int>.CopyMemory(tree.Parent.Ptr, dst, (long)n * sizeof(int));
            int* recs = ParentDiffRec.Ptr;
            int* vals = ParentDiffVal.Ptr;
            int len = ParentDiffRec.Length;
            for (int i = 0; i < len; i++)
            {
                int r = recs[i];
                if ((uint)r < (uint)n) dst[r] = vals[i];
            }
        }

        internal int[] RestoreParents(FileTree tree)
        {
            var dst = new int[Records];
            if (Records > 0)
                fixed (int* dp = dst) CopyParentsTo(tree, dp, Records);
            return dst;
        }

        /// <summary>Compresses a full captured parent array (legacy SCMFT1) into sparse diffs against <paramref name="treeParent"/>.</summary>
        internal void SealParents(int* capturedParent, NativeArray<int> treeParent)
        {
            int n = Records;
            int* tp = treeParent.Ptr;
            var recs = new List<int>();
            var vals = new List<int>();
            for (int r = 0; r < n; r++)
                if (capturedParent[r] != tp[r]) { recs.Add(r); vals.Add(capturedParent[r]); }
            if (recs.Count == 0)
            {
                ParentDiffRec = NativeArray<int>.Empty;
                ParentDiffVal = NativeArray<int>.Empty;
                return;
            }
            var rBuf = NativeArray<int>.Allocate(recs.Count, preferFileBacked: false);
            var vBuf = NativeArray<int>.Allocate(vals.Count, preferFileBacked: false);
            for (int i = 0; i < recs.Count; i++) { rBuf[i] = recs[i]; vBuf[i] = vals[i]; }
            ParentDiffRec = rBuf;
            ParentDiffVal = vBuf;
        }
    }

#if TESTS   // the developer copy only: tests and checks use it
    /// <summary>Tests: a small NTFS index held in memory, which the Fast scan reads instead of a drive.</summary>
    public sealed class MftImage
    {
        public byte[] Bytes;                   // the whole pretend volume
        public int RecordSize = 1024, ClusterSize = 4096;
        public long[][] MftRuns;               // { first cluster of the index stream, cluster on the volume, clusters }
        public int Records;
        public byte[] Bitmap;                  // one bit per record (null: every record may be in use)
        public long TotalClusters, FreeClusters;
        public string Root = "X:\\";
    }
#endif

    public sealed unsafe partial class NtfsMftScanner
    {
        /// <summary>A record's entry as the last scan had it, noted before the record is read again.</summary>
        internal struct Slot
        {
            public int Record, Parent, NameStart;
            public long Size, Alloc, Modified;
            public NodeFlags Flags;
            public ushort Seq, ParentSeq, NameLen;
        }

        struct Stretch
        {
            public int First, Count;
        }

        sealed class RefreshInput
        {
            public Action VerifySource;
            public IEnumerable<long> Ids;      // file ids Windows recorded a change for (the files and their folders)
            public int Folders;                // folders among them (for the user)
            public long JournalRecords, JournalMs;
            public Dictionary<long, long> OpenFiles;
            public long EndUsn, OverlapUsn;
        }

        const int RunGap = 16;                 // records: a gap this small is read through rather than skipped
        const int RunBytes = 1 << 20;
        const int MaxRecordQueries = 4096;     // use grouped sector reads for a long backlog
        bool _queryRecords;
        Stretch[] _runs;
        int _reads;
        byte* _mark;                           // per record: 1 = to be read in this round, 2 = read again

        // ------------------------------------------------------------------ what is kept

        MftState Capture(Link[] links)
        {
            int n = _records;
            var flagsBuf = _b.Flags;
            var sizeBuf = _b.Size;
            var allocBuf = _b.Alloc;
            var timeBuf = _b.Modified;
            var seqBuf = _seq;
            var parentSeqBuf = _parentSeq;
            const NodeFlags Folder = NodeFlags.Exists | NodeFlags.Directory;

            // Count directories in parallel first so every column of MftState packs into one file-backed NativeArena.
            const int blockSize = 65536;
            int blocks = (n - 1) / blockSize + 1;
            var offsets = new int[blocks + 1];
            Parallel.For(0, blocks, block =>
            {
                NodeFlags* flags = flagsBuf.Ptr;
                int start = block * blockSize, end = start + Math.Min(blockSize, n - start);
                int count = 0;
                for (int r = start; r < end; r++)
                    if ((flags[r] & Folder) == Folder) count++;
                offsets[block + 1] = count;
            });
            for (int block = 0; block < blocks; block++) offsets[block + 1] += offsets[block];
            int dirs = offsets[blocks];

            var layout = new NativeArenaLayout();
            long offSeq = layout.Reserve<ushort>(n);
            long offParentSeq = layout.Reserve<ushort>(n);
            long offDirRec = layout.Reserve<int>(dirs);
            long offDirSize = layout.Reserve<uint>(dirs);
            long offDirAlloc = layout.Reserve<uint>(dirs);
            long offDirTime = layout.Reserve<long>(dirs);
            long offLinks = layout.Reserve<Link>(links.Length);
            var arena = layout.Allocate(preferFileBacked: true);

            var seqOut = arena.Slice<ushort>(offSeq, n);
            var parentSeqOut = arena.Slice<ushort>(offParentSeq, n);
            var dirRec = arena.Slice<int>(offDirRec, dirs);
            var dirSize = CompactLongs.FromRaw(arena.Slice<uint>(offDirSize, dirs), null);
            var dirAlloc = CompactLongs.FromRaw(arena.Slice<uint>(offDirAlloc, dirs), null);
            var dirTime = arena.Slice<long>(offDirTime, dirs);
            var linksOut = arena.Slice<Link>(offLinks, links.Length);

            Parallel.Invoke(
                () => NativeArray<ushort>.CopyMemory(seqBuf.Ptr, seqOut.Ptr, (long)n * sizeof(ushort)),
                () => NativeArray<ushort>.CopyMemory(parentSeqBuf.Ptr, parentSeqOut.Ptr, (long)n * sizeof(ushort)),
                () => { if (links.Length > 0) linksOut.CopyFrom(links, 0, 0, links.Length); },
                () =>
                {
                    if (dirs == 0) return;
                    Parallel.For(0, blocks, block =>
                    {
                        NodeFlags* flags = flagsBuf.Ptr;
                        long* size = sizeBuf.Ptr, alloc = allocBuf.Ptr, time = timeBuf.Ptr;
                        int* dRec = dirRec.Ptr;
                        long* dTime = dirTime.Ptr;
                        int start = block * blockSize, end = start + Math.Min(blockSize, n - start);
                        for (int r = start, i = offsets[block]; r < end; r++)
                        {
                            if ((flags[r] & Folder) != Folder) continue;
                            dRec[i] = r;
                            dirSize.SetParallel(i, size[r]);
                            dirAlloc.SetParallel(i, alloc[r]);
                            dTime[i++] = time[r];
                        }
                        sizeBuf.ReleasePages(start, end - start);
                        allocBuf.ReleasePages(start, end - start);
                        timeBuf.ReleasePages(start, end - start);
                    });
                    dirSize.TrimOverflow();
                    dirAlloc.TrimOverflow();
                });

            return new MftState
            {
                _arena = arena,
                Records = n, RecSize = _recSize, ClusterSize = _clusterSize, Serial = _vd.VolumeSerialNumber,
                Seq = seqOut, ParentSeq = parentSeqOut, DirRec = dirRec, DirSize = dirSize, DirAlloc = dirAlloc, DirTime = dirTime,
                Links = linksOut, NamesLength = _b.NamesLength, WideLength = _b.WideLength,
            };
        }

        void KeepState(FileTree tree, MftState st, UsnJournal.Position at, Task<UsnJournal.Changes> history, int linkNames, long ms)
        {
            st.LinkNodes = linkNames;
            if (_vd.TotalClusters > 0) st.Gap = (_vd.TotalClusters - _vd.FreeClusters) * _clusterSize - tree.Alloc[tree.Root];
            if (_image == null)
            {
                UsnJournal.Changes h = null;
                try { h = history.Result; } catch { }
                // without Windows' record of changes the scan stands as it is; it just cannot be refreshed
                if (h == null || h.End.JournalId != at.JournalId) return;
                st.JournalId = at.JournalId;
                st.JournalUsn = at.Usn;
                st.OverlapUsn = Math.Min(h.RecentUsn, at.Usn);
                tree.OpenFiles = h.OpenFiles;
            }
            st.TrimWorkingSet();
            tree.Mft = st;
            tree.Notes.Add($"Kept for a Fast refresh: {st.DirRec.Length:N0} folders, {st.Links.Length:N0} further names ({ms:N0} ms).");
        }

        /// <summary>The extension records a base record lists; a refresh reads them along with it.</summary>
        void CollectListed(Worker w, byte* a, uint len, int r)
        {
            if (a[8] == 0)
            {
                uint vl = *(uint*)(a + 0x10);
                ushort vo = *(ushort*)(a + 0x14);
                if ((long)vo + vl <= len) ListEntries(w, a + vo, (int)vl, r);
                return;
            }
            // a long list lives outside the record
            byte[] list = len >= 0x40 ? ReadAttributeValue(w.Handle, a) : null;
            if (list == null) throw new ScanException("an attribute list could not be read");
            fixed (byte* p = list) ListEntries(w, p, list.Length, r);
        }

        void ListEntries(Worker w, byte* p, int n, int r)
        {
            int pos = 0;
            while (pos + 0x1A <= n)
            {
                byte* e = p + pos;
                ushort len = *(ushort*)(e + 4);
                if (len < 0x1A || pos + len > n) break;
                ulong seg = *(ulong*)(e + 0x10) & RefMask;
                if (seg != (ulong)r && seg < (ulong)_records) w.Listed.Add((int)seg);
                pos += len;
            }
        }

        // ------------------------------------------------------------------ refresh

        /// <summary>Why <paramref name="old"/> cannot be brought up to date record by record, or null when it can be tried.</summary>
        public static string WhyNotRefreshable(FileTree old)
        {
            if (old == null) return "there is no earlier scan";
            if (old.Mft == null) return "the scan has no baseline for the drive's change journal";
            if (old.RefreshCount >= DirectoryScanner.MaxRefreshesBetweenFullScans || DateTime.Now - old.FullScanAt > DirectoryScanner.MaxAgeOfFullScan)
                return "a full scan is due";
            return null;
        }

        /// <summary>
        /// Brings a Fast scan up to date by reading only the index records that changed since: those Windows' record
        /// of changes names (each file and its folder), NTFS' own files, files that were being written, the largest
        /// files, and what the app itself removed.  Each is read again together with its extension records; all other
        /// records are taken from the last scan; then names, hard links and totals are worked out exactly as in a full
        /// scan.  Returns null with a reason on any doubt (the caller scans in full), and <paramref name="old"/> itself
        /// when nothing differs.
        /// </summary>
        public static FileTree Refresh(FileTree old, VolumeInfo vol, ScanProgress progress, CancellationToken ct,
            SizeMetric metric, int recentDays, out string whyNot, Action verifySource = null)
        {
            whyNot = WhyNotRefreshable(old);
            if (whyNot != null) return null;
            if (vol == null || vol.Letter == '\0') { whyNot = "the drive has no letter"; return null; }
            var st = old.Mft;
            var sw = Stopwatch.StartNew();
            using var source = verifySource == null ? new ScanSource(vol.Root) : null;
            if (source != null) verifySource = source.Verify;
            progress.Method = "NTFS MFT";
            progress.Phase = "Checking what changed";
            long recentAfter = DateTime.UtcNow.AddSeconds(-OverlapSeconds).ToFileTimeUtc();
            var changes = UsnJournal.ReadSince(vol.Root, st.JournalId, st.OverlapUsn, old.OpenFiles, out whyNot, null, recentAfter, collectFiles: true);
            if (changes == null) return null;
            if (changes.End.Usn < st.JournalUsn) { whyNot = "the change journal is behind the saved scan"; return null; }
            var ids = new HashSet<long>(changes.Files);
            ids.UnionWith(changes.Parents);
            foreach (var kv in old.OpenFiles) { ids.Add(kv.Key); ids.Add(kv.Value); }
            foreach (var kv in changes.OpenFiles) { ids.Add(kv.Key); ids.Add(kv.Value); }
            var input = new RefreshInput
            {
                VerifySource = verifySource,
                Ids = ids, Folders = changes.Parents.Count, JournalRecords = changes.Records, JournalMs = sw.ElapsedMilliseconds,
                OpenFiles = changes.OpenFiles, EndUsn = changes.End.Usn, OverlapUsn = Math.Min(changes.RecentUsn, changes.End.Usn),
            };
            // NTFS can serve sparse requests directly from its metadata cache. A growing index still needs the
            // allocation bitmap. A rejected record query retries the original grouped reader from the same baseline.
            bool query = vol.SeekPenalty == true && st.SaveWithTree && ids.Count <= MaxRecordQueries;
            var tree = TryRefresh(old, vol, progress, ct, metric, recentDays, input, sw, query, out bool retry, out whyNot);
            if (!retry) return tree;
            string queryError = whyNot;
            Interlocked.Exchange(ref progress.BytesRead, 0);
            tree = TryRefresh(old, vol, progress, ct, metric, recentDays, input, sw, false, out _, out whyNot);
            if (tree != null) tree.Notes.Add("Used grouped index reads after an NTFS record query failed: " + queryError + ".");
            return tree;
        }

        static FileTree TryRefresh(FileTree old, VolumeInfo vol, ScanProgress progress, CancellationToken ct,
            SizeMetric metric, int recentDays, RefreshInput input, Stopwatch sw, bool query, out bool retry, out string whyNot)
        {
            retry = false;
            var st = old.Mft;
            var s = new NtfsMftScanner(@"\\.\" + vol.Letter + ":", progress, ct);
            // The last scan's records are laid out while the volume is being opened: the one needs nothing from the
            // drive, and the other is mostly waiting for Windows.
            var load = Task.Run(() => s.LoadState(old, st));
            try
            {
                try { s.Prepare(query ? st.Records : 0); }
                finally
                {
                    try { load.Wait(); } catch { }
                }
                if (load.IsFaulted) throw load.Exception.InnerException ?? load.Exception;
                return s.RunRefresh(old, vol.Root, vol.SeekPenalty, input, metric, recentDays, sw, out whyNot);
            }
            catch (OperationCanceledException) { throw; }
            catch (ScanUnavailableException) { throw; }
            catch (Exception ex)
            {
                retry = s._queryRecords && ex is ScanException;
                whyNot = "the drive's index could not be read (" + ex.Message + ")";
                return null;
            }
            finally
            {
                s._seq?.Dispose(); s._seq = null;
                s._parentSeq?.Dispose(); s._parentSeq = null;
                s._b?.Dispose(); s._b = null;
            }
        }

        FileTree RunRefresh(FileTree old, string rootName, bool? seekPenalty, RefreshInput input, SizeMetric metric, int recentDays,
            Stopwatch sw, out string whyNot)
        {
            whyNot = null;
            var st = old.Mft;
            long tVolume = sw.ElapsedMilliseconds;
            if (_recSize != st.RecSize || _clusterSize != st.ClusterSize || _vd.VolumeSerialNumber != st.Serial)
            {
                whyNot = "the drive is not the one that was scanned";
                return null;
            }
            if (_records < st.Records) { whyNot = "the drive's index is shorter than it was"; return null; }
            if (_records > st.Records)
            {
                // the index grew: room for the new records
                _b.ReserveNodesExact(_records - st.Records);
                _seq.EnsureCapacity(_records);
                _parentSeq.EnsureCapacity(_records);
            }

            // 1. Which records to read again.
            using (var markBuf = new NativeScratch<byte>(_records))
            {
                _mark = markBuf.Ptr;
                try
                {
                    var first = new List<int>();
                    foreach (long id in input.Ids) Want((long)((ulong)id & RefMask), first);
                    int named = first.Count;
                    // NTFS' own files change without a word in the record of changes (which is one of them)
                    for (int r = 0; r < 16; r++) Want(r, first);
                    if (ExtendRecord < old.Count && (old.Flags[ExtendRecord] & NodeFlags.Exists) != 0)
                        foreach (int d in old.Descendants(ExtendRecord))
                            if (d < st.Records) Want(d, first);
                    // what the app removed or changed itself since the scan: the scan's figures for these are no longer the drive's
                    var touched = old.Touched?.ToArray();
                    if (touched != null)
                        foreach (int id in touched)
                            if (id < st.Records) Want(id, first);
                    // the largest files: a virtual disk or a database can be held open for days, and nothing is recorded meanwhile
                    var big = new List<KeyValuePair<long, int>>();
                    for (int r = 0; r < st.Records; r++)
                    {
                        var f = old.Flags[r];
                        if ((f & NodeFlags.Exists) == 0 || (f & (NodeFlags.Directory | NodeFlags.Deleted)) != 0) continue;
                        long bytes = Math.Max(old.Alloc[r], old.Size[r]);
                        if (bytes >= DirectoryScanner.LargeFileBytes) big.Add(new KeyValuePair<long, int>(bytes, r));
                    }
                    big.Sort((x, y) => y.Key.CompareTo(x.Key));
                    for (int k = 0; k < big.Count && k < DirectoryScanner.LargestFilesWatched; k++) Want(big[k].Value, first);
                    // and the part of the index that did not exist yet
                    for (int r = st.Records; r < _records; r++)
                        if (InUse(r)) Want(r, first);
                    // Single records are read from all over the index; a full scan reads it in one sweep. Where the two cross
                    // has not been measured, so the limit is kept low: 2% of the index (at least 50,000 records).
                    if (first.Count > Math.Max(50_000, _records / 50)) { whyNot = "so much has changed that a full scan is quicker"; return null; }
                    first.Sort();
                    long tCopy = sw.ElapsedMilliseconds - tVolume;      // choosing what to read

                    // 2. Read them, and whatever belongs to them.
                    _p.Phase = "Reading what changed";
                    var workers = ReadRecords(first, WorkerCount(seekPenalty), out int rounds, out int read);
                    long tRead = sw.ElapsedMilliseconds - tVolume - tCopy;

                    // 3. From here on exactly as a full scan.
                    _p.Phase = "Putting it together";
                    var fresh = ApplyPatches(workers);
                    long tFresh = sw.ElapsedMilliseconds;
                    long used = (_vd.TotalClusters - _vd.FreeClusters) * _clusterSize;
                    bool checkSpace = st.Gap != long.MinValue && _vd.TotalClusters > 0;
                    var lastRead = new List<int>(read);
                    for (int r = 0; r < _records; r++)
                        if (_mark[r] == 2) lastRead.Add(r);
                    string what = $"{read:N0} of {_records:N0} records read again in {rounds} round(s): {named:N0} named by {input.JournalRecords:N0} recorded changes, " +
                                  $"{first.Count - named:N0} watched (system files, files being written, the largest files), {read - first.Count:N0} extension and base records";
                    if (_records == st.Records && NothingChanged(workers, st, fresh))
                    {
                        if (checkSpace)
                        {
                            whyNot = DirectoryScanner.SpaceDriftMessage(st.Gap, used, old.Alloc[old.Root]);
                            if (whyNot != null) return null;
                        }
                        input.VerifySource?.Invoke();
                        st.JournalUsn = input.EndUsn;
                        st.OverlapUsn = input.OverlapUsn;
                        st.LastRead = lastRead.ToArray();
                        if (input.OpenFiles != null) old.OpenFiles = input.OpenFiles;
                        old.ScannedAt = DateTime.Now;
                        old.RefreshNote = "No changes (" + what + ")";
                        _p.Phase = "Done";
                        return old;
                    }
                    var all = new Link[st.Links.Length + fresh.Length];
                    int kept = 0;
                    Link* oldLinks = st.Links.Ptr;
                    for (int i = 0, len = st.Links.Length; i < len; i++)
                        if (_mark[oldLinks[i].Record] != 2) all[kept++] = oldLinks[i];
                    Array.Copy(fresh, 0, all, kept, fresh.Length);
                    Array.Resize(ref all, kept + fresh.Length);
                    var state = Capture(all);
                    state.SaveWithTree = st.SaveWithTree;
                    long tKeep = sw.ElapsedMilliseconds;
                    int linkNames = ResolveLinks(all, state);
                    long tHard = sw.ElapsedMilliseconds;
                    CheckNamesAndParents(rootName, state);
                    long tLink = sw.ElapsedMilliseconds - tVolume - tCopy - tRead;
                    Hint(rootName, _b.Count + 1, _b.NamesLength);
                    var tree = BuildTree(rootName, metric, recentDays);
                    if (checkSpace)
                    {
                        whyNot = DirectoryScanner.SpaceDriftMessage(st.Gap, used, tree.Alloc[tree.Root]);
                        if (whyNot != null) return null;
                    }
                    sw.Stop();

                    state.LinkNodes = linkNames;
                    state.Gap = st.Gap;
                    state.JournalId = st.JournalId;
                    state.JournalUsn = input.EndUsn;
                    state.OverlapUsn = input.OverlapUsn;
                    state.LastRead = lastRead.ToArray();
                    state.TrimWorkingSet();
                    tree.Mft = state;
                    if (input.OpenFiles != null) tree.OpenFiles = input.OpenFiles;
                    tree.Elapsed = sw.Elapsed;
                    Describe(tree, rootName, workers.Length);
                    tree.RequestedPath = old.RequestedPath;
                    tree.FullScanAt = old.FullScanAt;
                    tree.RefreshCount = old.RefreshCount + 1;
                    tree.RefreshFolders = input.Folders;
                    tree.RefreshNote = what;
                    tree.Notes.Add("Fast refresh: " + what + ".");
                    string route = _queryRecords ? "queried from NTFS" : _direct ? "straight from the disk" : "through the volume";
                    tree.Notes.Add($"Phases: record of changes {input.JournalMs:N0} ms, volume and route {tVolume - input.JournalMs:N0} ms (open {_tOpen:N0}, index map {_tMap:N0}, route {_tRoute:N0}; " +
                                   $"the last scan's records were laid out meanwhile in {_tLoad:N0} ms), choosing {tCopy:N0} ms, " +
                                   $"read {tRead:N0} ms ({_reads:N0} reads, {tRead * 1000.0 / Math.Max(1, read):0.0} ms per 1,000 records, {route}), names and hard links {tLink:N0} ms (kept for next time {tKeep - tFresh:N0}, hard links {tHard - tKeep:N0}), " +
                                   $"tree {sw.ElapsedMilliseconds - tVolume - tCopy - tRead - tLink:N0} ms ({FileTree.LastBuildInfo}); {linkNames:N0} extra hard-link names.");
                    _p.Phase = "Done";
                    return tree;
                }
                finally { _mark = null; }
            }
        }

        void Want(long r, List<int> list)
        {
            if (r < 0 || r >= _records || _mark[r] != 0) return;
            _mark[r] = 1;
            list.Add((int)r);
        }

        long _tLoad;

        /// <summary>
        /// A new builder holding every record as the last scan read it.  It needs nothing from the drive, so it runs
        /// while the volume is being opened; the size of the index as it is now is dealt with afterwards.
        /// </summary>
        void LoadState(FileTree old, MftState st)
        {
            var sw = Stopwatch.StartNew();
            int n0 = st.Records;
            // Room for an index that grew a little, for the hard-link names and for the names of what is read again -
            // all of it under the 3% that FileTree.Build accepts without copying the arrays once more.
            int spare = Math.Max(4096, (n0 + st.LinkNodes) / 64);
            int nameSpare = Math.Max(1 << 16, st.NamesLength / 36);
            _b = new TreeBuilder(n0 + st.LinkNodes + spare, st.NamesLength + nameSpare, trackFileIds: false)
            {
                NameGrowth = Math.Max(1 << 20, st.NamesLength / 16),
            };
            _b.SetCount(n0);
            _b.ReserveNames(st.NamesLength);
            _b.ReserveWide(st.WideLength);
            bool largeMft = n0 >= 10_000_000;
            long seqReserve = n0 < 4096 ? (512L << 10) : (32L << 20);
            _seq = new NativeGrowBuffer<ushort>(n0 + spare, seqReserve, preferFileBacked: largeMft);
            _parentSeq = new NativeGrowBuffer<ushort>(n0 + spare, seqReserve, preferFileBacked: largeMft);
            var b = _b;
            var rec = st.DirRec;
            var seqBuf = _seq;
            var parentSeqBuf = _parentSeq;
            Parallel.Invoke(
                () =>
                {
                    // folders: their own size and time (the finished scan holds the totals of everything below them)
                    old.Size.CopyTo(b.Size.Ptr, n0);
                    int* dr = rec.Ptr;
                    long* bs = b.Size.Ptr;
                    for (int i = 0, len = rec.Length; i < len; i++) bs[dr[i]] = st.DirSize[i];
                },
                () =>
                {
                    old.Alloc.CopyTo(b.Alloc.Ptr, n0);
                    int* dr = rec.Ptr;
                    long* ba = b.Alloc.Ptr;
                    for (int i = 0, len = rec.Length; i < len; i++) ba[dr[i]] = st.DirAlloc[i];
                },
                () =>
                {
                    if (n0 > 0) NativeArray<long>.CopyMemory(old.Modified.Ptr, b.Modified.Ptr, (long)n0 * sizeof(long));
                    int* dr = rec.Ptr;
                    long* dt = st.DirTime.Ptr, bm = b.Modified.Ptr;
                    for (int i = 0, len = rec.Length; i < len; i++) bm[dr[i]] = dt[i];
                },
                () =>
                {
                    // a mark the finished scan adds to everything below $Extend; it is worked out again
                    old.Flags.CopyTo(b.Flags.Ptr, n0);
                    NodeFlags* flags = b.Flags.Ptr;
                    for (int r = 16; r < n0; r++) flags[r] &= ~NodeFlags.Metadata;
                },
                () =>
                {
                    // first names the hard-link step exchanged: back to the name as read
                    if (n0 > 0) NativeArray<int>.CopyMemory(old.NameStart.Ptr, b.NameStart.Ptr, (long)n0 * sizeof(int));
                    old.NameLen.CopyTo(b.NameLen.Ptr, n0);
                    Link* ex = st.Exchanged.Ptr;
                    int* ns = b.NameStart.Ptr;
                    ushort* nl = b.NameLen.Ptr;
                    for (int i = 0, len = st.Exchanged.Length; i < len; i++)
                    {
                        var x = ex[i];
                        ns[x.Record] = x.Start;
                        nl[x.Record] = x.Len;
                    }
                },
                () => st.CopyParentsTo(old, b.Parent.Ptr, n0),
                () =>
                {
                    if (st.NamesLength > 0) NativeArray<byte>.CopyMemory(old.Names.Ptr, b.Names.Ptr, st.NamesLength);
                    if (st.WideLength > 0) NativeArray<char>.CopyMemory(old.WideNames.Ptr, b.WideNames.Ptr, (long)st.WideLength * sizeof(char));
                },
                () =>
                {
                    if (n0 > 0)
                    {
                        NativeArray<ushort>.CopyMemory(st.Seq.Ptr, seqBuf.Ptr, (long)n0 * sizeof(ushort));
                        NativeArray<ushort>.CopyMemory(st.ParentSeq.Ptr, parentSeqBuf.Ptr, (long)n0 * sizeof(ushort));
                    }
                });
            _tLoad = sw.ElapsedMilliseconds;
        }

        /// <summary>
        /// Reads the given records again, then - round by round - the base record of every extension record met and the
        /// extension records every base record lists, so that a file is never put together from old and new parts.
        /// </summary>
        Worker[] ReadRecords(List<int> pending, int maxWorkers, out int rounds, out int total)
        {
            // The cached NTFS query returns just one record plus its header.
            int bufBytes = _queryRecords ? _recSize + 16 : RunBytes + 2 * (int)Math.Max(_clusterSize, _recSize);
            var workers = new List<Worker>();
            rounds = 0;
            total = 0;
            try
            {
                while (pending.Count > 0)
                {
                    if (++rounds > 8) throw new ScanException("the extension records did not settle");
                    total += pending.Count;
                    _runs = PlanRuns(pending);
                    if (_queryRecords && total > MaxRecordQueries) throw new ScanException("too many separate NTFS record queries");
                    _reads += _queryRecords ? pending.Count : _runs.Length;
                    _nextChunk = -1;
                    int n = Math.Max(1, Math.Min(maxWorkers, _runs.Length));
                    while (workers.Count < n)
                    {
                        var w = new Worker { Bases = new List<int>(), Listed = new List<int>(), Before = new List<Slot>(), NameRecs = new List<int>() };
                        workers.Add(w);
                        w.Handle = OpenData();
                        w.Buffer = AlignedAlloc(bufBytes);
                        if (w.Buffer == IntPtr.Zero) throw new OutOfMemoryException("Could not allocate the MFT read buffer.");
                    }
                    if (n == 1) RefreshLoop(workers[0]);
                    else
                    {
                        var threads = new Thread[n];
                        for (int i = 0; i < n; i++)
                        {
                            var w = workers[i];
                            threads[i] = new Thread(() => RefreshLoop(w)) { IsBackground = true, Name = "mft-" + i, Priority = _p.WorkerPriority };
                            threads[i].Start();
                        }
                        foreach (var t in threads) t.Join();
                    }
                    _ct.ThrowIfCancellationRequested();
                    if (_error != null) throw new ScanException(_error);
                    if (_readErrors > 0) throw new ScanException(_readErrors + " blocks could not be read");
                    pending = new List<int>();
                    foreach (var w in workers)
                    {
                        foreach (int r in w.Bases) Want(r, pending);
                        foreach (int r in w.Listed) Want(r, pending);
                        w.Bases.Clear();
                        w.Listed.Clear();
                    }
                    pending.Sort();
                }
            }
            finally
            {
                foreach (var w in workers)
                {
                    w.Handle?.Dispose();
                    AlignedFree(w.Buffer);
                }
            }
            // a record caught half-written reads as damaged; a full scan sorts that out
            int damaged = 0;
            foreach (var w in workers) damaged += w.Damaged;
            if (damaged > 0) throw new ScanException(damaged + " records were being written while they were read");
            return workers.ToArray();
        }

        Stretch[] PlanRuns(List<int> sorted)
        {
            var runs = new List<Stretch>();
            int max = Math.Max(1, RunBytes / _recSize);
            int first = sorted[0], last = first;
            for (int i = 1; i < sorted.Count; i++)
            {
                int r = sorted[i];
                if (r - last <= RunGap && r - first < max)
                {
                    last = r;
                    continue;
                }
                runs.Add(new Stretch { First = first, Count = last - first + 1 });
                first = last = r;
            }
            runs.Add(new Stretch { First = first, Count = last - first + 1 });
            return runs.ToArray();
        }

        void RefreshLoop(Worker w)
        {
            try
            {
                while (!_ct.IsCancellationRequested && _error == null)
                {
                    _p.WaitWhilePaused(_ct);
                    int i = Interlocked.Increment(ref _nextChunk);
                    if (i >= _runs.Length) break;
                    var run = _runs[i];
                    if (_queryRecords)
                    {
                        w.NameLen = 0;
                        w.WideLen = 0;
                        w.NameRecs.Clear();
                        for (int r = run.First; r < run.First + run.Count; r++)
                        {
                            if (_mark[r] != 1) continue;
                            byte* rec = QueryRecord(w.Handle, (byte*)w.Buffer, r);
                            _mark[r] = 2;
                            RefreshRecord(w, rec, r);
                            if (rec != null) Interlocked.Add(ref _p.BytesRead, _recSize);
                        }
                        CommitNames(w, run.First, run.Count);
                        continue;
                    }
                    long start = (long)run.First * _recSize;
                    long aligned = start / _clusterSize * _clusterSize;
                    int bytes = (int)RoundUp(start - aligned + (long)run.Count * _recSize, _clusterSize);
                    byte* buf = (byte*)w.Buffer;
                    if (!ReadStream(w.Handle, _mftExtents, aligned, bytes, buf))
                    {
                        Interlocked.Increment(ref _readErrors);
                        continue;
                    }
                    w.NameLen = 0;
                    w.WideLen = 0;
                    w.NameRecs.Clear();
                    byte* p = buf + (start - aligned);
                    for (int k = 0; k < run.Count; k++)
                    {
                        int r = run.First + k;
                        if (_mark[r] != 1) continue;    // a record in a gap, or one read in an earlier round
                        _mark[r] = 2;
                        RefreshRecord(w, p + (long)k * _recSize, r);
                    }
                    CommitNames(w, run.First, run.Count);
                    Interlocked.Add(ref _p.BytesRead, bytes);
                }
            }
            catch (Exception ex)
            {
                _error = "MFT parsing failed: " + ex.Message;
            }
        }

        /// <summary>Forgets what the last scan knew about a record and reads it as a full scan would.</summary>
        void RefreshRecord(Worker w, byte* rec, int r)
        {
            var b = _b;
            w.Before.Add(new Slot
            {
                Record = r, Parent = b.Parent[r], NameStart = b.NameStart[r], NameLen = b.NameLen[r], Size = b.Size[r], Alloc = b.Alloc[r],
                Modified = b.Modified[r], Flags = b.Flags[r], Seq = _seq[r], ParentSeq = _parentSeq[r],
            });
            // exactly what a record a full scan never touches looks like
            b.Parent[r] = 0;
            b.NameStart[r] = 0;
            b.NameLen[r] = 0;
            b.Size[r] = 0;
            b.Alloc[r] = 0;
            b.Modified[r] = 0;
            b.Flags[r] = NodeFlags.None;
            _seq[r] = 0;
            _parentSeq[r] = 0;
            if (rec == null || !InUse(r)) return;
            if (_queryRecords) ParseIntactRecord(w, rec, r);
            else ParseRecord(w, rec, r);
        }

        byte* QueryRecord(SafeFileHandle handle, byte* output, int record)
        {
            long requested = record;
            bool read;
            uint got;
#if TESTS
            if (_image != null)
            {
                read = ReadStream(null, _mftExtents, requested * _recSize, _recSize, output + 12);
                got = (uint)(_recSize + 12);
                *(long*)output = record == _previousRecordForTest ? requested - 1 : requested;
                *(int*)(output + 8) = _recSize;
            }
            else
#endif
                read = Native.DeviceIoControl(handle, Native.FSCTL_GET_NTFS_FILE_RECORD, &requested, sizeof(long),
                    output, (uint)(_recSize + 16), out got, IntPtr.Zero);
            if (!read || got < 12 + _recSize || *(uint*)(output + 8) != _recSize)
                throw new ScanException("NTFS could not supply a complete file record");
            ulong found = *(ulong*)output & RefMask;
            byte* rec = output + 12;
            if (found > (ulong)record || *(uint*)rec != FILE_SIGNATURE || (*(ushort*)(rec + 0x16) & 1) == 0 ||
                !NormalizeQueriedRecord(rec, _recSize))
                throw new ScanException("NTFS supplied an inconsistent file record");
            // NTFS returns the nearest occupied ordinal at or below the request, including extension records.
            return found == (ulong)record ? rec : null;
        }

        internal static bool NormalizeQueriedRecord(byte* rec, int size)
        {
            // Windows can return sector trailers already restored. Accept that representation only when every
            // trailer matches its saved word. The on-disk representation goes through the ordinary torn-write check.
            int offset = *(ushort*)(rec + 4), count = *(ushort*)(rec + 6);
            if (offset < 0x2A || count < 2 || (count - 1) * 512 != size || offset + count * 2 > 510) return false;
            ushort* saved = (ushort*)(rec + offset);
            for (int i = 1; i < count; i++)
                if (*(ushort*)(rec + i * 512 - 2) != saved[i]) return ApplyFixups(rec, size);
            return true;
        }

        /// <summary>True when every record that was read again is as the last scan had it.</summary>
        bool NothingChanged(Worker[] workers, MftState st, Link[] fresh)
        {
            var b = _b;
            foreach (var w in workers)
            {
                foreach (var o in w.Before)
                {
                    int r = o.Record;
                    var f = b.Flags[r];
                    // the two adjustments the last scan's entries already carry
                    if (r == RootRecord) f = (f | NodeFlags.Directory | NodeFlags.Exists) & ~(NodeFlags.Metadata | NodeFlags.Hidden | NodeFlags.System);
                    else if (b.NameLen[r] == 0) f &= ~NodeFlags.Exists;
                    if (f != o.Flags) return false;
                    if ((f & NodeFlags.Exists) == 0) continue;
                    if (b.Size[r] != o.Size || b.Alloc[r] != o.Alloc || b.Modified[r] != o.Modified || b.Parent[r] != o.Parent ||
                        _seq[r] != o.Seq || _parentSeq[r] != o.ParentSeq) return false;
                    if (r == RootRecord) continue;      // the scan calls it by the drive's name
                    if (b.NameLen[r] != o.NameLen) return false;
                    int now = b.NameStart[r];
                    for (int i = 0; i < o.NameLen; i++)
                        if (b.LetterAt(now, i) != b.LetterAt(o.NameStart, i)) return false;
                }
            }
            // and so are their further names
            var before = new Dictionary<string, int>();
            int open = 0;
            Link* oldLinks = st.Links.Ptr;
            for (int i = 0, len = st.Links.Length; i < len; i++)
            {
                var l = oldLinks[i];
                if (_mark[l.Record] != 2) continue;
                string key = LinkKey(l);
                before.TryGetValue(key, out int c);
                before[key] = c + 1;
                open++;
            }
            foreach (var l in fresh)
            {
                string key = LinkKey(l);
                if (!before.TryGetValue(key, out int c) || c == 0) return false;
                before[key] = c - 1;
                open--;
            }
            return open == 0;
        }

        string LinkKey(Link l) => l.Record + "|" + l.ParentRef + "|" + Letters.Text(_b.Names.Ptr, _b.WideNames.Ptr, l.Start, l.Len);

        // ------------------------------------------------------------------ tests

#if TESTS   // the developer copy only: tests and checks use it
        void PrepareImage(MftImage img)
        {
            _image = img.Bytes;
            _recSize = img.RecordSize;
            _clusterSize = img.ClusterSize;
            _records = img.Records;
            _mftExtents = new List<Extent>();
            foreach (var r in img.MftRuns) _mftExtents.Add(new Extent { Vcn = r[0], Lcn = r[1], Clusters = r[2] });
            _bitmap = img.Bitmap;
            if (_bitmap != null && _bitmap.Length * 8L < _records) _records = _bitmap.Length * 8;
            _vd = new NTFS_VOLUME_DATA_BUFFER { TotalClusters = img.TotalClusters, FreeClusters = img.FreeClusters, VolumeSerialNumber = 1 };
        }

        /// <summary>Tests: a full scan of an index held in memory.</summary>
        internal static FileTree ScanImage(MftImage img, bool keepState = true, ScanProgress progress = null)
        {
            var s = new NtfsMftScanner("image", progress ?? new ScanProgress(), CancellationToken.None);
            s.PrepareImage(img);
            return s.Run(new VolumeInfo { Root = img.Root }, SizeMetric.OnDisk, 30, keepState);
        }

        int _previousRecordForTest = -1;
        bool _stallFirstTwoForTest;
        int _queriesForTest;

        internal static FileTree ScanQueriedImage(MftImage img, int previousRecord, out long queried, ScanProgress progress,
            bool stallFirstTwo = false)
        {
            if (img.RecordSize != 1024 || img.Bitmap == null) throw new ArgumentException(nameof(img));
            var s = new NtfsMftScanner("image", progress, CancellationToken.None)
                { _tryRecordReads = true, _previousRecordForTest = previousRecord, _stallFirstTwoForTest = stallFirstTwo };
            s.PrepareImage(img);
            var t = s.Run(new VolumeInfo { Root = img.Root }, SizeMetric.OnDisk, 30);
            queried = s._queriedBytes;
            return t;
        }

        /// <summary>Tests: a refresh of an index held in memory, told which file ids Windows would have recorded.</summary>
        internal static FileTree RefreshImage(FileTree old, MftImage img, IEnumerable<long> changed, out string whyNot)
        {
            whyNot = WhyNotRefreshable(old);
            if (whyNot != null) return null;
            var s = new NtfsMftScanner("image", new ScanProgress(), CancellationToken.None);
            s.PrepareImage(img);
            try
            {
                s.LoadState(old, old.Mft);
                return s.RunRefresh(old, img.Root, null, new RefreshInput { Ids = changed, OpenFiles = old.OpenFiles }, SizeMetric.OnDisk, 30, Stopwatch.StartNew(), out whyNot);
            }
            catch (Exception ex)
            {
                whyNot = "the index could not be read (" + ex.Message + ")";
                return null;
            }
        }
#endif
    }
}
