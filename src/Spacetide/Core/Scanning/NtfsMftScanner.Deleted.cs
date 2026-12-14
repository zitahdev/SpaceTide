using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Spacetide.Core.Recover;

namespace Spacetide.Core.Scanning
{
    /// <summary>
    /// Deleted files: the index records a Fast scan skips.  When a file is deleted, NTFS marks its record as not in
    /// use and frees its clusters - the record itself keeps the name, the folder it was in, sizes, dates and where
    /// the contents lay, until a new file takes the record.  This pass reads the whole index the way a Fast scan
    /// does (same route, same readers), keeps what the records not in use still say, and of the records in use only
    /// the folders (for paths).  Then it asks Windows which clusters are in use now.  Read-only throughout.
    /// </summary>
    public sealed unsafe partial class NtfsMftScanner
    {
        /// <summary>What <see cref="FindDeleted"/> found, with where the time went.  It keeps the drive open, so
        /// that the files it lists can be read from it (<see cref="Read"/>): dispose of it when done.</summary>
        public sealed class DeletedScan : IDisposable
        {
            internal NtfsMftScanner Owner;
            internal SafeFileHandle Volume;
            internal IntPtr Mem;

            /// <summary>Whole clusters of the drive, through the volume (so a BitLocker drive reads decrypted), one
            /// read at a time.  Reading is all it does.</summary>
            public bool Read(long cluster, int count, byte[] into)
            {
                lock (this) return Owner != null && Owner.ReadClusters(Volume, Mem, cluster, count, into);
            }

            sealed class Lane
            {
                public SafeFileHandle Handle;
                public IntPtr Mem;
                public bool Closed, OnDisk;
            }
            readonly List<Lane> _lanes = new List<Lane>();

            /// <summary>One more reader of the same drive, with a handle and memory of its own, so that it reads
            /// while <see cref="Read"/> and the other readers do: the search of free space keeps several reads
            /// asked for at once.  It goes the way the index was read: the disk under the volume where that was
            /// found to read the same (<see cref="Direct"/>) - the disk is known to take many reads at once, and a
            /// read it will not give is asked of the volume instead - otherwise the volume.  It is closed with the
            /// scan.  Where no further handle is to be had, this is <see cref="Read"/> itself, and reading goes one
            /// at a time as before.</summary>
            public ClusterRead AnotherReader()
            {
                var lane = new Lane();
                NtfsMftScanner owner;
                lock (this)
                {
                    owner = Owner;
                    if (owner == null) return Read;
                    if (owner._image == null)
                    {
                        try
                        {
                            lane.Handle = owner.OpenData();
                            lane.OnDisk = owner._direct;
                        }
                        catch (ScanException)
                        {
                            try { lane.Handle = owner.OpenVolume(); }
                            catch (ScanException) { return Read; }
                        }
                        lane.Mem = AlignedAlloc((int)Math.Max(DeletedFiles.MaxRead + 4096, owner._clusterSize));
                        if (lane.Mem == IntPtr.Zero)
                        {
                            lane.Handle.Dispose();
                            return Read;
                        }
                    }
                    _lanes.Add(lane);
                }
                return (cluster, count, into) =>
                {
                    lock (lane)
                        if (!lane.Closed && owner.ReadClusters(lane.Handle, lane.Mem, cluster, count, into, lane.OnDisk)) return true;
                    return lane.OnDisk && Read(cluster, count, into);
                };
            }

            internal ClusterBits BitsNow;

            /// <summary>Which clusters are in use at this moment, asked of Windows afresh (see <see cref="ClusterBits"/>).</summary>
            public long Bits(long first, byte[] bits)
            {
                lock (this) return Owner == null || BitsNow == null ? 0 : BitsNow(first, bits);
            }

            public void Dispose()
            {
                lock (this)
                {
                    AlignedFree(Mem);
                    Mem = IntPtr.Zero;
                    Volume?.Dispose();
                    Volume = null;
                    Owner = null;
                    foreach (var lane in _lanes)
                        lock (lane)     // (a read under way is waited for)
                        {
                            lane.Closed = true;
                            AlignedFree(lane.Mem);
                            lane.Handle?.Dispose();
                        }
                    _lanes.Clear();
                }
            }

            public DeletedFiles Files;
            public DeletedFiles.SampleResult Sample;
            public int Records, RecordSize, ClusterSize, Readers, ReadErrors;
            public long TotalClusters;
            public bool Direct;
            /// <summary>Records in use; never used since the index grew over them; without the mark every record
            /// starts with; with sectors that do not belong together; marked free in the record but in use in the
            /// index's own map (left alone); deleted but without a name; deleted records that were a further part
            /// of a file.</summary>
            public int InUse, NeverUsed, NoSignature, Damaged, Disagree, Nameless, Extensions;
            /// <summary>Files whose list of clusters was put together from further records; files where those are
            /// gone; files whose record says they had contents but no longer where; items of an emptied Recycle Bin
            /// given their old name and place back.</summary>
            public int FromExtensions, ListIncomplete, NoRuns, BinNames;
            public long BytesRead, QueriedBytes, PrepareMs, ReadMs, JoinMs, ClassifyMs;
            public readonly List<string> Notes = new List<string>();
        }

        sealed class Piece
        {
            public int Base;
            public ushort BaseSeq, AttrFlags;
            public bool FromStart;      // holds the start of the contents, and with it the sizes
            public long Alloc, Size, Valid;
            public List<Extent> Runs;
        }

        struct BinNote
        {
            public int Parent;
            public string Suffix, Original;
        }

        sealed class DeletedWorker
        {
            public SafeFileHandle Handle;
            public IntPtr Buffer;
            public DeletedFiles Found;
            public int InitialCapacity;
            public readonly List<Extent> Runs = new List<Extent>();
            public readonly List<Piece> Pieces = new List<Piece>();
            /// <summary>Files whose list of clusters goes on in other records: what their own record holds of it.</summary>
            public readonly Dictionary<int, List<Extent>> Partial = new Dictionary<int, List<Extent>>();
            public readonly List<BinNote> BinNotes = new List<BinNote>();
            public readonly List<int> Folders = new List<int>();
            public char[] FolderNames = new char[32768];
            public int FolderChars;
            public int InUse, NeverUsed, NoSignature, Damaged, Disagree, Nameless, Extensions, NoRuns;
        }

        // per record, for paths: filled by the readers (each record by one of them)
        byte[] _dState;
        int[] _dParent, _dNameStart;
        ushort[] _dSeq, _dParentSeq, _dNameLen;
        char[] _dNames = new char[1 << 16];
        int _dNamesLen;
        readonly object _dNamesLock = new object();

        const uint FSCTL_GET_VOLUME_BITMAP = 0x0009006F;
        const int ERROR_MORE_DATA = 234;

        /// <summary>Every deleted file and folder the index of <paramref name="vol"/> still names, sorted by what
        /// became of its clusters; the first and last cluster of up to <paramref name="sample"/> of them are read to
        /// see what is in them.  Administrator rights required.</summary>
        public static DeletedScan FindDeleted(VolumeInfo vol, CancellationToken ct, int sample = 200) =>
            FindDeleted(vol, ct, sample, null);

        internal static DeletedScan FindDeleted(VolumeInfo vol, CancellationToken ct, int sample, DeletedSearchProgress progress)
        {
            if (vol.Letter == '\0') throw new ScanException("Reading the index needs a drive letter.");
            var s = new NtfsMftScanner(@"\\.\" + vol.Letter + ":", progress?.Read ?? new ScanProgress(), ct);
            try
            {
                return s.RunDeleted(vol.SeekPenalty, null, sample, vol.Root, progress, vol.BusType == "NVMe");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (s._direct)
            {
                // as a Fast scan does: the disk route failed part-way, so everything again through the volume (this
                // search only)
                progress?.Retry();
                var again = new NtfsMftScanner(@"\\.\" + vol.Letter + ":", progress?.Read ?? new ScanProgress(), ct) { _throughVolume = true };
                var scan = again.RunDeleted(vol.SeekPenalty, null, sample, vol.Root, progress);
                scan.Notes.Add("Reading straight from the disk failed (" + ex.Message + "); the volume route was used instead.");
                return scan;
            }
        }

#if TESTS   // the developer copy only: tests use it
        /// <summary>Tests: the same on an index held in memory, with the map of clusters in use given.</summary>
        internal static DeletedScan FindDeletedInImage(MftImage img, byte[] clustersInUse, int sample = 200, DeletedSearchProgress progress = null, CancellationToken token = default,
            bool queryLive = false, int previousRecord = -1, bool stallFirstTwo = false)
        {
            var s = new NtfsMftScanner("image", progress?.Read ?? new ScanProgress(), token)
            {
                _tryRecordReads = queryLive && img.Bitmap != null && img.RecordSize == 1024,
                _previousRecordForTest = previousRecord, _stallFirstTwoForTest = stallFirstTwo
            };
            s.PrepareImage(img);
            return s.RunDeleted(null, clustersInUse, sample, img.Root, progress);
        }
#endif

        DeletedScan RunDeleted(bool? seekPenalty, byte[] imageClusters, int sample, string root, DeletedSearchProgress progress, bool nvme = false)
        {
            var sw = Stopwatch.StartNew();
            if (_image == null) Prepare();
            var scan = new DeletedScan { Records = _records, RecordSize = _recSize, ClusterSize = (int)_clusterSize, TotalClusters = _vd.TotalClusters, Direct = _direct, PrepareMs = sw.ElapsedMilliseconds };

            // Every record, also the stretches no file uses now (a Fast scan skips those): that is where deleted
            // files are.
            long chunkBytes = RoundUp(Math.Max(8L << 20, _clusterSize), _clusterSize);
            if (ChunkBytesForTests > 0) chunkBytes = RoundUp(ChunkBytesForTests, _clusterSize);
            chunkBytes = RoundUp(chunkBytes, _recSize);
            var plan = new List<Chunk>();
            long total = (long)_records * _recSize;
            Interlocked.Exchange(ref _p.BytesToRead, total);
            _p.RestartClock();
            _p.Phase = DeletedSearchProgress.IndexPhase;
            for (long ofs = 0; ofs < total; ofs += chunkBytes)
            {
                int r0 = (int)(ofs / _recSize), r1 = (int)Math.Min(_records, (ofs + chunkBytes) / _recSize);
                if (r1 > r0) plan.Add(new Chunk { StreamOffset = ofs, Bytes = (int)RoundUp((long)(r1 - r0) * _recSize, _clusterSize), FirstRecord = r0, Records = r1 - r0 });
            }
            _chunks = plan.ToArray();
            _dState = new byte[_records];
            _dParent = new int[_records];
            _dNameStart = new int[_records];
            _dSeq = new ushort[_records];
            _dParentSeq = new ushort[_records];
            _dNameLen = new ushort[_records];

            int usual = WorkerCount(seekPenalty), desired = usual;
            if (WorkersOverride == 0 && _direct && nvme && seekPenalty == false &&
                Environment.ProcessorCount >= 24 && total >= 1L << 30)
                desired = 12;
            // As in Fast scan, keep physical requests in order on a rotating disk.
            if (WorkersOverride == 0 && _direct && seekPenalty == true)
            {
                desired = 1;
                _tryRecordReads = _recSize == 1024 && _bitmap != null && total >= (256L << 20);
            }
#if TESTS
            if (_image != null && _tryRecordReads) desired = 1;
#endif
            int workerCount = Math.Min(desired, Math.Max(1, _chunks.Length));
            scan.Readers = workerCount;
            var workers = new DeletedWorker[workerCount];
            var parts = new DeletedFiles[_chunks.Length];
            var threads = new Thread[workerCount];
            int bufBytes = MaxChunkBytes() + (int)_clusterSize;
            try
            {
                for (int i = 0; i < workerCount; i++)
                {
                    var w = new DeletedWorker();
                    workers[i] = w;
                    try
                    {
                        w.Handle = OpenData();
                        w.Buffer = AlignedAlloc(bufBytes);
                        if (w.Buffer == IntPtr.Zero) throw new OutOfMemoryException("Could not allocate the MFT read buffer.");
                    }
                    catch (Exception ex) when (i >= usual && (ex is OutOfMemoryException || ex is ScanException))
                    {
                        // The usual readers are ready when an extra handle or buffer is unavailable.
                        w.Handle?.Dispose();
                        Array.Resize(ref workers, i);
                        scan.Readers = workerCount = i;
                    }
                }
                for (int i = 0; i < workerCount; i++)
                {
                    var w = workers[i];
                    try
                    {
                        var thread = new Thread(() => DeletedLoop(w, parts, progress)) { IsBackground = true, Name = "mft-deleted-" + i };
                        thread.Start();
                        threads[i] = thread;
                    }
                    catch (OutOfMemoryException) when (i >= usual) { scan.Readers = i; break; }
                }
            }
            finally
            {
                // A later start may fail after earlier readers have begun using their buffers.
                foreach (var t in threads) t?.Join();
                foreach (var w in workers)
                {
                    if (w == null) continue;
                    w.Handle?.Dispose();
                    AlignedFree(w.Buffer);
                }
            }
            _ct.ThrowIfCancellationRequested();
            if (_error != null) throw new ScanException(_error);
            if (_direct && _readErrors > 0) throw new ScanException(_readErrors + " blocks could not be read from " + _diskPath);
            scan.QueriedBytes = _queriedBytes;
            scan.ReadErrors = _readErrors;
            scan.BytesRead = Interlocked.Read(ref _p.BytesRead);
            if (_readErrors > 0 && scan.BytesRead == 0) throw new ScanException("No part of the MFT could be read.");
            scan.ReadMs = sw.ElapsedMilliseconds - scan.PrepareMs;

            _p.Phase = "Matching folders";
            var join = Stopwatch.StartNew();
            foreach (var w in workers)
            {
                scan.InUse += w.InUse; scan.NeverUsed += w.NeverUsed; scan.NoSignature += w.NoSignature; scan.Damaged += w.Damaged;
                scan.Disagree += w.Disagree; scan.Nameless += w.Nameless; scan.Extensions += w.Extensions; scan.NoRuns += w.NoRuns;
            }
            var d = DeletedFiles.MergeChunks(parts);
            d.Root = root.TrimEnd('\\');
            d.RecState = _dState; d.RecParent = _dParent; d.RecSeq = _dSeq; d.RecParentSeq = _dParentSeq;
            d.RecNameStart = _dNameStart; d.RecNameLen = _dNameLen; d.RecNames = _dNames;
            JoinPieces(workers, d, scan);
            NameBinItems(workers, d, scan);
            scan.Files = d;
            scan.JoinMs = join.ElapsedMilliseconds;

            // Which clusters are in use now is asked of Windows, not read from the drive: what the drive holds of
            // that map can be minutes behind.  The sample is read through the volume, so a BitLocker drive reads
            // decrypted.
            scan.Owner = this;
            if (_image == null)
            {
                scan.Volume = OpenVolume();
                scan.Mem = AlignedAlloc((int)Math.Max(DeletedFiles.MaxRead + 4096, _clusterSize));
            }
            try
            {
                if (_image == null && scan.Mem == IntPtr.Zero) throw new OutOfMemoryException();
                ClusterBits bits;
                if (_image != null) bits = (first, into) => ImageBits(imageClusters, first, into);
                else bits = (first, into) => VolumeBits(scan.Volume, scan.Mem, first, into);
                scan.BitsNow = bits;
                var t = Stopwatch.StartNew();
                _p.Phase = "Checking space";
                d.Classify(bits, _ct, progress);
                scan.ClassifyMs = t.ElapsedMilliseconds;
                if (sample > 0) scan.Sample = d.Sample(sample, (int)_clusterSize, scan.Read);
            }
            catch
            {
                scan.Dispose();
                throw;
            }
            return scan;
        }

        void DeletedLoop(DeletedWorker w, DeletedFiles[] parts, DeletedSearchProgress progress)
        {
            SafeFileHandle[] queries = null;
            int misses = 0;
            try
            {
                while (!_ct.IsCancellationRequested && _error == null)
                {
                    WorkPause.Point(_ct);
                    if (_ct.IsCancellationRequested) break;
                    int ci = Interlocked.Increment(ref _nextChunk);
                    if (ci >= _chunks.Length) break;
                    var c = _chunks[ci];
                    w.Found = null;
                    // The map bounds how many files this read could find. Limit speculative space for records
                    // that were never used or have lost their names; an entirely empty read allocates no list.
                    int free = _bitmap == null ? -1 :
                        c.Records - (int)DeletedFiles.CountSet(_bitmap, c.FirstRecord, c.FirstRecord + c.Records);
                    w.InitialCapacity = free < 0 ? 256 : Math.Min(1024, free);
                    // NTFS can only supply occupied records. A single free slot means this entire
                    // chunk must use the disk path. A mismatched or slow query also retries it in full.
                    bool supplied = false;
                    if (_tryRecordReads && free == 0)
                    {
                        queries ??= OpenRecordReaders();
                        supplied = queries != null && TryQueryChunk(queries, c, (byte*)w.Buffer);
                        if (supplied) { _queriedBytes += (long)c.Records * _recSize; misses = 0; }
                        else if (++misses == 2) _tryRecordReads = false;
                    }
                    int read = ReadDeletedRange(w, c.StreamOffset, c.Bytes, c.FirstRecord, c.Records, supplied);
                    if (read < c.Bytes) Interlocked.Increment(ref _readErrors);
                    parts[ci] = w.Found;
                    FlushFolderNames(w);
                    Interlocked.Add(ref _p.BytesRead, read);
                    progress?.Found(w.Found, 0);
#if TESTS
                    progress?.IndexBlockForTest?.Invoke();
#endif
                }
            }
            catch (Exception ex)
            {
                _error = "MFT parsing failed: " + ex.Message;
            }
            finally
            {
                if (queries != null) foreach (var h in queries) h?.Dispose();
            }
        }

        // Keep both sides of a bad sector. A failed direct disk read gets the usual retry through the volume.
        int ReadDeletedRange(DeletedWorker w, long offset, int bytes, int first, int records, bool supplied = false)
        {
            byte* buf = (byte*)w.Buffer;
            if (supplied || ReadStream(w.Handle, _mftExtents, offset, bytes, buf))
            {
                for (int i = 0; i < records; i++) ParseForDeleted(w, buf + (long)i * _recSize, first + i, supplied);
                return bytes;
            }
            int unit = Math.Max(_recSize, (int)_vd.BytesPerSector);
            if (_direct || bytes <= unit || _ct.IsCancellationRequested) return 0;
            int left = bytes / unit / 2 * unit;
            if (left == 0) return 0;
            int n = Math.Min(records, left / _recSize);
            return ReadDeletedRange(w, offset, left, first, n) +
                   ReadDeletedRange(w, offset + left, bytes - left, first + n, records - n);
        }

        // ------------------------------------------------------------------ one record

        void ParseForDeleted(DeletedWorker w, byte* rec, int r, bool supplied)
        {
            if (*(uint*)rec != FILE_SIGNATURE) { w.NoSignature++; return; }
            ushort hdrFlags = *(ushort*)(rec + 0x16);
            bool inUse = (hdrFlags & 1) != 0;
            if (!supplied && !ApplyFixups(rec))
            {
                if (!inUse) w.Damaged++;
                return;
            }
            _dSeq[r] = *(ushort*)(rec + 0x10);
            ulong baseRef = *(ulong*)(rec + 0x20);
            bool isDir = (hdrFlags & 2) != 0, isExt = baseRef != 0;
            if (inUse)
            {
                w.InUse++;
                if (!isDir || isExt)
                {
                    _dState[r] = DeletedFiles.RecLive;
                    return;
                }
            }
            // Both must say "free" - the record and the index's own map of records.  Where they disagree the record
            // is in the middle of being made or removed, and is left alone rather than taken for a deleted file.
            else if (_bitmap != null && InUse(r)) { w.Disagree++; return; }

            uint used = Math.Min(*(uint*)(rec + 0x18), (uint)_recSize);
            byte* nameV = null, dosV = null, resV = null;
            uint resLen = 0;
            long created = 0, modified = 0, size = 0, alloc = 0, valid = -1;
            ushort aflags = 0;
            bool hasList = false, hasData = false, resident = false, any = false;
            List<Extent> runs = null;
            uint ao = *(ushort*)(rec + 0x14);
            while (ao + 16 <= used)
            {
                byte* a = rec + ao;
                uint type = *(uint*)a;
                if (type == AT_END) break;
                uint len = *(uint*)(a + 4);
                if (len < 16 || len > used - ao) break;
                any = true;
                byte nonRes = a[8], attrNameLen = a[9];
                if (nonRes == 0 && len < 24) break;
                if (type == AT_FILE_NAME)
                {
                    if (nonRes == 0)
                    {
                        uint vl = *(uint*)(a + 0x10);
                        ushort vo = *(ushort*)(a + 0x14);
                        // (a deleted record may hold anything: the sums are done in 64 bits, so that a huge length cannot wrap round)
                        if (vl >= 0x42 && (long)vo + vl <= len)
                        {
                            byte* v = a + vo;
                            int fnLen = v[0x40];
                            if (fnLen > 0 && 0x42 + fnLen * 2 <= vl)
                            {
                                if (v[0x41] == 2) { if (dosV == null) dosV = v; }
                                else if (nameV == null)
                                {
                                    nameV = v;
                                    if (inUse) break;  // only this folder's preferred name is needed
                                }
                            }
                        }
                    }
                }
                else if (inUse) { }     // of a record in use only the name matters (a folder's, for paths)
                else if (type == AT_STANDARD_INFORMATION)
                {
                    if (nonRes == 0)
                    {
                        uint vl = *(uint*)(a + 0x10);
                        ushort vo = *(ushort*)(a + 0x14);
                        if (vl >= 0x24 && (long)vo + vl <= len)
                        {
                            created = *(long*)(a + vo);
                            modified = *(long*)(a + vo + 0x08);
                        }
                    }
                }
                else if (type == AT_ATTRIBUTE_LIST) hasList = true;
                else if (type == AT_DATA && attrNameLen == 0)
                {
                    if (nonRes == 0)
                    {
                        uint vl = *(uint*)(a + 0x10);
                        ushort vo = *(ushort*)(a + 0x14);
                        if ((long)vo + vl <= len)
                        {
                            resident = hasData = true;
                            size = vl;
                            resV = a + vo;
                            resLen = vl;
                        }
                    }
                    else if (len >= 0x40)
                    {
                        long startVcn = *(long*)(a + 0x10);
                        if (startVcn == 0)
                        {
                            alloc = *(long*)(a + 0x28);
                            size = *(long*)(a + 0x30);
                            valid = *(long*)(a + 0x38);     // how far it was ever written
                            aflags = *(ushort*)(a + 0x0C);
                            hasData = true;
                        }
                        if (runs == null) { runs = w.Runs; runs.Clear(); }
                        DecodeRuns(a, startVcn, runs);
                    }
                }
                ao += len;
            }

            byte* chosen = nameV != null ? nameV : dosV;
            if (inUse)
            {
                if (chosen != null) NoteFolder(w, r, chosen, DeletedFiles.RecLiveFolder);
                else _dState[r] = DeletedFiles.RecLive;
                return;
            }
            _dState[r] = DeletedFiles.RecDeleted;
            if (isExt)
            {
                // a further part of a deleted file: what it holds of the file's list of clusters
                w.Extensions++;
                if (runs != null)
                    w.Pieces.Add(new Piece { Base = (int)(baseRef & RefMask), BaseSeq = (ushort)(baseRef >> 48), AttrFlags = aflags, FromStart = hasData && !resident, Alloc = alloc, Size = size, Valid = valid, Runs = new List<Extent>(runs) });
                return;
            }
            if (chosen == null)
            {
                if (any) w.Nameless++; else w.NeverUsed++;
                return;
            }

            int nameLen = chosen[0x40];
            ulong pref = *(ulong*)chosen;
            int parent = (int)(pref & RefMask);
            ushort parentSeq = (ushort)(pref >> 48);
            long nameSize = *(long*)(chosen + 0x30);    // the size the folder's listing had for it (often out of date)
            byte flags = AttrBits(aflags), data;
            bool pending = false;
            if (isDir)
            {
                NoteFolder(w, r, chosen, DeletedFiles.RecDeletedFolder);
                flags = DeletedFiles.IsFolder;
                data = DeletedFiles.NoData;
                size = alloc = 0;
            }
            else if (resident) data = size > 0 ? DeletedFiles.Resident : DeletedFiles.NoData;
            else if (hasData && Complete(runs, alloc)) data = DeletedFiles.Clusters;
            else if (hasList)
            {
                // the list of clusters starts or goes on in further records: put together after the pass
                data = DeletedFiles.Lost;
                pending = true;
            }
            else if (hasData && size == 0 && nameSize == 0 && alloc == 0) data = DeletedFiles.NoData;
            else
            {
                // it had contents, but the record no longer says where
                data = DeletedFiles.Lost;
                if (size == 0) size = nameSize;
                w.NoRuns++;
            }

            var f = w.Found ??= new DeletedFiles(w.InitialCapacity, beforeMerge: true);
            int i = f.Add(r, parent, parentSeq, f.StoreName((char*)(chosen + 0x42), nameLen), nameLen, size, alloc, modified, created, *(long*)(rec + 0x08), flags, data);
            if (data == DeletedFiles.Clusters) SetRuns(f, i, runs);
            if (pending) w.Partial[r] = runs == null ? null : new List<Extent>(runs);
            if ((data == DeletedFiles.Clusters || pending) && valid >= 0 && valid < size) f.Written[i] = valid;
            if (data == DeletedFiles.Resident) f.InlineStart[i] = f.StoreInline(resV, (int)resLen);

            // The Recycle Bin's note about one of its items ("$I" and six characters): small enough to sit inside the
            // record, it still says where the item came from after the bin was emptied.
            char* name = (char*)(chosen + 0x42);
            if (resident && resV != null && nameLen >= 8 && name[0] == '$' && name[1] == 'I' && resLen >= 28 && resLen <= 2048)
            {
                var copy = new byte[resLen];
                Marshal.Copy((IntPtr)resV, copy, 0, (int)resLen);
                if (RecycleBinList.Parse(copy, copy.Length, out string original, out _, out _))
                    w.BinNotes.Add(new BinNote { Parent = parent, Suffix = new string(name, 2, nameLen - 2), Original = original });
            }
        }

        static byte AttrBits(ushort attrFlags)
        {
            byte f = 0;
            if ((attrFlags & 0x00FF) != 0) f |= DeletedFiles.Compressed;
            if ((attrFlags & 0x4000) != 0) f |= DeletedFiles.Encrypted;
            if ((attrFlags & 0x8000) != 0) f |= DeletedFiles.Sparse;
            return f;
        }

        void NoteFolder(DeletedWorker w, int r, byte* nameValue, byte state)
        {
            int len = nameValue[0x40];
            ulong pref = *(ulong*)nameValue;
            int start = w.FolderChars;
            if (start + len > w.FolderNames.Length) Array.Resize(ref w.FolderNames, Math.Max(w.FolderNames.Length * 2, start + len));
            fixed (char* dst = &w.FolderNames[start]) Buffer.MemoryCopy(nameValue + 0x42, dst, len * 2, len * 2);
            w.FolderChars += len;
            w.Folders.Add(r);
            _dParent[r] = (int)(pref & RefMask);
            _dParentSeq[r] = (ushort)(pref >> 48);
            _dNameStart[r] = start;
            _dNameLen[r] = (ushort)len;
            _dState[r] = state;
        }

        // Publish a whole read's folder names together. Each reader owns its records' offsets.
        void FlushFolderNames(DeletedWorker w)
        {
            if (w.FolderChars == 0) return;
            int start;
            lock (_dNamesLock)
            {
                start = _dNamesLen;
                _dNamesLen += w.FolderChars;
                if (_dNamesLen > _dNames.Length) Array.Resize(ref _dNames, Math.Max(_dNames.Length * 2, _dNamesLen));
                Array.Copy(w.FolderNames, 0, _dNames, start, w.FolderChars);
            }
            foreach (int r in w.Folders) _dNameStart[r] += start;
            w.Folders.Clear();
            w.FolderChars = 0;
        }

        /// <summary>Whether the runs cover the contents from their first cluster to the last one set aside, with no gap.</summary>
        bool Complete(List<Extent> runs, long alloc)
        {
            if (runs == null || runs.Count == 0 || alloc <= 0) return false;
            long vcn = 0;
            foreach (var e in runs)
            {
                if (e.Vcn != vcn) return false;
                vcn += e.Clusters;
            }
            return vcn * _clusterSize >= alloc;
        }

        static void SetRuns(DeletedFiles f, int i, List<Extent> runs)
        {
            f.BeginRuns(i);
            foreach (var e in runs)
            {
                if (e.Lcn >= 0) f.AddRun(i, e.Lcn, e.Clusters);
                else f.Flags[i] |= DeletedFiles.Sparse;     // a hole: no clusters, nothing to bring back there
            }
        }

        // ------------------------------------------------------------------ after the pass

        /// <summary>Files in many pieces keep their list of clusters in further records, deleted with them: found
        /// by the record they name as theirs, and by its use count (a record freed counts one up).</summary>
        void JoinPieces(DeletedWorker[] workers, DeletedFiles d, DeletedScan scan)
        {
            var pieces = new Dictionary<int, List<Piece>>();
            foreach (var w in workers)
                foreach (var p in w.Pieces)
                {
                    if (!pieces.TryGetValue(p.Base, out var list)) pieces[p.Base] = list = new List<Piece>();
                    list.Add(p);
                }
            foreach (var w in workers)
                foreach (var kv in w.Partial)
                {
                    int i = d.IndexOfRecord(kv.Key);
                    if (i < 0) continue;
                    var all = new List<Extent>();
                    if (kv.Value != null) all.AddRange(kv.Value);
                    ushort seq = _dSeq[kv.Key];
                    if (pieces.TryGetValue(kv.Key, out var list))
                        foreach (var p in list)
                        {
                            if (p.BaseSeq != seq && (ushort)(p.BaseSeq + 1) != seq) continue;   // an earlier file's, from another use of the record
                            all.AddRange(p.Runs);
                            if (!p.FromStart) continue;
                            d.Allocated[i] = p.Alloc;
                            d.Size[i] = p.Size;
                            d.Written[i] = p.Valid >= 0 && p.Valid < p.Size ? p.Valid : p.Size;
                            d.Flags[i] |= AttrBits(p.AttrFlags);
                        }
                    all.Sort((x, y) => x.Vcn.CompareTo(y.Vcn));
                    if (Complete(all, d.Allocated[i]))
                    {
                        d.Data[i] = DeletedFiles.Clusters;
                        SetRuns(d, i, all);
                        scan.FromExtensions++;
                    }
                    else scan.ListIncomplete++;
                }
        }

        /// <summary>An item of an emptied Recycle Bin is named "$R" and six characters; the note deleted with it
        /// ("$I" and the same six, in the same folder) says what it was called and where it came from.</summary>
        static void NameBinItems(DeletedWorker[] workers, DeletedFiles d, DeletedScan scan)
        {
            var notes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var w in workers)
                foreach (var n in w.BinNotes) notes[n.Parent + "|" + n.Suffix] = n.Original;
            if (notes.Count == 0) return;
            for (int i = 0; i < d.Count; i++)
            {
                int at = d.NameStart[i];
                if (d.NameLen[i] < 8 || d.Names[at] != '$' || d.Names[at + 1] != 'R') continue;
                if (!notes.TryGetValue(d.Parent[i] + "|" + new string(d.Names, at + 2, d.NameLen[i] - 2), out string original)) continue;
                d.OriginalByRecord[d.Record[i]] = original;
                scan.BinNames++;
            }
        }

        // ------------------------------------------------------------------ the clusters now

        static long ImageBits(byte[] clusters, long first, byte[] into)
        {
            long from = first >> 3;
            if (clusters == null || from >= clusters.Length) return 0;
            int n = (int)Math.Min(into.Length, clusters.Length - from);
            Buffer.BlockCopy(clusters, (int)from, into, 0, n);
            return n * 8L;
        }

        /// <summary>Windows' map of the clusters in use, from <paramref name="first"/> on, as much as fits.</summary>
        static long VolumeBits(SafeFileHandle volume, IntPtr mem, long first, byte[] into)
        {
            byte* o = (byte*)mem;
            // "more data" is the normal answer: the map goes on past what was asked for
            if (!Native.DeviceIoControl(volume, FSCTL_GET_VOLUME_BITMAP, &first, 8, o, (uint)(into.Length + 16), out uint got, IntPtr.Zero) &&
                Marshal.GetLastWin32Error() != ERROR_MORE_DATA) return 0;
            if (got <= 16 || *(long*)o != first) return 0;
            int bytes = (int)Math.Min(got - 16, (uint)into.Length);
            Marshal.Copy((IntPtr)(o + 16), into, 0, bytes);
            return Math.Min(*(long*)(o + 8), bytes * 8L);
        }

        /// <param name="onDisk">The handle is the disk's, not the volume's: the volume's place on it is added.</param>
        bool ReadClusters(SafeFileHandle volume, IntPtr mem, long cluster, int count, byte[] into, bool onDisk = false)
        {
            long ofs = cluster * _clusterSize, bytes = count * _clusterSize;
            if (cluster < 0 || count <= 0 || bytes > into.Length) return false;
            if (_image != null)
            {
                if (ofs + bytes > _image.Length) return false;
                Buffer.BlockCopy(_image, (int)ofs, into, 0, (int)bytes);
                return true;
            }
            if (bytes > Math.Max(DeletedFiles.MaxRead, _clusterSize) || !ReadAt(volume, (onDisk ? _dataBase : 0) + ofs, (byte*)mem, (int)bytes)) return false;
            Marshal.Copy(mem, into, 0, (int)bytes);
            return true;
        }
    }
}
