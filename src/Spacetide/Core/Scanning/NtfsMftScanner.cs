using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Spacetide.Core.Scanning
{
    /// <summary>
    /// Fast scan: reads the NTFS Master File Table - the file system's own index of every file - as raw sectors
    /// (administrator rights required) instead of opening millions of folders.  The index is read in large aligned
    /// pieces by several threads, each 1-4 KB record is decoded in place, and the folder tree is rebuilt from the
    /// parent references.  Records not in use are skipped with the index's own in-use map ($BITMAP).
    ///
    /// The class is split by concern:
    ///   NtfsMftScanner.cs          the scan from start to finish (Scan, Run) and its tuning hooks
    ///   NtfsMftScanner.Reading.cs  opening the volume, the route to the sectors, the index's layout, raw reads
    ///   NtfsMftScanner.QueuedReads.cs  overlapped reads of large NVMe indexes with gaps
    ///   NtfsMftScanner.Parsing.cs  the reader threads and the decoding of one record
    ///   NtfsMftScanner.Names.cs    names held in extension records, hard links, and the WinSxS rule
    ///   NtfsMftScanner.Refresh.cs  the Fast refresh: reading only the records that changed
    ///   NtfsMftScanner.Deleted.cs  (developer copy) the records not in use: what deleted files left behind
    /// </summary>
    public sealed unsafe partial class NtfsMftScanner
    {
        [StructLayout(LayoutKind.Sequential)]
        struct NTFS_VOLUME_DATA_BUFFER
        {
            public long VolumeSerialNumber, NumberSectors, TotalClusters, FreeClusters, TotalReserved;
            public uint BytesPerSector, BytesPerCluster, BytesPerFileRecordSegment, ClustersPerFileRecordSegment;
            public long MftValidDataLength, MftStartLcn, Mft2StartLcn, MftZoneStart, MftZoneEnd;
        }

        struct Extent
        {
            public long Vcn, Lcn, Clusters; // Lcn < 0: sparse
        }

        struct Chunk
        {
            public long StreamOffset; // byte offset inside the $MFT stream
            public int Bytes;         // bytes to read (cluster multiple)
            public int FirstRecord;
            public int Records;
        }

        sealed class Patch
        {
            public int Base;
            public ushort BaseSeq;  // the base record's sequence number, as the extension record names it (0: not given)
            public int From;        // the extension record it was read from
            public long Size, Alloc;
            public bool Named;      // carries a name: its characters at Start (Len of them) in the name pool
            public int Start;
            public ushort Len;
            public byte Namespace;
            public ulong ParentRef;
        }

        /// <summary>A further name of a record (a hard link), its characters stored in the scan's name pool.</summary>
        internal struct Link
        {
            public int Record;
            public int Start;
            public ulong ParentRef;
            public ushort Len;
        }

        sealed class Worker
        {
            public SafeFileHandle Handle;
            public IntPtr Buffer;
            public byte[] NameBuf = new byte[1 << 18];
            public int NameLen;
            public char[] WideBuf;     // names with a letter beyond U+00FF (made when the first is read)
            public int WideLen;
            public List<int> NameRecs; // refresh only: the changed records within a stretch
            public readonly List<Patch> Patches = new List<Patch>();
            // Further names of records (hard links).  A name is copied once, from the record into the reader's
            // buffer and with the buffer into the pool - no string is made for it.  Until the buffer is handed
            // over, Start counts from the buffer's beginning; LinksDone / PatchesDone say how far that is done.
            public readonly List<Link> Links = new List<Link>();
            public int LinksDone, PatchesDone;
            public readonly List<int> DosOnly = new List<int>();
            public long Files, Dirs, Bytes;
            public int Damaged;
#if TESTS
            public long TRead, TParse;  // Stopwatch ticks this reader spent waiting for the drive, and taking records apart
#endif
            // a refresh only: records that must be read as well - the base record of an extension record that was
            // read, and the extension records a base record lists
            public List<int> Bases, Listed;
            public List<Slot> Before;
        }

        internal const uint FILE_SIGNATURE = 0x454C4946; // "FILE"
        internal const uint AT_STANDARD_INFORMATION = 0x10, AT_FILE_NAME = 0x30, AT_DATA = 0x80, AT_INDEX_ALLOCATION = 0xA0,
                   AT_BITMAP = 0xB0, AT_REPARSE_POINT = 0xC0, AT_ATTRIBUTE_LIST = 0x20, AT_END = 0xFFFFFFFF;
        internal const ulong RefMask = 0x0000FFFFFFFFFFFFUL;
        const int RootRecord = 5, BadClusRecord = 8, ExtendRecord = 11;

        readonly string _volumePath;
        readonly ScanProgress _p;
        readonly CancellationToken _ct;
        int _recSize;
        long _clusterSize;
        int _records;
        List<Extent> _mftExtents;
        byte[] _bitmap;
        Chunk[] _chunks;
        int _nextChunk = -1;
        bool _tryRecordReads;
        long _queriedBytes;
        TreeBuilder _b;
        NativeGrowBuffer<ushort> _seq, _parentSeq;
        string _error;
        int _readErrors;
        NTFS_VOLUME_DATA_BUFFER _vd;
        /// <summary>Tests: the "drive" is this block of memory (see <see cref="MftImage"/>); no handle is opened.</summary>
        byte[] _image = null;

        NtfsMftScanner(string volumePath, ScanProgress p, CancellationToken ct)
        {
            _volumePath = volumePath;
            _p = p;
            _ct = ct;
        }

        /// <param name="keepState">Keep what a later <see cref="Refresh"/> needs (roughly 20 bytes per record).</param>
        public static FileTree Scan(VolumeInfo vol, ScanProgress progress, CancellationToken ct, SizeMetric metric, int recentDays, bool keepState = true)
        {
            if (vol.Letter == '\0') throw new ScanException("MFT scanning needs a drive letter.");
            var s = new NtfsMftScanner(@"\\.\" + vol.Letter + ":", progress, ct);
            try
            {
                return s.Run(vol, metric, recentDays, keepState);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (s._direct)
            {
                // The direct disk route passed its check but then failed part-way: read everything again through the
                // volume, which is slower but always works.  This scan only: a shared switch flipped for it sent the
                // scans of other drives running at the same time the slow way too, and two such fallbacks at once could
                // leave it flipped for good.
                Interlocked.Exchange(ref progress.BytesRead, 0);
                var again = new NtfsMftScanner(@"\\.\" + vol.Letter + ":", progress, ct) { _throughVolume = true };
                var tree = again.Run(vol, metric, recentDays, keepState);
                tree.Notes.Insert(0, "Reading straight from the disk failed (" + ex.Message + "); the volume route was used instead.");
                return tree;
            }
        }

        // Tuning hooks used by the elevated self-test (0 = automatic).
        public static int WorkersOverride;
        public static int ChunkMBOverride;
        public static bool BufferedOverride;
        /// <summary>0 = automatic (straight from the disk whenever that is proven safe), 1 = always through the volume.</summary>
        public static int RouteOverride;
        /// <summary>This scan reads through the volume (the direct route failed part-way for it).</summary>
        bool _throughVolume;
        /// <summary>Tests: read the index in pieces this small, so that even a tiny one is shared out among several readers.</summary>
        internal static int ChunkBytesForTests = 0;     // set by the developer copy's tests only

        long _tOpen, _tMap, _tRoute;    // where the time of Prepare went (ms)

        /// <summary>Opens the volume, reads its geometry and where the MFT lies, and picks the route for the bulk read.</summary>
        void Prepare(int queryRecordsIfCount = 0)
        {
            var sw = Stopwatch.StartNew();
            NTFS_VOLUME_DATA_BUFFER vd;
            using (var h = OpenVolume())
            {
                if (!Native.DeviceIoControl(h, Native.FSCTL_GET_NTFS_VOLUME_DATA, null, 0, &vd, (uint)sizeof(NTFS_VOLUME_DATA_BUFFER), out _, IntPtr.Zero))
                    throw new ScanException("FSCTL_GET_NTFS_VOLUME_DATA failed (error " + Marshal.GetLastWin32Error() + ").");
                _tOpen = sw.ElapsedMilliseconds;
                _recSize = (int)vd.BytesPerFileRecordSegment;
                _clusterSize = vd.BytesPerCluster;
                if (_recSize < 512 || _recSize > 65536 || _clusterSize < 512)
                    throw new ScanException("Unexpected NTFS geometry.");
                long records = vd.MftValidDataLength / _recSize;
                if (records <= RootRecord || records > int.MaxValue - 1024) throw new ScanException("Unexpected MFT size.");
                _records = (int)records;
                _queryRecords = _records == queryRecordsIfCount;
                if (!_queryRecords)
                {
                    ReadMftLayout(h, vd);
                    _tMap = sw.ElapsedMilliseconds - _tOpen;
                    ChooseRoute(h, vd.MftStartLcn * _clusterSize);
                    _tRoute = sw.ElapsedMilliseconds - _tOpen - _tMap;
                }
            }
            _vd = vd;
        }

        // What the last scan of a drive needed (entries including hard-link names, and characters of names), so the
        // next one sets its arrays up large enough at once instead of enlarging them half-way.
        static readonly object HintLock = new object();
        static string _hintRoot;
        static int _hintNodes, _hintNames;

        public static void Hint(string volumeRoot, int nodes, int nameChars)
        {
            lock (HintLock)
            {
                _hintRoot = volumeRoot;
                _hintNodes = nodes;
                _hintNames = nameChars;
            }
        }

        int WorkerCount(bool? seekPenalty)
        {
            int n = seekPenalty == true ? 2 : Math.Max(2, Math.Min(Environment.ProcessorCount, 8));
            if (WorkersOverride > 0) n = WorkersOverride;
            return n;
        }

        FileTree Run(VolumeInfo vol, SizeMetric metric, int recentDays, bool keepState = true)
        {
            var sw = Stopwatch.StartNew();
            _p.Method = "NTFS MFT";
            _p.Phase = "Getting ready";
            // Where Windows' record of changes stands is noted before the drive is read: everything that happens from
            // here on is found by the next refresh.  The record itself (which files are being written right now) is
            // read alongside the scan.
            var journalAt = default(UsnJournal.Position);
            Task<UsnJournal.Changes> history = null;
            if (keepState && _image == null)
            {
                journalAt = UsnJournal.Query(vol.Root);
                if (journalAt.IsValid)
                {
                    long recentAfter = DateTime.UtcNow.AddSeconds(-OverlapSeconds).ToFileTimeUtc();
                    history = Task.Run(() => UsnJournal.History(vol.Root, null, recentAfter));
                }
            }
            if (_image == null) Prepare();
            bool disk = _direct;
#if TESTS
            disk |= _imageFile != null;
#endif
            bool queued = disk && vol.SeekPenalty == false && vol.BusType == "NVMe" &&
                          (long)_records * _recSize >= (256L << 20) && ChunkMBOverride == 0 && ChunkBytesForTests == 0 &&
                          HasReadGaps() && OrderedExtents();
            PlanChunks(vol.SeekPenalty, queued);
            queued &= _p.BytesToRead >= (32L << 20);
            long tVolume = sw.ElapsedMilliseconds;

            int nodes = _records + 16, nameChars = Math.Max(1 << 20, _records * 14);
            bool sampleNames = queued && nameChars > (4 << 20);
            lock (HintLock)
            {
                if (_hintRoot != null && string.Equals(_hintRoot, vol.Root, StringComparison.OrdinalIgnoreCase))
                {
                    // 1% and 2% to spare: FileTree.Build copies the arrays once more when over 3% of them is unused
                    if (_hintNodes > _records && _hintNodes < 2L * _records) nodes = Math.Max(nodes, _hintNodes + _hintNodes / 100);
                    if (_hintNames > 0 && _hintNames < int.MaxValue / 2)
                    {
                        nameChars = Math.Max(nameChars, _hintNames + _hintNames / 50);
                        sampleNames = false;
                    }
                }
            }
            bool mapColumns = _image == null && _records >= 2_000_000 && vol.SeekPenalty == false;
            if (mapColumns)
            {
                // Include room for aliases before mapping. An unusually high link count can
                // still grow the columns through ReserveNodesExact after the readers finish.
                nodes = Math.Max(nodes, _records + Math.Min(_records / 16, int.MaxValue - 1024 - _records));
                sampleNames = false;
            }
            _b = new TreeBuilder(nodes, sampleNames ? 4 << 20 : nameChars, trackFileIds: false, mapColumns: mapColumns);
            try
            {
                if (sampleNames)
                {
                    // Once the first four million characters have arrived, use the completed reads
                    // to size the pool. Bound the estimate by the ordinary first growth on this index.
                    var progress = _p;
                    long ceiling = 2L * nameChars;
                    _b.EstimateNameCapacity = used =>
                    {
                        long read = Interlocked.Read(ref progress.BytesRead);
                        long planned = Interlocked.Read(ref progress.BytesToRead);
                        if (read <= 0) return nameChars;
                        double expected = used * (double)planned / read;
                        return (long)Math.Min(ceiling, Math.Max(used * 1.05, expected * 1.02));
                    };
                }
                _b.SetCount(_records);
                long seqReserve = _records < 4096 ? (512L << 10) : (256L << 20);
                _seq = new NativeGrowBuffer<ushort>(_records, seqReserve, preferFileBacked: false);
                _parentSeq = new NativeGrowBuffer<ushort>(_records, seqReserve, preferFileBacked: false);
                if (_p.Live?.TrackFolders == true)
                    _p.Records = new LiveRecords(_b, RootRecord, vol.Root, _seq, _parentSeq);
                long tLayout = sw.ElapsedMilliseconds;

                _p.Phase = "Reading the drive";
                int readers = WorkerCount(vol.SeekPenalty);
                // When the whole index must be read from a spinning disk, one reader keeps successive requests in order.
                if (_direct && vol.SeekPenalty == true && WorkersOverride <= 0 && _p.BytesToRead >= (long)_records * _recSize)
                {
                    readers = 1;
                    _tryRecordReads = _recSize == 1024 && _bitmap != null && _p.BytesToRead >= (256L << 20) &&
                        ChunkMBOverride == 0 && ChunkBytesForTests == 0 && RouteOverride == 0;
                }
#if TESTS
                if (RawMftBenchmark) _tryRecordReads = false;
                if (_image != null && _tryRecordReads) readers = 1;
#endif
                int workerCount = Math.Min(readers, Math.Max(1, _chunks.Length));
                var workers = new Worker[workerCount];
                var threads = new Thread[workerCount];
                int maxChunkBytes = MaxChunkBytes();
                int depth = queued ? Math.Min(QueueDepth, (_chunks.Length - 1) / workerCount + 1) : 1;
                int stride = depth > 1 ? (int)RoundUp(maxChunkBytes, 65536) : maxChunkBytes;
                int bufBytes = checked(stride * depth);
                int started = 0;
                try
                {
                    for (int i = 0; i < workerCount; i++)
                    {
                        var w = workers[i] = new Worker { Handle = OpenData() };
                        w.Buffer = AlignedAlloc(bufBytes);
                        if (w.Buffer == IntPtr.Zero) throw new OutOfMemoryException("Could not allocate the MFT read buffer.");
                    }
                    for (int i = 0; i < workerCount; i++)
                    {
                        var w = workers[i];
                        threads[i] = new Thread(() => WorkerLoop(w, depth, stride)) { IsBackground = true, Name = "mft-" + i, Priority = _p.WorkerPriority };
                        threads[i].Start();
                        started++;
                    }
                }
                finally
                {
                    for (int i = 0; i < started; i++) threads[i].Join();
                    _p.Records?.Close();
                    _p.Records = null;
                    foreach (var w in workers)
                    {
                        if (w == null) continue;
                        w.Handle?.Dispose();
                        AlignedFree(w.Buffer);
                    }
                }
                _ct.ThrowIfCancellationRequested();
                if (_error != null) throw new ScanException(_error);
                if (_readErrors > _chunks.Length / 10 + 2) throw new ScanException("Too many read errors while reading the MFT.");
                // on the direct route not a single unreadable block is accepted: the caller repeats the scan through the volume
                if ((_direct || queued) && _readErrors > 0) throw new ScanException(_readErrors + " blocks could not be read from the index.");

                _b.EstimateNameCapacity = null;
                long tRead = sw.ElapsedMilliseconds - tLayout;
                _p.Phase = "Putting it together";
                int damaged = 0;
                foreach (var w in workers) { damaged += w.Damaged; }
                var links = ApplyPatches(workers);
                // what a later refresh starts from: taken here, when every record's entry depends on that record alone
                MftState state = null;
                long tState = sw.ElapsedMilliseconds;
                // Not from a scan that could not read all of the index (the volume route lets a few pieces go): its gaps would
                // be carried over by every refresh until the next full scan, the drive's used space and the scan's total
                // having drifted apart already when the gap was measured.
                if (keepState && _readErrors == 0 && (history != null || _image != null)) state = Capture(links);
                tState = sw.ElapsedMilliseconds - tState;
                if (mapColumns)
                {
                    state?.TrimWorkingSet();
                    _b.Parent.ReleasePages();
                }
                int linkNames = ResolveLinks(links, state);
                long tNames = sw.ElapsedMilliseconds - tLayout - tRead;
                int inUse = CheckNamesAndParents(vol.Root, state);
                long tLink = sw.ElapsedMilliseconds - tLayout - tRead;
                Hint(vol.Root, _b.Count + 1, _b.NamesLength);

                if (mapColumns)
                {
                    _b.Modified.ReleasePages();
                    _b.Names.ReleasePages();
                    _b.NameStart.ReleasePages();
                }
                var tree = BuildTree(vol.Root, metric, recentDays);
                if (mapColumns) tree.TrimWorkingSet();

                sw.Stop();
                long tBuild = sw.ElapsedMilliseconds - tLayout - tRead - tLink;
                long readBytes = Interlocked.Read(ref _p.BytesRead);
                string route = _queriedBytes == 0 ? (_direct ? "straight from the disk" : "through the volume")
                    : _queriedBytes == readBytes ? "queried from NTFS"
                    : $"{Format.Bytes(_queriedBytes)} queried from NTFS, the rest straight from the disk";
                tree.Notes.Add($"Phases: layout {tLayout:N0} ms (volume and route {tVolume:N0} ms: open {_tOpen:N0}, index map {_tMap:N0}, route {_tRoute:N0}; memory {tLayout - tVolume:N0} ms), " +
                               $"read+parse {tRead:N0} ms ({readBytes / 1048576.0 / Math.Max(1, tRead) * 1000:N0} MB/s, " +
                               $"{workerCount} {(workerCount == 1 ? "reader" : "readers")} x {Format.Bytes(maxChunkBytes)}{(depth > 1 ? ", queue depth " + depth : "")}, {route}), " +
                               $"links {tLink:N0} ms (names and hard links {tNames:N0} ms, checks {tLink - tNames:N0} ms), " +
                               $"tree {tBuild:N0} ms ({FileTree.LastBuildInfo}); {linkNames:N0} extra hard-link names.");
#if TESTS
                long ticksRead = 0, ticksParse = 0;
                foreach (var w in workers) { ticksRead += w.TRead; ticksParse += w.TParse; }
                tree.Notes.Add($"The reader time across {workerCount} {(workerCount == 1 ? "thread" : "threads")}: " +
                               $"{ticksRead * 1000 / System.Diagnostics.Stopwatch.Frequency:N0} ms issuing and waiting for reads, " +
                               $"{ticksParse * 1000 / System.Diagnostics.Stopwatch.Frequency:N0} ms taking the records apart (of {workerCount * tRead:N0} ms).");
#endif
                tree.Elapsed = sw.Elapsed;
                Describe(tree, vol.Root, workerCount);
                tree.Notes.Add($"MFT: {_records:N0} records ({Format.Bytes((long)_records * _recSize)}), {inUse:N0} names in use, " +
                               $"{_mftExtents.Count} fragment(s), {Format.Bytes(Interlocked.Read(ref _p.BytesRead))} read.");
                if (damaged > 0) tree.Notes.Add($"{damaged:N0} damaged MFT records were skipped (run chkdsk if this persists).");
                if (_readErrors > 0) tree.Notes.Add($"{_readErrors} MFT read errors.");
                if (state != null)
                {
                    state.SaveWithTree = vol.SeekPenalty == true && readBytes >= (256L << 20) && damaged == 0;
                    KeepState(tree, state, journalAt, history, linkNames, tState);
                }
                _p.Phase = "Done";
                return tree;
            }
            finally
            {
                _seq?.Dispose(); _seq = null;
                _parentSeq?.Dispose(); _parentSeq = null;
                _b?.Dispose(); _b = null;
            }
        }

        /// <summary>Drops records that are not part of the namespace and parent references that point at an earlier
        /// use of a record; returns the number of names in use.</summary>
        int CheckNamesAndParents(string rootName, MftState state = null)
        {
            int inUse = 0;
            var flagsBuf = _b.Flags;
            var parentBuf = _b.Parent;
            var nameLenBuf = _b.NameLen;
            var seqBuf = _seq;
            var parentSeqBuf = _parentSeq;
            int records = _records;
            List<(int Record, int Parent)> checkDiffs = state != null ? new List<(int, int)>() : null;
            object diffLock = state != null ? new object() : null;
            bool trackDiffs = state != null;
            // Records without any name are not part of the namespace, and parent references must point at the
            // current incarnation of a directory record. A record changes only its own entry here and reads only
            // sequence numbers, which nothing changes: one pass, on all cores.
            System.Threading.Tasks.Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, records, 1 << 16),
                () => (Named: 0, Diffs: (List<(int, int)>)null),
                (range, loop, local) =>
                {
                    NodeFlags* flags = flagsBuf.Ptr;
                    int* parent = parentBuf.Ptr;
                    ushort* nameLen = nameLenBuf.Ptr, seq = seqBuf.Ptr, parentSeq = parentSeqBuf.Ptr;
                    int named = local.Named;
                    var diffs = local.Diffs;
                    for (int r = range.Item1; r < range.Item2; r++)
                    {
                        if ((flags[r] & NodeFlags.Exists) == 0) continue;
                        if (r == RootRecord) { named++; continue; }
                        if (nameLen[r] == 0) { flags[r] &= ~NodeFlags.Exists; continue; }
                        named++;
                        int p = parent[r];
                        if (p < 0 || p >= records)
                        {
                            if (p != -1) { parent[r] = -1; if (trackDiffs) (diffs ??= new List<(int, int)>()).Add((r, p)); }
                            continue;
                        }
                        ushort ps = parentSeq[r];
                        if (ps != 0 && seq[p] != ps)
                        {
                            parent[r] = -1;
                            if (trackDiffs) (diffs ??= new List<(int, int)>()).Add((r, p));
                        }
                    }
                    return (named, diffs);
                },
                local =>
                {
                    Interlocked.Add(ref inUse, local.Named);
                    if (local.Diffs != null)
                        lock (diffLock) checkDiffs.AddRange(local.Diffs);
                });
            if ((flagsBuf[RootRecord] & NodeFlags.Exists) == 0) throw new ScanException("The NTFS root directory record is missing.");
            flagsBuf[RootRecord] |= NodeFlags.Directory | NodeFlags.Exists;
            flagsBuf[RootRecord] &= ~(NodeFlags.Metadata | NodeFlags.Hidden | NodeFlags.System);
            int rootOldParent = parentBuf[RootRecord];
            if (rootOldParent != -1)
            {
                parentBuf[RootRecord] = -1;
                checkDiffs?.Add((RootRecord, rootOldParent));
            }
            if (state != null) RecordParentDiffs(state, checkDiffs, parentBuf);
            _b.SetName(RootRecord, rootName);
            _seq?.Dispose(); _seq = null;
            _parentSeq?.Dispose(); _parentSeq = null;
            return inUse;
        }

        /// <summary>
        /// Records the small set of MFT records whose captured parent differs from the final tree's Parent array
        /// (WinSxS-exchanged hard links, RootRecord, and invalidated parent refs), avoiding keeping a full int[Records] copy.
        /// </summary>
        static void RecordParentDiffs(MftState state, List<(int Record, int Parent)> checkDiffs, NativeGrowBuffer<int> finalParent)
        {
            var exchanged = state.Exchanged;
            int cLen = checkDiffs.Count, eLen = exchanged?.Length ?? 0;
            if (cLen == 0 && eLen == 0)
            {
                state.ParentDiffRec = NativeArray<int>.Empty;
                state.ParentDiffVal = NativeArray<int>.Empty;
                return;
            }
            if (cLen > 1) checkDiffs.Sort((a, b) => a.Record.CompareTo(b.Record));
            // ResolveLinks appends Exchanged in strictly ascending Record order; two-pointer merge avoids hashing or resorting it.
            int cap = cLen + eLen;
            var recs = new int[cap];
            var vals = new int[cap];
            int ci = 0, ei = 0, k = 0;
            int* fp = finalParent.Ptr;
            while (ci < cLen || ei < eLen)
            {
                int rec, val;
                if (ei >= eLen)
                {
                    rec = checkDiffs[ci].Record;
                    val = checkDiffs[ci++].Parent;
                }
                else if (ci >= cLen)
                {
                    var x = exchanged[ei++];
                    rec = x.Record;
                    val = (int)(x.ParentRef & RefMask);
                }
                else
                {
                    int cr = checkDiffs[ci].Record, er = exchanged[ei].Record;
                    if (er <= cr)
                    {
                        var x = exchanged[ei++];
                        rec = er;
                        val = (int)(x.ParentRef & RefMask);
                        // Exchanged records hold the original pre-ResolveLinks parent and take precedence over a later reset.
                        if (er == cr) ci++;
                    }
                    else
                    {
                        rec = cr;
                        val = checkDiffs[ci++].Parent;
                    }
                }
                if (fp[rec] == val) continue;
                recs[k] = rec;
                vals[k++] = val;
            }
            if (k == 0)
            {
                state.ParentDiffRec = NativeArray<int>.Empty;
                state.ParentDiffVal = NativeArray<int>.Empty;
                return;
            }
            var rBuf = NativeArray<int>.Allocate(k, preferFileBacked: false);
            var vBuf = NativeArray<int>.Allocate(k, preferFileBacked: false);
            rBuf.CopyFrom(recs, 0, 0, k);
            vBuf.CopyFrom(vals, 0, 0, k);
            state.ParentDiffRec = rBuf;
            state.ParentDiffVal = vBuf;
        }

        FileTree BuildTree(string rootName, SizeMetric metric, int recentDays)
        {
            _p.Phase = "Building tree";
            var b = _b;
            _b = null;
            var tree = FileTree.Build(b, RootRecord, rootName, metric, recentDays);
            if (ExtendRecord < tree.Count && (tree.Flags[ExtendRecord] & NodeFlags.Exists) != 0)
                foreach (int d in tree.Descendants(ExtendRecord, includeSelf: true)) tree.Flags[d] |= NodeFlags.Metadata;
            return tree;
        }

        void Describe(FileTree tree, string rootName, int workerCount)
        {
            tree.ScanMethod = "NTFS MFT";
            tree.ScanThreads = workerCount;
            tree.FileSystem = "NTFS";
            tree.VolumeRoot = rootName;
            tree.VolumeTotalBytes = _vd.TotalClusters * _clusterSize;
            tree.VolumeFreeBytes = _vd.FreeClusters * _clusterSize;
        }

#if TESTS   // the developer copy only: tests and screenshots use it
        // Benchmark the usual disk plan even when Windows already holds the records in memory.
        internal static bool RawMftBenchmark;

        /// <summary>Tests: the made-up index (<see cref="_image"/>) is read from this file instead, the way a drive is read
        /// (unbuffered, in large pieces by several readers).</summary>
        string _imageFile;

        /// <summary>Tests: a full scan of a made-up index that was written to a file, read from the file.</summary>
        internal static FileTree ScanImageFile(MftImage img, string file, VolumeInfo volume, bool keepState = true,
            ScanProgress progress = null, CancellationToken cancel = default)
        {
            var s = new NtfsMftScanner("image", progress ?? new ScanProgress(), cancel);
            s.PrepareImage(img);
            s._imageFile = file;
            return s.Run(new VolumeInfo { Root = img.Root, SeekPenalty = volume.SeekPenalty, BusType = volume.BusType }, SizeMetric.OnDisk, 30, keepState);
        }

        SafeFileHandle OpenImageFile(uint flags)
        {
            var h = Native.CreateFileW(_imageFile, Native.GENERIC_READ, Native.FILE_SHARE_READ, IntPtr.Zero, Native.OPEN_EXISTING,
                flags, IntPtr.Zero);
            if (h.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                h.Dispose();
                throw new ScanException("Could not open " + _imageFile + " (error " + err + ").");
            }
            return h;
        }

        /// <summary>Self-test helper: reads the whole in-use MFT with the given parallelism, without parsing it.</summary>
        public static string BenchmarkRead(VolumeInfo vol, int readers, int chunkMB, bool buffered, bool direct = false)
        {
            int oldChunk = ChunkMBOverride;
            bool oldBuffered = BufferedOverride;
            int oldRoute = RouteOverride;
            ChunkMBOverride = chunkMB;
            BufferedOverride = buffered;
            RouteOverride = direct ? 0 : 1;
            try
            {
                var s = new NtfsMftScanner(@"\\.\" + vol.Letter + ":", new ScanProgress(), CancellationToken.None);
                NTFS_VOLUME_DATA_BUFFER vd;
                using (var h = s.OpenVolume())
                {
                    if (!Native.DeviceIoControl(h, Native.FSCTL_GET_NTFS_VOLUME_DATA, null, 0, &vd, (uint)sizeof(NTFS_VOLUME_DATA_BUFFER), out _, IntPtr.Zero))
                        return "FSCTL_GET_NTFS_VOLUME_DATA failed";
                    s._recSize = (int)vd.BytesPerFileRecordSegment;
                    s._clusterSize = vd.BytesPerCluster;
                    s._records = (int)(vd.MftValidDataLength / s._recSize);
                    s.ReadMftLayout(h, vd);
                    s.ChooseRoute(h, vd.MftStartLcn * s._clusterSize);
                }
                if (direct && !s._direct) return $"{readers,2} readers x {chunkMB} MB (straight from the disk): not available on this drive (encrypted, spanned, or the disk could not be opened)";
                s.PlanChunks(vol.SeekPenalty);
                int bufBytes = s.MaxChunkBytes() + (int)s._clusterSize;
                long bytes = 0;
                int errors = 0;
                var sw = Stopwatch.StartNew();
                var threads = new Thread[readers];
                for (int i = 0; i < readers; i++)
                {
                    threads[i] = new Thread(() =>
                    {
                        using (var h = s.OpenData())
                        {
                            IntPtr mem = AlignedAlloc(bufBytes);
                            try
                            {
                                while (true)
                                {
                                    int ci = Interlocked.Increment(ref s._nextChunk);
                                    if (ci >= s._chunks.Length) break;
                                    var c = s._chunks[ci];
                                    if (s.ReadStream(h, s._mftExtents, c.StreamOffset, c.Bytes, (byte*)mem)) Interlocked.Add(ref bytes, c.Bytes);
                                    else Interlocked.Increment(ref errors);
                                }
                            }
                            finally { AlignedFree(mem); }
                        }
                    }) { IsBackground = true };
                    threads[i].Start();
                }
                foreach (var t in threads) t.Join();
                sw.Stop();
                return $"{readers,2} readers x {chunkMB} MB{(buffered ? " (buffered)" : "")}{(s._direct ? " (straight from the disk)" : "")}: {Format.Bytes(bytes)} in {sw.ElapsedMilliseconds:N0} ms = " +
                       $"{bytes / 1048576.0 / Math.Max(1, sw.ElapsedMilliseconds) * 1000:N0} MB/s" + (errors > 0 ? $", {errors} errors" : "");
            }
            catch (Exception ex) { return "read benchmark failed: " + ex.Message; }
            finally
            {
                ChunkMBOverride = oldChunk;
                BufferedOverride = oldBuffered;
                RouteOverride = oldRoute;
            }
        }
#endif
    }
}
