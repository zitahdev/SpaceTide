using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Spacetide.Core
{
    [Flags]
    public enum NodeFlags : uint
    {
        None = 0,
        Exists = 1u << 0,
        Directory = 1u << 1,
        Hidden = 1u << 2,
        System = 1u << 3,
        ReadOnly = 1u << 4,
        Compressed = 1u << 5,     // NTFS or WOF (CompactOS / compact /exe) compression
        Sparse = 1u << 6,
        Reparse = 1u << 7,        // has a reparse point (cloud file, WOF, dedup, link...)
        Offline = 1u << 8,        // cloud placeholder: data not stored locally
        Encrypted = 1u << 9,
        HardLink = 1u << 10,      // file has more than one name; counted once, here
        LinkDuplicate = 1u << 11, // secondary name of a hard-linked file (size counted at the primary name)
        Metadata = 1u << 12,      // NTFS internal metadata file ($MFT, $LogFile, ...)
        Denied = 1u << 13,        // directory could not be listed (access denied)
        Virtual = 1u << 14,       // synthetic node that does not exist on disk
        Deleted = 1u << 15,       // removed by the user during this session
        Junction = 1u << 16,      // junction / symlink / mount point: never followed
    }

    public enum SizeMetric { OnDisk = 0, Logical = 1 }

    /// <summary>
    /// The scanned file system as an immutable-shaped struct-of-arrays tree packed into one unmanaged
    /// <see cref="NativeArena"/>. Children are stored in CSR form (ChildStart/ChildCount into ChildList) and kept
    /// sorted by the active size metric, largest first. Directory Size/Alloc/Files/Dirs/Recent are subtree totals;
    /// directory Modified is the newest time in the subtree.
    /// </summary>
    public sealed unsafe partial class FileTree
    {
        public int Count;
        public int Root;
        public NativeArray<int> Parent;
        public CompactLongs Size;
        public CompactLongs Alloc;
        public NativeArray<long> Modified;
        public RecentView Recent;
        public NativeArray<int> NameStart;
        public CompactLengths NameLen;
        public CompactFlags Flags;
        public DirIntMap Files;
        public DirIntMap Dirs;
        public DirIntMap ChildStart;
        public DirIntMap ChildCount;
        public NativeArray<int> ChildList;
        public int ChildListLength;
        /// <summary>
        /// The names, one byte a letter: nearly every name has only letters of U+0000 to U+00FF (Latin-1), and those
        /// take half the room of .NET's two bytes. A name with any other letter is kept whole in
        /// <see cref="WideNames"/>, and its NameStart is the complement of its start there - below zero, so code that
        /// forgets the second pool fails at once instead of reading the wrong letters.
        /// </summary>
        public NativeArray<byte> Names;
        public NativeArray<char> WideNames = NoWideNames;
        internal static readonly NativeArray<char> NoWideNames = NativeArray<char>.Empty;
        internal NativeArena _arena;
        internal int DirCount;
        internal DirIndex _dirIndex;   // 0.25 B/entry rank bitvector mapping node IDs to dense 0..DirCount-1 directory slots
        internal NativeArray<int> _dirFiles;
        internal NativeArray<int> _dirDirs;
        internal NativeArray<int> _dirChildStart;
        internal NativeArray<int> _dirChildCount;
        internal CompactLongs _dirRecent;
        NativeArray<int> _dirOrder;    // reachable directories in BFS order (parents before children)
        int _dirOrderCount;
        bool _hasDeleted;              // true once Remove / RemoveMany removes a node from this tree

        public string RootPath = "";      // e.g. "C:\" or "C:\Users\me"
        public string RequestedPath = ""; // the folder the user asked for (MFT scans always cover the whole volume)
        public string VolumeRoot = "";    // e.g. "C:\"
        public string FileSystem = "";
        public string ScanMethod = "";
        public TimeSpan Elapsed;
        public DateTime ScannedAt = DateTime.Now;
        public long VolumeTotalBytes, VolumeFreeBytes;
        public int ReachableCount, OrphanCount, DeniedCount, HardLinkCount, ScanThreads;
        public long HardLinkDuplicateBytes; // logical bytes of secondary hard-link names that were not counted again
        public bool FromCache;              // reopened from the saved last scan (may be out of date)
        public bool SavedInOlderFormat;     // opened from a file saved before names were one byte a letter: to save again
        public bool FastScanFailed;         // Fast scan was tried for this scan and could not read the drive; a standard scan was made instead
        public CompactFileIds FileId;       // NTFS file ids of every entry (null when the scanner had none)
        public ulong JournalId;             // change-journal identity and position taken just before the scan started;
        public long JournalUsn;             //   0 = none, so the scan cannot be refreshed incrementally
        public DateTime FullScanAt = DateTime.Now; // when everything was last listed from scratch
        public int RefreshCount;            // incremental refreshes applied since then
        public string RefreshNote = "";     // what the last refresh did (for logs and tests)
        public int RefreshFolders;          // folders flagged by the journal or by checks of watched files
        public TimeSpan? LastRefreshElapsed; // the latest live check, including one that returned this same tree
        /// <summary>File id -> folder id of files that were being written (changed, not yet closed) when the scan was
        /// made. Windows records nothing more about them until they are closed, so a refresh lists their folders.</summary>
        public Dictionary<long, long> OpenFiles = new Dictionary<long, long>();
        /// <summary>Whole-drive scans: used space of the drive minus the scan total at the last full scan
        /// (long.MinValue = not a whole-drive scan). A refresh must leave this gap about the same.</summary>
        public long GapAtFullScan = long.MinValue;
        /// <summary>Fast scans: what a refresh needs to read only the changed index records (null: scan in full).</summary>
        public Scanning.MftState Mft;
        /// <summary>Entries the app itself removed or changed since the scan; a Fast refresh reads them again.</summary>
        public List<int> Touched;
        /// <summary>
        /// A scan of several drives and folders at once (<see cref="ScanSet"/>): the folders in it, which are the entries
        /// right below an invisible top entry, each named by its whole path ("C:\", "D:\Projects"). Null for a scan of
        /// one drive or folder.
        /// </summary>
        public string[] Parts;
        /// <summary>Folders of the set that could not be scanned (gone, or on a drive that is not connected). Such a
        /// scan stays out of the set's growth history: it would look as if those folders had been emptied.</summary>
        public string[] MissingParts = new string[0];
        /// <summary>Folders of a set: the used space of each one's drive when it was scanned (not saved with the scan).</summary>
        public Dictionary<string, long> PartUsedBytes;
        internal Dictionary<int, (long Total, long Free)> DriveSpace;
        internal (string Drive, TimeSpan Elapsed)[] DriveTimes;
        internal Scanning.LiveScan LiveSession;

        internal (long Total, long Free) Capacity(int node)
        {
            if (IsSet) return DriveSpace != null && DriveSpace.TryGetValue(node, out var space) ? space : default;
            return node == Root && string.Equals(VolumeRoot, RootPath, StringComparison.OrdinalIgnoreCase)
                ? (VolumeTotalBytes, VolumeFreeBytes) : default;
        }
        // A live set can refresh its spinning NTFS drives. The saved scan contains only the combined tree.
        internal Dictionary<string, FileTree> RefreshDrives;
        internal int RefreshDrivesVersion;
        public bool IsSet => Parts != null;
        /// <summary>What the scan is of, as a scan target: what to scan to do it again, and what its growth history and
        /// saved copy are kept under. A set is its folders joined with '|'; anything else its root folder.</summary>
        public string Target => IsSet ? RequestedPath : RootPath;
        public readonly List<string> Notes = new List<string>();
        public SizeMetric Metric { get; private set; }
        public int RecentDays { get; private set; } = 30;
        public long RecentCutoff { get; private set; }
        /// <summary>Incremented on every mutation so views can refresh.</summary>
        public int Version;

        /// <summary>Diagnostics: where the time of the last <see cref="Build"/> went.</summary>
        public static string LastBuildInfo = "";

        /// <summary>
        /// Releases file-backed arena pages from this process's working set into Windows' standby cache and drops
        /// rebuildable lookup caches. Safe to call while readers hold references to the tree.
        /// </summary>
        internal void TrimWorkingSet()
        {
            _fullIndex?.TrimWorkingSet();
            _arena?.TrimWorkingSet();
            if (Parent?.Owner != _arena) Parent?.Owner?.TrimWorkingSet();
            if (Modified?.Owner != _arena) Modified?.Owner?.TrimWorkingSet();
            if (NameStart?.Owner != _arena) NameStart?.Owner?.TrimWorkingSet();
            if (Names?.Owner != _arena) Names?.Owner?.TrimWorkingSet();
            if (WideNames?.Owner != _arena) WideNames?.Owner?.TrimWorkingSet();
            var recentOwner = _dirRecent?.LoBuf?.Owner;
            if (recentOwner != null && recentOwner != _arena) recentOwner.TrimWorkingSet();
            if (_fullIndex == null) Mft?.TrimWorkingSet();
            if (_fullIndex == null && RefreshDrives != null)
                foreach (var d in RefreshDrives.Values) d?.TrimWorkingSet();
            _reachable = null;
            _reachableVersion = -1;
            lock (_folderLookups) { _folderLookups.Clear(); _lookupVersion = -1; }
        }

        internal void AttachDirMaps(DirIndex dirIndex, NativeArray<int> dirFiles, NativeArray<int> dirDirs,
            NativeArray<int> dirChildStart, NativeArray<int> dirChildCount, CompactLongs dirRecent)
        {
            _dirIndex = dirIndex;
            DirCount = dirIndex.DirCount;
            _dirFiles = dirFiles;
            _dirDirs = dirDirs;
            _dirChildStart = dirChildStart;
            _dirChildCount = dirChildCount;
            _dirRecent = dirRecent;
            Files = new DirIntMap(dirIndex, dirFiles);
            Dirs = new DirIntMap(dirIndex, dirDirs);
            ChildStart = new DirIntMap(dirIndex, dirChildStart);
            ChildCount = new DirIntMap(dirIndex, dirChildCount);
            Recent = dirRecent != null ? new RecentView(this, dirIndex, dirRecent) : null;
        }

        internal void SetPreallocatedDirOrder(NativeArray<int> dirOrder) => _dirOrder = dirOrder;

        public static FileTree Build(TreeBuilder b, int root, string rootPath, SizeMetric metric = SizeMetric.OnDisk, int recentDays = 30, bool preferFileBacked = true)
        {
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                int n = b.Count;

                // 1. Validate parents and count exact output column sizes in one pass so every column of the finished
                //    tree can be packed into one single file-backed NativeArena.
                int orphans = 0, dirCount = 0, totalChildren = 0, hasJunction = 0;
                const NodeFlags Folder = NodeFlags.Exists | NodeFlags.Directory;
                var bFlags = b.Flags;
                var bParent = b.Parent;
                if (n < 65536)
                {
                    NodeFlags* fl = bFlags.Ptr;
                    int* par = bParent.Ptr;
                    for (int i = 0; i < n; i++)
                    {
                        NodeFlags f = fl[i];
                        if ((f & NodeFlags.Directory) != 0) dirCount++;
                        if ((f & NodeFlags.Junction) != 0) hasJunction = 1;
                        if ((f & NodeFlags.Exists) == 0 || i == root) continue;
                        totalChildren++;
                        int p = par[i];
                        if (p < 0 || p >= n || p == i || (fl[p] & Folder) != Folder)
                        {
                            par[i] = -2;
                            orphans++;
                        }
                    }
                }
                else
                {
                    Parallel.ForEach(Partitioner.Create(0, n, 1 << 16), () => (Bad: 0, Dirs: 0, Kids: 0, Junc: 0), (range, state, acc) =>
                    {
                        NodeFlags* fl = bFlags.Ptr;
                        int* par = bParent.Ptr;
                        int bad = acc.Bad, dirs = acc.Dirs, kids = acc.Kids, junc = acc.Junc;
                        for (int i = range.Item1; i < range.Item2; i++)
                        {
                            NodeFlags f = fl[i];
                            if ((f & NodeFlags.Directory) != 0) dirs++;
                            if ((f & NodeFlags.Junction) != 0) junc = 1;
                            if ((f & NodeFlags.Exists) == 0 || i == root) continue;
                            kids++;
                            int p = par[i];
                            if (p < 0 || p >= n || p == i || (fl[p] & Folder) != Folder)
                            {
                                par[i] = -2;
                                bad++;
                            }
                        }
                        return (bad, dirs, kids, junc);
                    }, acc =>
                    {
                        if (acc.Bad != 0) Interlocked.Add(ref orphans, acc.Bad);
                        if (acc.Dirs != 0) Interlocked.Add(ref dirCount, acc.Dirs);
                        if (acc.Kids != 0) Interlocked.Add(ref totalChildren, acc.Kids);
                        if (acc.Junc != 0) Interlocked.Exchange(ref hasJunction, 1);
                    });
                }
                if (orphans > 0)
                {
                    int orphanNode = b.AddNode(root, "<Orphaned files>", NodeFlags.Directory | NodeFlags.Virtual);
                    n = b.Count;
                    dirCount++;
                    totalChildren++;
                    int* par = b.Parent.Ptr;
                    for (int i = 0; i < n; i++)
                        if (par[i] == -2) par[i] = orphanNode;
                }
                b.Parent[root] = -1;
                long tValidate = sw.ElapsedMilliseconds;

                // Transfer unchanged columns from private previews or mapped MFT builders.
                // Keep ordinary growable scratch allocations out of long-lived trees.
                bool move = (!preferFileBacked && n >= 100_000) ||
                    (b.Parent.Mapped && b.NameStart.Mapped && b.Modified.Mapped && b.Names.Mapped);
                int count = n, namesLength = b.NamesLength, wideLength = b.WideLength;
                int numChunks = (count + 63) >> 6;
                int juncWords = hasJunction != 0 ? ((count + 31) >> 5) : 0;
                int childCap = Math.Max(1, totalChildren);
                int dirOrderCap = Math.Max(1, dirCount);
                bool hasFileId = b.FileId != null;

                var layout = new NativeArenaLayout();
                long offFlags = layout.Reserve<ushort>(count);
                long offJunc = layout.Reserve<uint>(juncWords);
                long offDirChunks = layout.Reserve<DirIndex.Chunk>(numChunks);
                long offParent = move ? -1 : layout.Reserve<int>(count);
                long offNameStart = move ? -1 : layout.Reserve<int>(count);
                long offNameLen = layout.Reserve<byte>(count);
                long offNames = move ? -1 : layout.Reserve<byte>(namesLength);
                long offWide = move ? -1 : layout.Reserve<char>(wideLength);
                long offChildList = layout.Reserve<int>(childCap);
                long offDirChildStart = layout.Reserve<int>(dirCount);
                long offDirChildCount = layout.Reserve<int>(dirCount);
                long offDirFiles = layout.Reserve<int>(dirCount);
                long offDirDirs = layout.Reserve<int>(dirCount);
                long offDirOrder = layout.Reserve<int>(dirOrderCap);
                long offSize = layout.Reserve<uint>(count);
                long offAlloc = layout.Reserve<uint>(count);
                long offDirRecent = layout.Reserve<uint>(dirCount);
                long offMod = move ? -1 : layout.Reserve<long>(count);
                long offFileIdLo = hasFileId ? layout.Reserve<uint>(count) : -1;
                long offFileIdSeq = hasFileId ? layout.Reserve<ushort>(count) : -1;

                var arena = layout.Allocate(preferFileBacked: preferFileBacked);
                var flagsLoBuf = arena.Slice<ushort>(offFlags, count);
                var juncBuf = juncWords > 0 ? arena.Slice<uint>(offJunc, juncWords) : null;
                var dirChunksBuf = arena.Slice<DirIndex.Chunk>(offDirChunks, numChunks);
                var parent = move ? b.Parent.Detach(count) : arena.Slice<int>(offParent, count);
                var nameStart = move ? b.NameStart.Detach(count) : arena.Slice<int>(offNameStart, count);
                var nameLenLo = arena.Slice<byte>(offNameLen, count);
                var names = move ? b.Names.Detach(namesLength) : arena.Slice<byte>(offNames, namesLength);
                var wide = move ? b.WideNames.Detach(wideLength) : arena.Slice<char>(offWide, wideLength);
                var childList = arena.Slice<int>(offChildList, childCap);
                var dirChildStart = arena.Slice<int>(offDirChildStart, dirCount);
                var dirChildCount = arena.Slice<int>(offDirChildCount, dirCount);
                var dirFiles = arena.Slice<int>(offDirFiles, dirCount);
                var dirDirs = arena.Slice<int>(offDirDirs, dirCount);
                var dirOrder = arena.Slice<int>(offDirOrder, dirOrderCap);
                var sizeLo = arena.Slice<uint>(offSize, count);
                var allocLo = arena.Slice<uint>(offAlloc, count);
                var dirRecentLo = arena.Slice<uint>(offDirRecent, dirCount);
                var mod = move ? b.Modified.Detach(count) : arena.Slice<long>(offMod, count);
                var fileIdLo = hasFileId ? arena.Slice<uint>(offFileIdLo, count) : null;
                var fileIdSeq = hasFileId ? arena.Slice<ushort>(offFileIdSeq, count) : null;

                CompactFlags flags = null;
                DirIndex dirIndex = null;
                CompactLongs size = null, alloc = null;
                CompactLengths nameLen = null;
                CompactFileIds fileId = null;
                int total = 0;
                var rawFlags = b.Flags;
                var rawParent = b.Parent;
                var rawSize = b.Size;
                var rawAlloc = b.Alloc;
                var rawMod = b.Modified;
                var rawNameStart = b.NameStart;
                var rawNameLen = b.NameLen;
                var rawNames = b.Names;
                var rawWide = b.WideNames;
                var rawFileId = b.FileId;
                bool overlap = count >= 200_000 && Environment.ProcessorCount >= 8;
                void FlagsAndChildren()
                {
                    flags = CompactFlags.FromAndIndex(rawFlags.Ptr, count, flagsLoBuf, juncBuf, dirChunksBuf, out dirIndex);
                    BuildChildren(move ? parent.Ptr : rawParent.Ptr, flags.LoBuf, dirIndex, dirChildCount, dirChildStart, childList, root, count, out total);
                }
                void CompactAndCopy()
                {
                    if (move)
                    {
                        Parallel.Invoke(
                            () => size = CompactLongs.From(rawSize.Ptr, count, sizeLo, rawSize),
                            () => alloc = CompactLongs.From(rawAlloc.Ptr, count, allocLo, rawAlloc),
                            () => nameLen = CompactLengths.From(rawNameLen.Ptr, count, nameLenLo),
                            () => { if (rawFileId != null) fileId = CompactFileIds.From(rawFileId.Ptr, count, fileIdLo, fileIdSeq); });
                    }
                    else if (count < 100_000)
                    {
                        size = CompactLongs.From(rawSize.Ptr, count, sizeLo);
                        alloc = CompactLongs.From(rawAlloc.Ptr, count, allocLo);
                        nameLen = CompactLengths.From(rawNameLen.Ptr, count, nameLenLo);
                        if (rawFileId != null) fileId = CompactFileIds.From(rawFileId.Ptr, count, fileIdLo, fileIdSeq);
                        NativeArray<int>.CopyMemory(rawParent.Ptr, parent.Ptr, (long)count * sizeof(int));
                        NativeArray<long>.CopyMemory(rawMod.Ptr, mod.Ptr, (long)count * sizeof(long));
                        NativeArray<int>.CopyMemory(rawNameStart.Ptr, nameStart.Ptr, (long)count * sizeof(int));
                        if (namesLength > 0) NativeArray<byte>.CopyMemory(rawNames.Ptr, names.Ptr, namesLength);
                        if (wideLength > 0) NativeArray<char>.CopyMemory(rawWide.Ptr, wide.Ptr, (long)wideLength * sizeof(char));
                    }
                    else
                    {
                        Parallel.Invoke(
                            () => size = CompactLongs.From(rawSize.Ptr, count, sizeLo),
                            () => alloc = CompactLongs.From(rawAlloc.Ptr, count, allocLo),
                            () => nameLen = CompactLengths.From(rawNameLen.Ptr, count, nameLenLo),
                            () => { if (rawFileId != null) fileId = CompactFileIds.From(rawFileId.Ptr, count, fileIdLo, fileIdSeq); },
                            () => NativeArray<int>.CopyMemory(rawParent.Ptr, parent.Ptr, (long)count * sizeof(int)),
                            () => NativeArray<long>.CopyMemory(rawMod.Ptr, mod.Ptr, (long)count * sizeof(long)),
                            () => NativeArray<int>.CopyMemory(rawNameStart.Ptr, nameStart.Ptr, (long)count * sizeof(int)),
                            () => { if (namesLength > 0) NativeArray<byte>.CopyMemory(rawNames.Ptr, names.Ptr, namesLength); },
                            () => { if (wideLength > 0) NativeArray<char>.CopyMemory(rawWide.Ptr, wide.Ptr, (long)wideLength * sizeof(char)); });
                    }
                }
                long tTrim = tValidate;
                if (overlap)
                {
                    Parallel.Invoke(CompactAndCopy, FlagsAndChildren);
                }
                else
                {
                    CompactAndCopy();
                    tTrim = sw.ElapsedMilliseconds;
                    FlagsAndChildren();
                }

                // Release TreeBuilder's native buffers concurrently with FinishBuild (which allocates no large buffers)
                // and wait before returning so disposal stays 100% deterministic without blocking BFS on VirtualFree.
                var toDispose = b;
                b = null;
                Task disposeTask = count >= 200_000 && Environment.ProcessorCount >= 4
                    ? Task.Run(() => toDispose.Dispose())
                    : null;
                if (disposeTask == null) toDispose.Dispose();
                try
                {
                    return FinishBuild(sw, tValidate, tTrim, overlap, arena, count, root, rootPath, orphans,
                        parent, flags, size, alloc, mod, nameStart, nameLen, names, wide, fileId,
                        dirIndex, dirFiles, dirDirs, dirChildCount, dirChildStart, CompactLongs.FromRaw(dirRecentLo, null),
                        dirOrder, childList, total, metric, recentDays);
                }
                finally
                {
                    disposeTask?.Wait();
                }
            }
            finally
            {
                b?.Dispose();
            }
        }

        /// <summary>Builds a filtered view directly over already-compact arena slices without round-tripping through uncompressed buffers.</summary>
        internal static FileTree BuildCompact(NativeArena arena, int n, NativeArray<int> parent, CompactFlags flags,
            CompactLongs size, CompactLongs alloc, NativeArray<long> mod, NativeArray<int> nameStart, CompactLengths nameLen,
            NativeArray<byte> names, NativeArray<char> wide, CompactFileIds fileId,
            NativeArray<DirIndex.Chunk> dirChunks, NativeArray<int> dirFiles, NativeArray<int> dirDirs,
            NativeArray<int> dirChildCount, NativeArray<int> dirChildStart, NativeArray<uint> dirRecentLo,
            NativeArray<int> dirOrder, NativeArray<int> childList,
            int root, string rootPath, SizeMetric metric, int recentDays)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var flagsLoBuf = flags.LoBuf;
            const ushort FolderMask = (ushort)(NodeFlags.Exists | NodeFlags.Directory);
            int orphans = 0;
            if (n < 65536)
            {
                ushort* fl = flagsLoBuf.Ptr;
                int* par = parent.Ptr;
                for (int i = 0; i < n; i++)
                {
                    if ((fl[i] & (ushort)NodeFlags.Exists) == 0 || i == root) continue;
                    int p = par[i];
                    if (p < 0 || p >= n || p == i || (fl[p] & FolderMask) != FolderMask)
                    {
                        fl[i] = 0;
                        par[i] = -2;
                        orphans++;
                    }
                }
            }
            else
            {
                Parallel.ForEach(Partitioner.Create(0, n, 1 << 16), () => 0, (range, state, bad) =>
                {
                    ushort* fl = flagsLoBuf.Ptr;
                    int* par = parent.Ptr;
                    for (int i = range.Item1; i < range.Item2; i++)
                    {
                        if ((fl[i] & (ushort)NodeFlags.Exists) == 0 || i == root) continue;
                        int p = par[i];
                        if (p < 0 || p >= n || p == i || (fl[p] & FolderMask) != FolderMask)
                        {
                            fl[i] = 0;
                            par[i] = -2;
                            bad++;
                        }
                    }
                    return bad;
                }, bad => Interlocked.Add(ref orphans, bad));
            }
            parent[root] = -1;
            long tValidate = sw.ElapsedMilliseconds;

            var dirIndex = DirIndex.Build(flagsLoBuf, n, dirChunks);
            BuildChildren(parent.Ptr, flagsLoBuf, dirIndex, dirChildCount, dirChildStart, childList, root, n, out int total);
            return FinishBuild(sw, tValidate, tValidate, overlap: false, arena, n, root, rootPath, orphans,
                parent, flags, size, alloc, mod, nameStart, nameLen, names, wide, fileId,
                dirIndex, dirFiles, dirDirs, dirChildCount, dirChildStart, CompactLongs.FromRaw(dirRecentLo, null),
                dirOrder, childList, total, metric, recentDays);
        }

        static FileTree FinishBuild(System.Diagnostics.Stopwatch sw, long tValidate, long tTrim, bool overlap,
            NativeArena arena, int n, int root, string rootPath, int orphans,
            NativeArray<int> parent, CompactFlags flags, CompactLongs size, CompactLongs alloc, NativeArray<long> mod,
            NativeArray<int> nameStart, CompactLengths nameLen, NativeArray<byte> names, NativeArray<char> wide, CompactFileIds fileId,
            DirIndex dirIndex, NativeArray<int> dirFiles, NativeArray<int> dirDirs,
            NativeArray<int> dirChildCount, NativeArray<int> dirChildStart, CompactLongs dirRecent,
            NativeArray<int> dirOrder, NativeArray<int> childList, int total,
            SizeMetric metric, int recentDays)
        {
            var t = new FileTree
            {
                _arena = arena,
                Count = n, Root = root, RootPath = rootPath, OrphanCount = orphans,
                Parent = parent, Flags = flags, Size = size, Alloc = alloc, Modified = mod,
                NameStart = nameStart, NameLen = nameLen, Names = names, WideNames = wide, FileId = fileId,
                ChildList = childList, ChildListLength = total,
            };
            t.AttachDirMaps(dirIndex, dirFiles, dirDirs, dirChildStart, dirChildCount, dirRecent);
            if (parent.Owner != arena) parent.Owner?.TrimWorkingSet();
            long tChildren = sw.ElapsedMilliseconds;

            // 3. Directory-only BFS order from the root (leaves have no children and never need bottom-up aggregation),
            //    remembering level boundaries and total child counts for parallel totals.
            const ushort DirBit = (ushort)NodeFlags.Directory;
            const ushort DeniedBit = (ushort)NodeFlags.Denied;
            const ushort HardLinkBit = (ushort)NodeFlags.HardLink;
            const ushort DeletedBit = (ushort)NodeFlags.Deleted;
            var flagsLoBuf = flags.LoBuf;
            var levels = new List<int> { 0 };
            var levelKids = new List<int>();
            int dirTail = 0;
            int reachable = 1;
            if (dirIndex.SlotOf(root) >= 0)
            {
                dirOrder[0] = root;
                int lvlFrom = 0, lvlTo = 1;
                const int Stretch = 1024;
                int[] sums = null;
                while (lvlFrom < lvlTo)
                {
                    int next = lvlTo;
                    int width = lvlTo - lvlFrom;
                    int kidsInLevel = 0;
                    if (width < 4 * Stretch)
                    {
                        int* ord = dirOrder.Ptr, cs = dirChildStart.Ptr, cc = dirChildCount.Ptr, cl = childList.Ptr;
                        ushort* fl = flagsLoBuf.Ptr;
                        for (int k = lvlFrom; k < lvlTo; k++)
                        {
                            int v = ord[k], vs = dirIndex.DirSlotOf(v);
                            int s = cs[vs], c = cc[vs];
                            kidsInLevel += c;
                            for (int j = 0; j < c; j++)
                            {
                                int ch = cl[s + j];
                                if ((fl[ch] & DirBit) != 0) ord[next++] = ch;
                            }
                        }
                    }
                    else
                    {
                        int stretches = (width + Stretch - 1) / Stretch;
                        if (sums == null || sums.Length < stretches) sums = new int[stretches];
                        var sum = sums;
                        int levelFrom = lvlFrom, levelTo = lvlTo;
                        Parallel.For(0, stretches, x =>
                        {
                            int* ord = dirOrder.Ptr, cs = dirChildStart.Ptr, cc = dirChildCount.Ptr, cl = childList.Ptr;
                            ushort* fl = flagsLoBuf.Ptr;
                            int a = levelFrom + x * Stretch, bIdx = Math.Min(levelTo, a + Stretch), subDirs = 0, kids = 0;
                            for (int k = a; k < bIdx; k++)
                            {
                                int v = ord[k], vs = dirIndex.DirSlotOf(v);
                                int s = cs[vs], c = cc[vs];
                                kids += c;
                                for (int j = 0; j < c; j++)
                                    if ((fl[cl[s + j]] & DirBit) != 0) subDirs++;
                            }
                            sum[x] = subDirs;
                            Interlocked.Add(ref kidsInLevel, kids);
                        });
                        for (int x = 0; x < stretches; x++)
                        {
                            int subDirs = sum[x];
                            sum[x] = next;
                            next += subDirs;
                        }
                        Parallel.For(0, stretches, x =>
                        {
                            int* ord = dirOrder.Ptr, cs = dirChildStart.Ptr, cc = dirChildCount.Ptr, cl = childList.Ptr;
                            ushort* fl = flagsLoBuf.Ptr;
                            int a = levelFrom + x * Stretch, bIdx = Math.Min(levelTo, a + Stretch), at = sum[x];
                            for (int k = a; k < bIdx; k++)
                            {
                                int v = ord[k], vs = dirIndex.DirSlotOf(v);
                                int s = cs[vs], c = cc[vs];
                                for (int j = 0; j < c; j++)
                                {
                                    int ch = cl[s + j];
                                    if ((fl[ch] & DirBit) != 0) ord[at++] = ch;
                                }
                            }
                        });
                    }
                    reachable += kidsInLevel;
                    levelKids.Add(kidsInLevel);
                    levels.Add(lvlTo);
                    lvlFrom = lvlTo;
                    lvlTo = next;
                }
                dirTail = lvlTo;
            }
            t._dirOrder = dirOrder;
            t._dirOrderCount = dirTail;
            t.ReachableCount = reachable;
            long tOrder = sw.ElapsedMilliseconds;

            // 4. Totals, from the deepest directory level up. Within one level no folder contains another, so each
            //    folder sums its children lock-free on any core; rare >= 2 GiB totals are batched per worker and
            //    committed between levels before parents read them.
            long cutoff = DateTime.UtcNow.AddDays(-recentDays).ToFileTimeUtc();
            int denied = 0, links = 0;
            const uint HighBit = CompactLongs.HighBit;
            const uint OverflowBit = CompactLongs.OverflowBit;
            const uint OverflowTag = CompactLongs.OverflowTag;
            const uint IndexMask = CompactLongs.IndexMask;
            long[] sizeHi = size.Hi, allocHi = alloc.Hi, recentHi = dirRecent.Hi;
            int procs = Environment.ProcessorCount;
            var ovSizeAll = new List<(int, long)>();
            var ovAllocAll = new List<(int, long)>();
            var ovRecentAll = new List<(int, long)>();
            var ovLock = new object();

            (int Denied, int Links) SumRange(int lo, int hi, ref List<(int, long)> ovSize, ref List<(int, long)> ovAlloc, ref List<(int, long)> ovRecent)
            {
                int d = 0, l = 0;
                var sHi = sizeHi;
                var aHi = allocHi;
                var rHi = recentHi;
                int* ord = dirOrder.Ptr, cs = dirChildStart.Ptr, cc = dirChildCount.Ptr, cl = childList.Ptr;
                int* df = dirFiles.Ptr, dd = dirDirs.Ptr;
                ushort* fl = flagsLoBuf.Ptr;
                uint* sLo = size.Lo, aLo = alloc.Lo, rLo = dirRecent.Lo;
                long* mPtr = mod.Ptr;
                for (int k = lo; k < hi; k++)
                {
                    int v = ord[k], vs = dirIndex.DirSlotOf(v);
                    int c = cc[vs];
                    if (c == 0) continue;
                    int s = cs[vs];
                    uint sv = sLo[v], av = aLo[v];
                    long vSize = (sv & HighBit) == 0 ? sv : (sv & OverflowBit) == 0 ? ((long)(sv & IndexMask) << 12) : sHi[sv & IndexMask];
                    long vAlloc = (av & HighBit) == 0 ? av : (av & OverflowBit) == 0 ? ((long)(av & IndexMask) << 12) : aHi[av & IndexMask];
                    long vMod = mPtr[v], vRecent = 0;
                    int vFiles = 0, vDirs = 0;
                    int end = s + c;
                    for (int j = s; j < end; j++)
                    {
                        int ch = cl[j];
                        ushort f = fl[ch];
                        uint sc = sLo[ch], ac = aLo[ch];
                        long csVal = (sc & HighBit) == 0 ? sc : (sc & OverflowBit) == 0 ? ((long)(sc & IndexMask) << 12) : sHi[sc & IndexMask];
                        long caVal = (ac & HighBit) == 0 ? ac : (ac & OverflowBit) == 0 ? ((long)(ac & IndexMask) << 12) : aHi[ac & IndexMask];
                        long cm = mPtr[ch];
                        vSize += csVal;
                        vAlloc += caVal;
                        if (cm > vMod) vMod = cm;
                        if ((f & DirBit) != 0)
                        {
                            int csSlot = dirIndex.DirSlotOf(ch);
                            vFiles += df[csSlot];
                            vDirs += dd[csSlot] + 1;
                            uint rc = rLo[csSlot];
                            vRecent += (rc & HighBit) == 0 ? rc : (rc & OverflowBit) == 0 ? ((long)(rc & IndexMask) << 12) : rHi[rc & IndexMask];
                            if ((f & DeniedBit) != 0) d++;
                        }
                        else
                        {
                            vFiles++;
                            if ((f & HardLinkBit) != 0) l++;
                            if (cm >= cutoff && (f & DeletedBit) == 0) vRecent += caVal;
                        }
                    }
                    if ((sv & OverflowTag) != OverflowTag && CompactLongs.TryEncodeInline(vSize, out uint sRaw)) sLo[v] = sRaw;
                    else (ovSize ??= new List<(int, long)>()).Add((v, vSize));
                    if ((av & OverflowTag) != OverflowTag && CompactLongs.TryEncodeInline(vAlloc, out uint aRaw)) aLo[v] = aRaw;
                    else (ovAlloc ??= new List<(int, long)>()).Add((v, vAlloc));
                    if (CompactLongs.TryEncodeInline(vRecent, out uint rRaw)) rLo[vs] = rRaw;
                    else (ovRecent ??= new List<(int, long)>()).Add((vs, vRecent));
                    mPtr[v] = vMod;
                    df[vs] = vFiles;
                    dd[vs] = vDirs;
                }
                return (d, l);
            }
            for (int level = levels.Count - 2; level >= 0; level--)
            {
                int from = levels[level], to = levels[level + 1];
                int width = to - from;
                int kidsCount = levelKids[level];
                sizeHi = size.Hi;
                allocHi = alloc.Hi;
                recentHi = dirRecent.Hi;
                if (width < 2048 && (width < 512 || kidsCount < 32768))
                {
                    List<(int, long)> os = null, oa = null, or2 = null;
                    var tally = SumRange(from, to, ref os, ref oa, ref or2);
                    denied += tally.Denied;
                    links += tally.Links;
                    size.ApplyOverflowBatch(os);
                    alloc.ApplyOverflowBatch(oa);
                    dirRecent.ApplyOverflowBatch(or2);
                }
                else
                {
                    ovSizeAll.Clear();
                    ovAllocAll.Clear();
                    ovRecentAll.Clear();
                    int chunk = Math.Max(64, Math.Min(1024, width / (procs * 4)));
                    Parallel.ForEach(Partitioner.Create(from, to, chunk),
                        () => (Denied: 0, Links: 0, Os: (List<(int, long)>)null, Oa: (List<(int, long)>)null, Or: (List<(int, long)>)null),
                        (range, state, acc) =>
                        {
                            var os = acc.Os; var oa = acc.Oa; var or2 = acc.Or;
                            var r = SumRange(range.Item1, range.Item2, ref os, ref oa, ref or2);
                            return (acc.Denied + r.Denied, acc.Links + r.Links, os, oa, or2);
                        },
                        acc =>
                        {
                            if (acc.Denied != 0) Interlocked.Add(ref denied, acc.Denied);
                            if (acc.Links != 0) Interlocked.Add(ref links, acc.Links);
                            if (acc.Os != null || acc.Oa != null || acc.Or != null)
                            {
                                lock (ovLock)
                                {
                                    if (acc.Os != null) ovSizeAll.AddRange(acc.Os);
                                    if (acc.Oa != null) ovAllocAll.AddRange(acc.Oa);
                                    if (acc.Or != null) ovRecentAll.AddRange(acc.Or);
                                }
                            }
                        });
                    size.ApplyOverflowBatch(ovSizeAll);
                    alloc.ApplyOverflowBatch(ovAllocAll);
                    dirRecent.ApplyOverflowBatch(ovRecentAll);
                }
            }
            size.TrimOverflow();
            alloc.TrimOverflow();
            dirRecent.TrimOverflow();
            t.DeniedCount = denied;
            t.HardLinkCount = links;
            t.RecentDays = recentDays;
            t.RecentCutoff = cutoff;
            t.Version++;
            long tTotals = sw.ElapsedMilliseconds;
            if (mod.Owner != arena) mod.Owner?.TrimWorkingSet();
            t.SortChildren(metric);
            string indexTime = overlap ? $"trim and children {tChildren - tValidate} ms" :
                $"trim {tTrim - tValidate} ms, children {tChildren - tTrim} ms";
            LastBuildInfo = $"check {tValidate} ms, {indexTime}, order {tOrder - tChildren} ms ({levels.Count - 1} levels), " +
                            $"totals {tTotals - tOrder} ms, sort {sw.ElapsedMilliseconds - tTotals} ms";
            return t;
        }

        // Partition node ids by parent directory slot range before constructing dense folder CSR child lists.
        // Source partitions scatter into disjoint slices in ascending node order, preserving order without locks.
        static void BuildChildren(int* parent, NativeArray<ushort> flagsLoBuf, DirIndex dirIndex,
            NativeArray<int> countsBuf, NativeArray<int> startsBuf, NativeArray<int> listBuf,
            int root, int n, out int total)
        {
            const ushort ExistsBit = (ushort)NodeFlags.Exists;
            int dirCount = dirIndex.DirCount;
            int parts = n < 200_000 || dirCount == 0 ? 1 : Math.Min(64, Math.Min(Environment.ProcessorCount, (n - 1) / 32768 + 1));
            if (parts == 1)
            {
                ushort* flagsLo = flagsLoBuf.Ptr;
                int* counts = countsBuf.Ptr, starts = startsBuf.Ptr, children = listBuf.Ptr;
                int lastP = -1, lastS = 0;
                for (int i = 0; i < n; i++)
                    if (i != root && (flagsLo[i] & ExistsBit) != 0)
                    {
                        int p = parent[i];
                        if (p != lastP) { lastP = p; lastS = dirIndex.DirSlotOf(p); }
                        counts[lastS]++;
                    }
                total = 0;
                for (int d = 0; d < dirCount; d++) { total += counts[d]; starts[d] = total; }
                lastP = -1;
                for (int i = n - 1; i >= 0; i--)
                    if (i != root && (flagsLo[i] & ExistsBit) != 0)
                    {
                        int p = parent[i];
                        if (p != lastP) { lastP = p; lastS = dirIndex.DirSlotOf(p); }
                        children[--starts[lastS]] = i;
                    }
                return;
            }
            int shift = 10;
            while (((dirCount - 1) >> shift) >= 1024) shift++;
            int buckets = ((dirCount - 1) >> shift) + 1;
            var positions = new int[parts][];
            IntPtr parentInt = (IntPtr)parent;
            Parallel.For(0, parts, part =>
            {
                int* par = (int*)parentInt;
                ushort* fl = flagsLoBuf.Ptr;
                int lo = (int)((long)n * part / parts), hi = (int)((long)n * (part + 1) / parts);
                var row = positions[part] = new int[buckets];
                int lastP = -1, lastB = 0;
                for (int i = lo; i < hi; i++)
                    if (i != root && (fl[i] & ExistsBit) != 0)
                    {
                        int p = par[i];
                        if (p != lastP) { lastP = p; lastB = dirIndex.DirSlotOf(p) >> shift; }
                        row[lastB]++;
                    }
            });
            var slices = new int[buckets + 1];
            int entries = 0;
            for (int b = 0; b < buckets; b++)
            {
                slices[b] = entries;
                for (int part = 0; part < parts; part++)
                {
                    var row = positions[part];
                    int count = row[b];
                    row[b] = entries;
                    entries += count;
                }
            }
            slices[buckets] = total = entries;
            using (var scratch = new NativeScratch<int>(entries))
            {
                IntPtr scratchInt = (IntPtr)scratch.Ptr;
                Parallel.For(0, parts, part =>
                {
                    int* par = (int*)parentInt, sc = (int*)scratchInt;
                    ushort* fl = flagsLoBuf.Ptr;
                    int lo = (int)((long)n * part / parts), hi = (int)((long)n * (part + 1) / parts);
                    var row = positions[part];
                    int lastP = -1, lastB = 0;
                    for (int i = lo; i < hi; i++)
                        if (i != root && (fl[i] & ExistsBit) != 0)
                        {
                            int p = par[i];
                            if (p != lastP) { lastP = p; lastB = dirIndex.DirSlotOf(p) >> shift; }
                            sc[row[lastB]++] = i;
                        }
                });
                Parallel.For(0, buckets, b =>
                {
                    int* par = (int*)parentInt, sc = (int*)scratchInt;
                    int* counts = countsBuf.Ptr, starts = startsBuf.Ptr, list = listBuf.Ptr;
                    int lo = slices[b], hi = slices[b + 1];
                    int lastP = -1, lastS = 0;
                    for (int i = lo; i < hi; i++)
                    {
                        int p = par[sc[i]];
                        if (p != lastP) { lastP = p; lastS = dirIndex.DirSlotOf(p); }
                        counts[lastS]++;
                    }
                    int end = lo;
                    int first = b << shift, last = first + Math.Min(1 << shift, dirCount - first);
                    for (int p = first; p < last; p++) { end += counts[p]; starts[p] = end; }
                    lastP = -1;
                    for (int i = hi - 1; i >= lo; i--)
                    {
                        int id = sc[i];
                        int p = par[id];
                        if (p != lastP) { lastP = p; lastS = dirIndex.DirSlotOf(p); }
                        list[--starts[lastS]] = id;
                    }
                });
            }
        }

#if TESTS   // the developer copy only: tests and screenshots use it
        /// <summary>
        /// Tests: every folder's children and the order of traversal worked out the plain way, one entry after the
        /// other, and compared with what <see cref="Build"/> made on several cores ("" = the same).
        /// </summary>
        internal string CheckStructure()
        {
            int n = Count;
            var count = new int[n];
            for (int i = 0; i < n; i++)
                if ((Flags[i] & NodeFlags.Exists) != 0 && i != Root) count[Parent[i]]++;
            var start = new int[n];
            int total = 0;
            for (int i = 0; i < n; i++) { total += count[i]; start[i] = total; }
            if (total != ChildListLength) return $"{ChildListLength:N0} children listed, {total:N0} expected";
            var list = new int[total];
            for (int i = n - 1; i >= 0; i--)
            {
                if ((Flags[i] & NodeFlags.Exists) == 0 || i == Root) continue;
                list[--start[Parent[i]]] = i;
            }
            var mine = new int[64];
            for (int v = 0; v < n; v++)
            {
                if (count[v] != ChildCount[v]) return $"entry {v}: {ChildCount[v]} children, {count[v]} expected";
                int c = count[v];
                if (c == 0) continue;
                // the scan's own list is sorted by size by now: compare the two as sets
                if (mine.Length < c) mine = new int[c];
                ChildList.CopyTo(ChildStart[v], mine, 0, c);
                Array.Sort(mine, 0, c);
                for (int k = 0; k < c; k++)
                    if (mine[k] != list[start[v] + k]) return $"entry {v}: its children differ";
            }
            // Directory-only BFS made before sorting, from children in ascending order, plus total reachable count.
            var dirOrder = new int[Math.Max(1, DirCount)];
            int head = 0, tail = 0, reachable = 1;
            if ((Flags[Root] & NodeFlags.Directory) != 0) dirOrder[tail++] = Root;
            while (head < tail)
            {
                int v = dirOrder[head++];
                int c = count[v];
                reachable += c;
                for (int k = 0; k < c; k++)
                {
                    int ch = list[start[v] + k];
                    if ((Flags[ch] & NodeFlags.Directory) != 0) dirOrder[tail++] = ch;
                }
            }
            if (reachable != ReachableCount) return $"{ReachableCount:N0} entries reachable, {reachable:N0} expected";
            if (tail != _dirOrderCount) return $"{_dirOrderCount:N0} directories in the traversal, {tail:N0} expected";
            for (int k = 0; k < tail; k++)
                if (dirOrder[k] != _dirOrder[k]) return $"the traversal differs at position {k:N0}";
            return "";
        }
#endif

        /// <summary>Rebuilds the derived state (directory traversal order, recent-activity totals) after loading from a cache.</summary>
        internal void InitAfterLoad(SizeMetric metric, int recentDays)
        {
            _hasDeleted = false;
            if (_dirIndex == null) { _dirIndex = DirIndex.Build(Flags.LoBuf, Count); DirCount = _dirIndex.DirCount; }
            if (_dirRecent == null || _dirRecent.Length != DirCount) _dirRecent = CompactLongs.Allocate(DirCount);
            Recent = new RecentView(this, _dirIndex, _dirRecent);
            Metric = metric;
            RecentDays = recentDays;
            long cutoff = RecentCutoff = DateTime.UtcNow.AddDays(-recentDays).ToFileTimeUtc();
            if (Count < (1 << 19)) InitSmallCachedTree(cutoff);
            else InitLargeCachedTree(cutoff);
            _dirRecent.TrimOverflow();
            Version++;
        }

        void InitSmallCachedTree(long cutoff)
        {
            // Walk each edge once to validate it and record the directory BFS traversal using a compact native bitset.
            int n = Count, root = Root, reachable = 1, dirTail = 0;
            int needOrder = Math.Max(1, DirCount);
            var dirOrderBuf = _dirOrder != null && _dirOrder.Length >= needOrder ? _dirOrder : NativeArray<int>.Allocate(needOrder);
            int* dirOrder = dirOrderBuf.Ptr;
            int* parent = Parent.Ptr;
            var dirIndex = _dirIndex;
            int* dirChildCount = _dirChildCount.Ptr;
            int* dirChildStart = _dirChildStart.Ptr;
            int* childList = ChildList.Ptr;
            int childListLength = ChildListLength;
            using (var seen = new NativeScratch<uint>((n + 31) >> 5))
            {
                uint* seenPtr = seen.Ptr;
                seenPtr[root >> 5] |= 1u << (root & 31);
                if (dirIndex.SlotOf(root) >= 0) dirOrder[dirTail++] = root;
                for (int k = 0; k < dirTail; k++)
                {
                    int folder = dirOrder[k], fs = dirIndex.DirSlotOf(folder), count = dirChildCount[fs];
                    if (count == 0) continue;
                    int start = dirChildStart[fs];
                    if (count < 0 || count > n - reachable || start < 0 || start > childListLength - count)
                        throw new System.IO.InvalidDataException("Invalid cached child list.");
                    for (int j = start, end = start + count; j < end; j++)
                    {
                        int child = childList[j];
                        if ((uint)child >= (uint)n || parent[child] != folder)
                            throw new System.IO.InvalidDataException("Invalid or repeated cached child.");
                        int word = child >> 5;
                        uint bit = 1u << (child & 31);
                        if ((seenPtr[word] & bit) != 0)
                            throw new System.IO.InvalidDataException("Invalid or repeated cached child.");
                        seenPtr[word] |= bit;
                        reachable++;
                        if (dirIndex.SlotOf(child) >= 0)
                        {
                            if (dirTail >= dirOrderBuf.Length) throw new System.IO.InvalidDataException("Invalid cached child list.");
                            dirOrder[dirTail++] = child;
                        }
                    }
                }
            }
            _dirOrder = dirOrderBuf;
            _dirOrderCount = dirTail;
            ReachableCount = reachable;
            var dirRecent = _dirRecent;
            ushort* flagsLo = Flags.Lo;
            var alloc = Alloc;
            long* modified = Modified.Ptr;
            const ushort DeletedBit = (ushort)NodeFlags.Deleted;
            const ushort DirBit = (ushort)NodeFlags.Directory;
            for (int k = dirTail - 1; k >= 0; k--)
            {
                int folder = dirOrder[k], fs = dirIndex.DirSlotOf(folder), c = dirChildCount[fs];
                int s = dirChildStart[fs], end = s + c;
                long sum = 0;
                for (int j = s; j < end; j++)
                {
                    int child = childList[j];
                    ushort flag = flagsLo[child];
                    if ((flag & DeletedBit) != 0) continue;
                    if ((flag & DirBit) != 0) sum += dirRecent[dirIndex.DirSlotOf(child)];
                    else if (modified[child] >= cutoff) sum += alloc[child];
                }
                dirRecent[fs] = sum;
            }
        }

        void InitLargeCachedTree(long cutoff)
        {
            int n = Count;
            var dirIndex = _dirIndex;
            int needOrder = Math.Max(1, DirCount);
            var dirOrderBuf = _dirOrder != null && _dirOrder.Length >= needOrder ? _dirOrder : NativeArray<int>.Allocate(needOrder);
            var levels = new List<int> { 0 };
            var levelKids = new List<int>();
            var dirChildCountBuf = _dirChildCount;
            var dirChildStartBuf = _dirChildStart;
            var childListBuf = ChildList;
            int childListLength = ChildListLength;
            var flagsLoBuf = Flags.LoBuf;
            const ushort DirBit = (ushort)NodeFlags.Directory;
            const ushort DeletedBit = (ushort)NodeFlags.Deleted;
            int dirTail = 0, reachable = 1;
            if (dirIndex.SlotOf(Root) >= 0)
            {
                dirOrderBuf[0] = Root;
                int lvlFrom = 0, lvlTo = 1;
                const int Stretch = 1024;
                int[] sums = null;
                while (lvlFrom < lvlTo)
                {
                    int next = lvlTo;
                    int width = lvlTo - lvlFrom;
                    int kidsInLevel = 0;
                    if (width < 4 * Stretch)
                    {
                        int* dirOrder = dirOrderBuf.Ptr, dirChildCount = dirChildCountBuf.Ptr, dirChildStart = dirChildStartBuf.Ptr, childList = childListBuf.Ptr;
                        int orderLen = dirOrderBuf.Length;
                        for (int k = lvlFrom; k < lvlTo; k++)
                        {
                            int v = dirOrder[k];
                            if ((uint)v >= (uint)n) throw new System.IO.InvalidDataException("Invalid cached child.");
                            int vs = dirIndex.DirSlotOf(v), c = dirChildCount[vs];
                            if (c == 0) continue;
                            int s = dirChildStart[vs];
                            if (c < 0 || c > n - reachable - kidsInLevel || s < 0 || s > childListLength - c)
                                throw new System.IO.InvalidDataException("Invalid cached child list.");
                            kidsInLevel += c;
                            for (int j = 0; j < c; j++)
                            {
                                int ch = childList[s + j];
                                if ((uint)ch >= (uint)n) throw new System.IO.InvalidDataException("Invalid cached child.");
                                if (dirIndex.SlotOf(ch) >= 0)
                                {
                                    if (next >= orderLen) throw new System.IO.InvalidDataException("Invalid cached child list.");
                                    dirOrder[next++] = ch;
                                }
                            }
                        }
                    }
                    else
                    {
                        int stretches = (width + Stretch - 1) / Stretch;
                        if (sums == null || sums.Length < stretches) sums = new int[stretches];
                        var sum = sums;
                        int levelFrom = lvlFrom, levelTo = lvlTo, bad = 0;
                        long levelTotalKids = 0;
                        Parallel.For(0, stretches, x =>
                        {
                            int* dirOrder = dirOrderBuf.Ptr, dirChildCount = dirChildCountBuf.Ptr, dirChildStart = dirChildStartBuf.Ptr, childList = childListBuf.Ptr;
                            int a = levelFrom + x * Stretch, bIdx = Math.Min(levelTo, a + Stretch), subDirs = 0;
                            long kids = 0;
                            for (int k = a; k < bIdx; k++)
                            {
                                int v = dirOrder[k];
                                if ((uint)v >= (uint)n) { Interlocked.Exchange(ref bad, 1); return; }
                                int vs = dirIndex.DirSlotOf(v), c = dirChildCount[vs];
                                if (c == 0) continue;
                                int s = dirChildStart[vs];
                                if (c < 0 || s < 0 || s > childListLength - c) { Interlocked.Exchange(ref bad, 2); return; }
                                kids += c;
                                if (kids > n) { Interlocked.Exchange(ref bad, 2); return; }
                                for (int j = 0; j < c; j++)
                                {
                                    int ch = childList[s + j];
                                    if ((uint)ch >= (uint)n) { Interlocked.Exchange(ref bad, 1); return; }
                                    if (dirIndex.SlotOf(ch) >= 0) subDirs++;
                                }
                            }
                            sum[x] = subDirs;
                            Interlocked.Add(ref levelTotalKids, kids);
                        });
                        if (bad == 1) throw new System.IO.InvalidDataException("Invalid cached child.");
                        if (bad != 0 || levelTotalKids > n - reachable) throw new System.IO.InvalidDataException("Invalid cached child list.");
                        kidsInLevel = (int)levelTotalKids;
                        for (int x = 0; x < stretches; x++)
                        {
                            int subDirs = sum[x];
                            if (subDirs > dirOrderBuf.Length - next) throw new System.IO.InvalidDataException("Invalid cached child list.");
                            sum[x] = next;
                            next += subDirs;
                        }
                        Parallel.For(0, stretches, x =>
                        {
                            int* dirOrder = dirOrderBuf.Ptr, dirChildCount = dirChildCountBuf.Ptr, dirChildStart = dirChildStartBuf.Ptr, childList = childListBuf.Ptr;
                            int a = levelFrom + x * Stretch, bIdx = Math.Min(levelTo, a + Stretch), at = sum[x];
                            for (int k = a; k < bIdx; k++)
                            {
                                int v = dirOrder[k], vs = dirIndex.DirSlotOf(v), c = dirChildCount[vs];
                                if (c == 0) continue;
                                int s = dirChildStart[vs];
                                for (int j = 0; j < c; j++)
                                {
                                    int ch = childList[s + j];
                                    if (dirIndex.SlotOf(ch) >= 0) dirOrder[at++] = ch;
                                }
                            }
                        });
                    }
                    reachable += kidsInLevel;
                    levelKids.Add(kidsInLevel);
                    levels.Add(lvlTo);
                    lvlFrom = lvlTo;
                    lvlTo = next;
                }
                dirTail = lvlTo;
            }
            _dirOrder = dirOrderBuf;
            _dirOrderCount = dirTail;
            ReachableCount = reachable;
            var dirRecent = _dirRecent;
            long[] recentHi = dirRecent.Hi;
            var parentBuf = Parent;
            var modifiedBuf = Modified;
            var alloc = Alloc;
            var allocHi = alloc.Hi;
            const uint HighBit = CompactLongs.HighBit;
            const uint OverflowBit = CompactLongs.OverflowBit;
            const uint IndexMask = CompactLongs.IndexMask;
            using (var seen = new NativeScratch<byte>(n))
            {
                seen.Ptr[Root] = 1;
                IntPtr seenInt = (IntPtr)seen.Ptr;
                int procs = Environment.ProcessorCount;
                var ovRecentAll = new List<(int, long)>();
                var ovLock = new object();
                void SumRecent(int lo, int hi, ref List<(int, long)> ovRecent)
                {
                    var rHi = recentHi;
                    int* dirOrder = dirOrderBuf.Ptr, dirChildCount = dirChildCountBuf.Ptr, dirChildStart = dirChildStartBuf.Ptr;
                    int* childList = childListBuf.Ptr, parent = parentBuf.Ptr;
                    ushort* flagsLo = flagsLoBuf.Ptr;
                    uint* recentLo = dirRecent.Lo, allocLo = alloc.Lo;
                    long* modified = modifiedBuf.Ptr;
                    byte* seenPtr = (byte*)seenInt;
                    for (int k = lo; k < hi; k++)
                    {
                        int v = dirOrder[k], vs = dirIndex.DirSlotOf(v), count = dirChildCount[vs];
                        if (count == 0) continue;
                        int s = dirChildStart[vs], endIdx = s + count;
                        long total = 0;
                        for (int j = s; j < endIdx; j++)
                        {
                            int child = childList[j];
                            // Check ownership before marking. A repeated edge in a valid parent's
                            // list is detected by that parent's worker, even if it repeats a folder.
                            if (parent[child] != v || seenPtr[child] != 0)
                                throw new System.IO.InvalidDataException("Invalid or repeated cached child.");
                            seenPtr[child] = 1;
                            ushort flag = flagsLo[child];
                            if ((flag & DeletedBit) != 0) continue;
                            if ((flag & DirBit) != 0)
                            {
                                uint rc = recentLo[dirIndex.DirSlotOf(child)];
                                total += (rc & HighBit) == 0 ? rc : (rc & OverflowBit) == 0 ? ((long)(rc & IndexMask) << 12) : rHi[rc & IndexMask];
                            }
                            else if (modified[child] >= cutoff)
                            {
                                uint ac = allocLo[child];
                                total += (ac & HighBit) == 0 ? ac : (ac & OverflowBit) == 0 ? ((long)(ac & IndexMask) << 12) : allocHi[ac & IndexMask];
                            }
                        }
                        if (CompactLongs.TryEncodeInline(total, out uint rRaw)) recentLo[vs] = rRaw;
                        else (ovRecent ??= new List<(int, long)>()).Add((vs, total));
                    }
                }
                for (int level = levels.Count - 2; level >= 0; level--)
                {
                    int first = levels[level], end = levels[level + 1];
                    int width = end - first, kidsCount = levelKids[level];
                    recentHi = dirRecent.Hi;
                    if (width < 2048 && (width < 512 || kidsCount < 32768))
                    {
                        List<(int, long)> or2 = null;
                        SumRecent(first, end, ref or2);
                        dirRecent.ApplyOverflowBatch(or2);
                    }
                    else
                    {
                        ovRecentAll.Clear();
                        int chunk = Math.Max(64, Math.Min(1024, width / (procs * 4)));
                        try
                        {
                            Parallel.ForEach(Partitioner.Create(first, end, chunk),
                                () => (List<(int, long)>)null,
                                (range, loop, local) =>
                                {
                                    SumRecent(range.Item1, range.Item2, ref local);
                                    return local;
                                },
                                local =>
                                {
                                    if (local != null) lock (ovLock) ovRecentAll.AddRange(local);
                                });
                        }
                        catch (AggregateException ex)
                        {
                            foreach (var inner in ex.Flatten().InnerExceptions)
                                if (inner is System.IO.InvalidDataException) throw inner;
                            throw;
                        }
                        dirRecent.ApplyOverflowBatch(ovRecentAll);
                    }
                }
            }
        }

        /// <summary>Copies a selected folder from a whole-volume index as an independent scan root.</summary>
        internal static FileTree FolderFromScan(FileTree source, int node, string path)
        {
            var tree = CopyParts(new[] { (source, node, path) }, path, source.Metric, source.RecentDays, folderRoot: true);
            tree.VolumeRoot = source.VolumeRoot;
            tree.VolumeFreeBytes = source.VolumeFreeBytes;
            tree.VolumeTotalBytes = source.VolumeTotalBytes;
            tree.FileSystem = source.FileSystem;
            tree.ScanMethod = source.ScanMethod;
            tree.ScanThreads = source.ScanThreads;
            tree.ScannedAt = source.ScannedAt;
            tree.FullScanAt = source.FullScanAt;
            tree.Notes.AddRange(source.Notes);
            return tree;
        }

        /// <summary>
        /// One tree of several scans: an invisible top entry, below it one entry per folder - named by the folder's whole
        /// path - and in each everything its scan found inside it (only that: a Fast scan reads the whole drive).
        /// Entries are copied in traversal order, part after part, so every folder's children lie next to each other
        /// and the child lists come out in the same pass; the parts are copied at the same time.
        /// </summary>
        public static FileTree Combine(IList<(FileTree Tree, int Node, string Path)> parts, string target, SizeMetric metric, int recentDays)
            => CopyParts(parts, target, metric, recentDays, folderRoot: false);

        // The original child lists already hold the entries in sibling order. Queue only the
        // nonempty folders and save a cursor at each slice so workers can start mid-folder.
        struct PartCursor
        {
            int _folder, _next, _end;

            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
            public int Take(FileTree tree, NativeGrowBuffer<int> folders)
            {
                if (_next == _end)
                {
                    int slot = folders[_folder++];
                    _next = tree._dirChildStart[slot];
                    _end = _next + tree._dirChildCount[slot];
                }
                return tree.ChildList[_next++];
            }
        }

        static FileTree CopyParts(IList<(FileTree Tree, int Node, string Path)> parts, string target, SizeMetric metric, int recentDays, bool folderRoot)
        {
            int k = parts.Count;
            const int Slice = 1 << 16;
            const ushort DirBit = (ushort)NodeFlags.Directory;
            var orders = new NativeGrowBuffer<int>[k];
            var slices = new List<(int Part, int From, int Child, int Name, int Wide, int Dir, PartCursor Cursor)>[k];
            var lens = new int[k];
            var partNonRootDirs = new int[k];
            var nameChars = new long[k];
            var wideChars = new long[k];
            bool anyJunction = false;
            try
            {
                Parallel.For(0, k, p =>
                {
                    var t = parts[p].Tree;
                    if (t.Flags.JunctionBuf != null) anyJunction = true;
                    int node = parts[p].Node;
                    int cap = Math.Max(16, Math.Min(t.DirCount, t.Dirs[node] + 1));
                    var ord = new NativeGrowBuffer<int>(cap, cap < 4096 ? (1L << 20) : (64L << 20), preferFileBacked: cap >= 500_000);
                    orders[p] = ord;
                    var work = slices[p] = new List<(int, int, int, int, int, int, PartCursor)>();
                    int tail = 1, dirAt = 0, folders = 0;
                    var cursor = new PartCursor();
                    string path = parts[p].Path;
                    bool narrowPath = Letters.Narrow(path);
                    long chars = narrowPath ? path.Length : 0, wideAll = narrowPath ? 0 : path.Length;
                    int* starts = t.NameStart.Ptr;
                    var nameLen = t.NameLen;
                    ushort* flagsLo = t.Flags.Lo;
                    for (int h = 0; h < tail; h++)
                    {
                        if (h % Slice == 0) work.Add((p, h, tail, (int)chars, (int)wideAll, dirAt, cursor));
                        int v = h == 0 ? node : cursor.Take(t, ord);
                        if (h > 0)
                        {
                            if (starts[v] >= 0) chars += nameLen[v];
                            else wideAll += nameLen[v];
                        }
                        if ((flagsLo[v] & DirBit) == 0) continue;
                        if (h > 0) dirAt++;
                        int slot = t._dirIndex.DirSlotOf(v), c = t._dirChildCount[slot];
                        if (c == 0) continue;
                        if (folders == ord.Capacity) ord.EnsureCapacity(folders * 2);
                        ord[folders++] = slot;
                        tail += c;
                    }
                    lens[p] = tail;
                    partNonRootDirs[p] = dirAt;
                    nameChars[p] = chars;
                    wideChars[p] = wideAll;
                });

                int extraRoot = folderRoot ? 0 : 1;
                long total = extraRoot;
                string label = folderRoot ? "" : ScanSet.Label(target);
                bool narrowLabel = Letters.Narrow(label);
                long totalChars = narrowLabel ? label.Length : 0, totalWide = narrowLabel ? 0 : label.Length;
                var block = new int[k];
                var nameBase = new int[k];
                var wideBase = new int[k];
                var dirBase = new int[k];
                for (int p = 0; p < k; p++) total += lens[p];
                if (total > int.MaxValue - 4096) throw new Scanning.ScanException("Too many entries to show as one scan.");
                int n = (int)total, next = extraRoot + k;
                int totalDirs = extraRoot + k;
                for (int p = 0; p < k; p++)
                {
                    block[p] = next;
                    next += lens[p] - 1;
                    dirBase[p] = totalDirs;
                    totalDirs += partNonRootDirs[p];
                    nameBase[p] = (int)totalChars;
                    totalChars += nameChars[p];
                    wideBase[p] = (int)totalWide;
                    totalWide += wideChars[p];
                }
                if (totalChars > 0x7FFFFFC7 || totalWide > 0x3FFFFFDF) throw new Scanning.ScanException("Too many names to show as one scan.");

                int numChunks = (n + 63) >> 6;
                int juncWords = anyJunction ? ((n + 31) >> 5) : 0;
                int childCap = Math.Max(1, n - 1);
                int dirOrderCap = Math.Max(1, totalDirs);
                var layout = new NativeArenaLayout();
                long offFlags = layout.Reserve<ushort>(n);
                long offJunc = layout.Reserve<uint>(juncWords);
                long offDirChunks = layout.Reserve<DirIndex.Chunk>(numChunks);
                long offParent = layout.Reserve<int>(n);
                long offNameStart = layout.Reserve<int>(n);
                long offNameLen = layout.Reserve<byte>(n);
                long offNames = layout.Reserve<byte>((int)totalChars);
                long offWide = layout.Reserve<char>((int)totalWide);
                long offChildList = layout.Reserve<int>(childCap);
                long offDirChildStart = layout.Reserve<int>(totalDirs);
                long offDirChildCount = layout.Reserve<int>(totalDirs);
                long offDirFiles = layout.Reserve<int>(totalDirs);
                long offDirDirs = layout.Reserve<int>(totalDirs);
                long offDirOrder = layout.Reserve<int>(dirOrderCap);
                long offSize = layout.Reserve<uint>(n);
                long offAlloc = layout.Reserve<uint>(n);
                long offDirRecent = layout.Reserve<uint>(totalDirs);
                long offMod = layout.Reserve<long>(n);

                var arena = layout.Allocate(preferFileBacked: true);
                var dirFiles = arena.Slice<int>(offDirFiles, totalDirs);
                var dirDirs = arena.Slice<int>(offDirDirs, totalDirs);
                var dirChildStart = arena.Slice<int>(offDirChildStart, totalDirs);
                var dirChildCount = arena.Slice<int>(offDirChildCount, totalDirs);
                var dirChunks = arena.Slice<DirIndex.Chunk>(offDirChunks, numChunks);
                var dirOrder = arena.Slice<int>(offDirOrder, dirOrderCap);
                var dirRecent = CompactLongs.FromRaw(arena.Slice<uint>(offDirRecent, totalDirs), null);
                var r = new FileTree
                {
                    _arena = arena,
                    Count = n,
                    Root = 0,
                    Parent = arena.Slice<int>(offParent, n),
                    Size = CompactLongs.FromRaw(arena.Slice<uint>(offSize, n), null),
                    Alloc = CompactLongs.FromRaw(arena.Slice<uint>(offAlloc, n), null),
                    Modified = arena.Slice<long>(offMod, n),
                    NameStart = arena.Slice<int>(offNameStart, n),
                    NameLen = CompactLengths.FromRaw(arena.Slice<byte>(offNameLen, n), null),
                    Flags = CompactFlags.FromRaw(arena.Slice<ushort>(offFlags, n), juncWords > 0 ? arena.Slice<uint>(offJunc, juncWords) : null),
                    ChildList = arena.Slice<int>(offChildList, childCap),
                    ChildListLength = n - 1,
                    Names = arena.Slice<byte>(offNames, (int)totalChars),
                    WideNames = totalWide == 0 ? NoWideNames : arena.Slice<char>(offWide, (int)totalWide),
                };
                r._dirOrder = dirOrder;

                var work = new List<(int Part, int From, int Child, int Name, int Wide, int Dir, PartCursor Cursor)>();
                foreach (var part in slices) work.AddRange(part);
                Parallel.ForEach(work, w =>
                {
                    int p = w.Part;
                    var t = parts[p].Tree;
                    var ord = orders[p];
                    var cursor = w.Cursor;
                    int* rParent = r.Parent.Ptr, rChildList = r.ChildList.Ptr;
                    int* rNameStart = r.NameStart.Ptr, tNameStart = t.NameStart.Ptr;
                    long* rMod = r.Modified.Ptr, tMod = t.Modified.Ptr;
                    byte* rNames = r.Names.Ptr, tNames = t.Names.Ptr;
                    char* rWide = r.WideNames.Ptr, tWide = t.WideNames.Ptr;
                    int* df = dirFiles.Ptr, dd = dirDirs.Ptr, dcs = dirChildStart.Ptr, dcc = dirChildCount.Ptr;
                    int b = block[p], nb = nameBase[p], wb = wideBase[p], db = dirBase[p];
                    int child = w.Child, at = nb + w.Name, wideAt = wb + w.Wide, dirAt = db + w.Dir;
                    int end = w.From + Math.Min(Slice, lens[p] - w.From);
                    for (int h = w.From; h < end; h++)
                    {
                        int u = h == 0 ? parts[p].Node : cursor.Take(t, ord);
                        int id = h == 0 ? extraRoot + p : b + h - 1;
                        r.Size.SetParallel(id, t.Size[u]);
                        r.Alloc.SetParallel(id, t.Alloc[u]);
                        rMod[id] = tMod[u];
                        int ds, count;
                        if (h == 0)
                        {
                            ds = extraRoot + p;
                            df[ds] = t.Files[u];
                            dd[ds] = t.Dirs[u];
                            count = t.ChildCount[u];
                            string path = parts[p].Path;
                            if (Letters.Narrow(path))
                            {
                                Letters.CopyNarrow(path, 0, rNames + nb, path.Length);
                                rNameStart[id] = nb;
                            }
                            else
                            {
                                fixed (char* sp = path)
                                    Buffer.MemoryCopy(sp, rWide + wb, (long)path.Length * sizeof(char), (long)path.Length * sizeof(char));
                                rNameStart[id] = ~wb;
                            }
                            r.NameLen.SetParallel(id, (ushort)Math.Min(path.Length, ushort.MaxValue));
                            r.Flags.SetParallel(id, (t.Flags[u] | NodeFlags.Exists | NodeFlags.Directory) & ~NodeFlags.Virtual);
                            rParent[id] = 0;
                        }
                        else
                        {
                            var uf = t.Flags[u];
                            r.Flags.SetParallel(id, uf);
                            if ((uf & NodeFlags.Directory) != 0)
                            {
                                int slot = t._dirIndex.DirSlotOf(u);
                                ds = dirAt++;
                                df[ds] = t._dirFiles[slot];
                                dd[ds] = t._dirDirs[slot];
                                count = t._dirChildCount[slot];
                            }
                            else
                            {
                                ds = -1;
                                count = 0;
                            }
                            int len2 = t.NameLen[u], from = tNameStart[u];
                            if (from >= 0)
                            {
                                if (len2 > 0) Buffer.MemoryCopy(tNames + from, rNames + at, len2, len2);
                                rNameStart[id] = at;
                                at += len2;
                            }
                            else
                            {
                                if (len2 > 0) Buffer.MemoryCopy(tWide + ~from, rWide + wideAt, (long)len2 * sizeof(char), (long)len2 * sizeof(char));
                                rNameStart[id] = ~wideAt;
                                wideAt += len2;
                            }
                            r.NameLen.SetParallel(id, (ushort)len2);
                        }
                        if (count == 0) continue;
                        int firstId = b + child - 1;
                        child += count;
                        dcs[ds] = firstId - 1;
                        dcc[ds] = count;
                        for (int j = 0; j < count; j++)
                        {
                            rParent[firstId + j] = id;
                            rChildList[firstId + j - 1] = firstId + j;
                        }
                    }
                });
                for (int p = 0; p < k; p++) { orders[p]?.Dispose(); orders[p] = null; }
                r.Size.TrimOverflow();
                r.Alloc.TrimOverflow();

                if (folderRoot)
                {
                    r.Parent[0] = -1;
                    r.RootPath = r.RequestedPath = target;
                    r.AttachDirMaps(DirIndex.Build(r.Flags.LoBuf, n, dirChunks), dirFiles, dirDirs, dirChildStart, dirChildCount, dirRecent);
                    r.InitAfterLoad(metric, recentDays);
                    return r;
                }

                r.Parent[0] = -1;
                r.Flags[0] = NodeFlags.Exists | NodeFlags.Directory | NodeFlags.Virtual;
                dirChildStart[0] = 0;
                dirChildCount[0] = k;
                long rootSize = 0, rootAlloc = 0, rootMod = 0;
                int rootFiles = 0, rootDirs = 0;
                for (int p = 0; p < k; p++)
                {
                    int id = 1 + p;
                    r.ChildList[p] = id;
                    rootSize += r.Size[id];
                    rootAlloc += r.Alloc[id];
                    rootFiles += dirFiles[id];
                    rootDirs += dirDirs[id] + 1;
                    if (r.Modified[id] > rootMod) rootMod = r.Modified[id];
                }
                r.Size[0] = rootSize;
                r.Alloc[0] = rootAlloc;
                r.Modified[0] = rootMod;
                dirFiles[0] = rootFiles;
                dirDirs[0] = rootDirs;
                r.AttachDirMaps(DirIndex.Build(r.Flags.LoBuf, n, dirChunks), dirFiles, dirDirs, dirChildStart, dirChildCount, dirRecent);
                if (narrowLabel) Letters.CopyNarrow(label, 0, r.Names, 0, label.Length);
                else if (label.Length > 0)
                {
                    fixed (char* sp = label)
                        Buffer.MemoryCopy(sp, r.WideNames.Ptr, (long)label.Length * sizeof(char), (long)label.Length * sizeof(char));
                }
                r.NameStart[0] = narrowLabel ? 0 : ~0;
                r.NameLen[0] = (ushort)Math.Min(label.Length, ushort.MaxValue);
                r.RootPath = label;
                r.RequestedPath = target;
                r.Parts = new string[k];
                for (int p = 0; p < k; p++) r.Parts[p] = parts[p].Path;
                r.InitAfterLoad(metric, recentDays);
                if (k > 1)
                {
                    var key = r.MetricArray;
                    var topKids = new int[k];
                    r.ChildList.CopyTo(topKids, k);
                    Array.Sort(topKids, Comparer<int>.Create((a, c) => key[c].CompareTo(key[a])));
                    r.ChildList.CopyFrom(topKids, 0, 0, k);
                }
                return r;
            }
            finally
            {
                for (int p = 0; p < k; p++) orders[p]?.Dispose();
            }
        }

        // ------------------------------------------------------------------ queries

        internal long IdentityOf(int node)
        {
            if (FileId != null) return FileId[node];
            return Mft != null && node < Mft.Records && Mft.Seq[node] != 0 ? ((long)Mft.Seq[node] << 48) | (uint)node : 0;
        }

        public bool IsDir(int id) => (Flags.Lo[id] & (ushort)NodeFlags.Directory) != 0;
        public bool Has(int id, NodeFlags f) => Flags.Has(id, f);
        public long MetricOf(int id) => Metric == SizeMetric.Logical ? Size[id] : Alloc[id];
        public CompactLongs MetricArray => Metric == SizeMetric.Logical ? Size : Alloc;
        public string GetName(int id) => Letters.Text(Names, WideNames, NameStart[id], NameLen[id]);

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        internal long FileRecentOf(int id) =>
            (Flags.Lo[id] & (ushort)(NodeFlags.Exists | NodeFlags.Deleted)) == (ushort)NodeFlags.Exists && Modified[id] >= RecentCutoff ? Alloc[id] : 0;

        /// <summary>A letter of a name, from whichever pool holds it (for code that reads a few letters).</summary>
        internal char LetterAt(int start, int i) => start >= 0 ? (char)Names[start + i] : WideNames[~start + i];

        public IEnumerable<int> Children(int id)
        {
            int s = ChildStart[id], c = ChildCount[id];
            for (int k = 0; k < c; k++) yield return ChildList[s + k];
        }

        public bool NameEquals(int id, string s)
        {
            if (NameLen[id] != s.Length) return false;
            int start = NameStart[id];
            return start >= 0 ? NameEquals(new ByteLetters(Names), start, s) : NameEquals(new CharLetters(WideNames), ~start, s);
        }

        static bool NameEquals<T>(T names, int start, string s) where T : struct, ILetters
        {
            for (int i = 0; i < s.Length; i++)
            {
                char a = names[start + i], c = s[i];
                if (a != c && Rename.NameComparer.Fold(a) != Rename.NameComparer.Fold(c)) return false;
            }
            return true;
        }

        /// <summary>
        /// The folder a scanned file's path lies in. Path.GetDirectoryName refuses a name with a character Windows' own
        /// programs never write (a quote, a "<"), which a drive Linux has written to holds: one such file among the
        /// largest left that whole page empty. This only cuts the text, and costs less a row.
        /// </summary>
        public static string FolderOf(string path)
        {
            int cut = path.LastIndexOf('\\');
            return cut < 0 ? "" : path.Substring(0, cut == 2 && path[1] == ':' ? 3 : cut);
        }

        public string GetExtension(int id)
        {
            if (IsDir(id)) return "";
            int start = NameStart[id], len = NameLen[id];
            for (int i = len - 1; i > 0 && i >= len - 16; i--)
            {
                if (LetterAt(start, i) == '.')
                {
                    if (i == len - 1) return "";
                    return Letters.Text(Names, WideNames, start >= 0 ? start + i + 1 : start - i - 1, len - i - 1).ToLowerInvariant();
                }
            }
            return "";
        }

        public bool IsAncestorOrSelf(int ancestor, int id)
        {
            int* parent = Parent.Ptr;
            for (int v = id; v >= 0; v = parent[v])
            {
                if (v == ancestor) return true;
                if (v == Root) break;
            }
            return false;
        }

        /// <summary>False if the node or any ancestor was deleted in this session.</summary>
        public bool IsAlive(int id)
        {
            int* parent = Parent.Ptr;
            ushort* flagsLo = Flags.Lo;
            if ((uint)id >= Count || (flagsLo[id] & (ushort)NodeFlags.Exists) == 0) return false;
            for (int v = id; v >= 0; v = parent[v])
            {
                if ((flagsLo[v] & (ushort)NodeFlags.Deleted) != 0) return false;
                if (v == Root) break;
            }
            return true;
        }

        // Prepend names while walking to the root. Retain only a small scratch buffer per thread;
        // the returned path is independent and a renamed or moved entry is read afresh.
        [ThreadStatic] static char[] _pathScratch;

        public string GetPath(int id)
        {
            if (id == Root) return RootPath;
            CopyPathToScratch(id, out var buffer, out int at, out int len);
            return new string(buffer, at, len);
        }

        /// <summary>Writes the full path of <paramref name="id"/> into this thread's scratch buffer without allocating a string.</summary>
        internal void CopyPathToScratch(int id, out char[] buffer, out int at, out int length)
        {
            if (id == Root)
            {
                string rp = RootPath;
                buffer = _pathScratch ?? (_pathScratch = new char[Math.Max(256, rp.Length)]);
                if (buffer.Length < rp.Length)
                {
                    buffer = new char[rp.Length];
                    if (buffer.Length <= 4096) _pathScratch = buffer;
                }
                rp.CopyTo(0, buffer, 0, rp.Length);
                at = 0;
                length = rp.Length;
                return;
            }
            string root = Parts == null ? RootPath : string.Empty;
            var buf = _pathScratch ?? (_pathScratch = new char[256]);
            int pos = buf.Length;
            void MakeRoom(int needed)
            {
                int used = buf.Length - pos;
                var bigger = new char[Math.Max(buf.Length * 2, used + needed)];
                Array.Copy(buf, pos, bigger, bigger.Length - used, used);
                pos = bigger.Length - used;
                buf = bigger;
                if (bigger.Length <= 4096) _pathScratch = bigger;
            }
            bool child = false;
            for (int v = id; v != Root && v >= 0; v = Parent[v])
            {
                int n = NameLen[v], start = NameStart[v];
                bool slash = n > 0 && child && LetterAt(start, n - 1) != '\\';
                int needed = n + (slash ? 1 : 0);
                if (pos < needed) MakeRoom(needed);
                if (slash) buf[--pos] = '\\';
                pos -= n;
                Letters.CopyTo(Names, WideNames, start, n, buf, pos);
                child = true;
            }
            bool separator = root.Length > 0 && child && root[root.Length - 1] != '\\';
            int prefix = root.Length + (separator ? 1 : 0);
            if (pos < prefix) MakeRoom(prefix);
            if (separator) buf[--pos] = '\\';
            pos -= root.Length;
            root.CopyTo(0, buf, pos, root.Length);
            buffer = buf;
            at = pos;
            length = buf.Length - pos;
        }

        /// <summary>Resolves a full path to a node id, or -1.</summary>
        public int FindByPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return -1;
            string root = RootPath.TrimEnd('\\');
            string p = path.Replace('/', '\\').TrimEnd('\\');
            int cur = Root;
            if (Parts != null)
            {
                // a set: the path is in one of the folders right below the top (they never overlap)
                cur = -1;
                int s0 = ChildStart[Root], c0 = ChildCount[Root];
                for (int k = 0; k < c0 && cur < 0; k++)
                {
                    int ch = ChildList[s0 + k];
                    string top = GetName(ch).TrimEnd('\\');
                    if (string.Equals(p, top, StringComparison.OrdinalIgnoreCase)) return ch;
                    if (p.Length > top.Length && p[top.Length] == '\\' && p.StartsWith(top, StringComparison.OrdinalIgnoreCase))
                    {
                        cur = ch;
                        root = top;
                    }
                }
                if (cur < 0) return -1;
            }
            else
            {
                if (string.Equals(p, root, StringComparison.OrdinalIgnoreCase)) return Root;
                if (!p.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) return -1;
            }
            string rest = p.Substring(root.Length + 1);
            foreach (var part in rest.Split('\\'))
            {
                if (part.Length == 0) continue;
                int next = FindChild(cur, part);
                if (next < 0) return -1;
                cur = next;
            }
            return cur;
        }

        public int FindChild(int dir, string name)
        {
            int s = ChildStart[dir], c = ChildCount[dir];
            var lookup = c >= 256 ? LookupFor(dir) : null;
            if (lookup != null && Interlocked.Read(ref lookup.Examined) >= 2L * c)
                return lookup.Find(this, name, s, c);
            int k = 0, found = -1;
            while (k < c)
            {
                int ch = ChildList[s + k++];
                if (NameEquals(ch, name)) { found = ch; break; }
            }
            if (lookup != null) Interlocked.Add(ref lookup.Examined, k);
            return found;
        }

        /// <summary>Enumerates every live node of a subtree (pre-order, iterative).</summary>
        public IEnumerable<int> Descendants(int id, bool includeSelf = false)
        {
            if (includeSelf) yield return id;
            var stack = new Stack<int>();
            stack.Push(id);
            while (stack.Count > 0)
            {
                int v = stack.Pop();
                int s = ChildStart[v], c = ChildCount[v];
                for (int k = 0; k < c; k++)
                {
                    int ch = ChildList[s + k];
                    yield return ch;
                    if ((Flags[ch] & NodeFlags.Directory) != 0 && ChildCount[ch] > 0) stack.Push(ch);
                }
            }
        }

        bool[] _reachable;
        int _reachableVersion = -1;

        /// <summary>True when every entry 0..Count-1 is reachable from the root and none has been deleted.</summary>
        internal bool AllReachable => !_hasDeleted && ReachableCount == Count && (Flags.Lo[Root] & (ushort)NodeFlags.Deleted) == 0;

        /// <summary>Nodes still reachable from the root (deleted subtrees excluded); cached per <see cref="Version"/>.
        /// Lets whole-tree reports scan the arrays in parallel instead of walking the tree.</summary>
        public bool[] Reachable()
        {
            if (_reachable != null && _reachableVersion == Version) return _reachable;
            int version = Version;
            var mark = new bool[Count];
            if (AllReachable)
            {
                for (int i = 0; i < mark.Length; i++) mark[i] = true;
            }
            else if (!_hasDeleted && _dirOrder != null)
            {
                mark[Root] = true;
                var dirOrderBuf = _dirOrder;
                var dirIndex = _dirIndex;
                var dirChildStartBuf = _dirChildStart;
                var dirChildCountBuf = _dirChildCount;
                var childListBuf = ChildList;
                int count = _dirOrderCount;
                if (count < 16384)
                {
                    int* dirOrder = dirOrderBuf.Ptr, dirChildStart = dirChildStartBuf.Ptr, dirChildCount = dirChildCountBuf.Ptr, childList = childListBuf.Ptr;
                    for (int k = 0; k < count; k++)
                    {
                        int ds = dirIndex.DirSlotOf(dirOrder[k]);
                        int s = dirChildStart[ds], end = s + dirChildCount[ds];
                        for (int j = s; j < end; j++) mark[childList[j]] = true;
                    }
                }
                else
                {
                    Parallel.ForEach(Partitioner.Create(0, count, 1 << 14), range =>
                    {
                        int* dirOrder = dirOrderBuf.Ptr, dirChildStart = dirChildStartBuf.Ptr, dirChildCount = dirChildCountBuf.Ptr, childList = childListBuf.Ptr;
                        for (int k = range.Item1; k < range.Item2; k++)
                        {
                            int ds = dirIndex.DirSlotOf(dirOrder[k]);
                            int s = dirChildStart[ds], end = s + dirChildCount[ds];
                            for (int j = s; j < end; j++) mark[childList[j]] = true;
                        }
                    });
                }
            }
            else
            {
                var stack = new Stack<int>();
                stack.Push(Root);
                mark[Root] = true;
                var dirIndex = _dirIndex;
                int* dirChildStart = _dirChildStart.Ptr;
                int* dirChildCount = _dirChildCount.Ptr;
                int* childList = ChildList.Ptr;
                while (stack.Count > 0)
                {
                    int v = stack.Pop(), vs = dirIndex.SlotOf(v);
                    if (vs < 0) continue;
                    int s = dirChildStart[vs], c = dirChildCount[vs];
                    for (int k = 0; k < c; k++)
                    {
                        int ch = childList[s + k];
                        mark[ch] = true;
                        int cs = dirIndex.SlotOf(ch);
                        if (cs >= 0 && dirChildCount[cs] > 0) stack.Push(ch);
                    }
                }
            }
            _reachable = mark;
            _reachableVersion = version;
            return mark;
        }

        /// <summary>Walks down the chain of largest children until a file is found (used for colouring).</summary>
        public int LargestLeaf(int id, int maxDepth = 64)
        {
            int v = id;
            for (int d = 0; d < maxDepth && IsDir(v) && ChildCount[v] > 0; d++) v = ChildList[ChildStart[v]];
            return v;
        }

        // ------------------------------------------------------------------ metric / recent

        public void SortChildren(SizeMetric metric)
        {
            Metric = metric;
            var key = metric == SizeMetric.Logical ? Size : Alloc;
            var keyHi = key.Hi;
            int dirs = DirCount;
            var dirChildCountBuf = _dirChildCount;
            var dirChildStartBuf = _dirChildStart;
            var childListBuf = ChildList;
            if (dirs == 0) { Version++; return; }
            void SortRange(int from, int to)
            {
                uint* keyLo = key.Lo;
                int* dirChildCount = dirChildCountBuf.Ptr;
                int* dirChildStart = dirChildStartBuf.Ptr;
                int* childList = childListBuf.Ptr;
                long[] keys = null;
                int[] items = null;
                for (int d = from; d < to; d++)
                {
                    int c = dirChildCount[d];
                    if (c < 2) continue;
                    int s = dirChildStart[d];
                    if (c <= 3)
                    {
                        int a = childList[s], b = childList[s + 1];
                        if (KeyOf(keyLo, a) < KeyOf(keyLo, b)) { childList[s] = b; childList[s + 1] = a; }
                        if (c == 3)
                        {
                            a = childList[s]; b = childList[s + 2];
                            if (KeyOf(keyLo, a) < KeyOf(keyLo, b)) { childList[s] = b; childList[s + 2] = a; }
                            a = childList[s + 1]; b = childList[s + 2];
                            if (KeyOf(keyLo, a) < KeyOf(keyLo, b)) { childList[s + 1] = b; childList[s + 2] = a; }
                        }
                        continue;
                    }
                    if (c <= 16)
                    {
                        for (int k = 1; k < c; k++)
                        {
                            int ch = childList[s + k];
                            long kv = KeyOf(keyLo, ch);
                            int j = k - 1;
                            while (j >= 0 && KeyOf(keyLo, childList[s + j]) < kv)
                            {
                                childList[s + j + 1] = childList[s + j];
                                j--;
                            }
                            childList[s + j + 1] = ch;
                        }
                        continue;
                    }
                    if (keys == null || keys.Length < c) { keys = new long[Math.Max(64, c)]; items = new int[keys.Length]; }
                    for (int k = 0; k < c; k++)
                    {
                        int ch = childList[s + k];
                        items[k] = ch;
                        keys[k] = -KeyOf(keyLo, ch);
                    }
                    Array.Sort(keys, items, 0, c);
                    childListBuf.CopyFrom(items, 0, s, c);
                }
            }
            if (dirs < 8192) SortRange(0, dirs);
            else Parallel.ForEach(Partitioner.Create(0, dirs, Math.Max(512, dirs / (Environment.ProcessorCount * 4))), range => SortRange(range.Item1, range.Item2));
            Version++;

            long KeyOf(uint* keyLo, int id)
            {
                uint v = keyLo[id];
                if ((v & CompactLongs.HighBit) == 0) return v;
                return (v & CompactLongs.OverflowBit) == 0 ? ((long)(v & CompactLongs.IndexMask) << 12) : keyHi[v & CompactLongs.IndexMask];
            }
        }

        public void ComputeRecent(int days)
        {
            RecentDays = days;
            RecentCutoff = DateTime.UtcNow.AddDays(-days).ToFileTimeUtc();
            long cutoff = RecentCutoff;
            var dirRecent = CompactLongs.Allocate(DirCount);
            var dirIndex = _dirIndex;
            int* dirOrder = _dirOrder.Ptr;
            int* dirChildStart = _dirChildStart.Ptr;
            int* dirChildCount = _dirChildCount.Ptr;
            int* childList = ChildList.Ptr;
            ushort* flagsLo = Flags.Lo;
            long* modified = Modified.Ptr;
            var alloc = Alloc;
            const ushort DeletedBit = (ushort)NodeFlags.Deleted;
            const ushort DirBit = (ushort)NodeFlags.Directory;
            for (int k = _dirOrderCount - 1; k >= 0; k--)
            {
                int v = dirOrder[k], vs = dirIndex.DirSlotOf(v);
                if ((flagsLo[v] & DeletedBit) != 0) continue;
                int c = dirChildCount[vs];
                if (c == 0) continue;
                int s = dirChildStart[vs], end = s + c;
                long sum = 0;
                for (int j = s; j < end; j++)
                {
                    int ch = childList[j];
                    ushort f = flagsLo[ch];
                    if ((f & DeletedBit) != 0) continue;
                    if ((f & DirBit) != 0) sum += dirRecent[dirIndex.DirSlotOf(ch)];
                    else if (modified[ch] >= cutoff) sum += alloc[ch];
                }
                dirRecent[vs] = sum;
            }
            dirRecent.TrimOverflow();
            _dirRecent = dirRecent;
            Recent = new RecentView(this, dirIndex, dirRecent);
            Version++;
        }

        // ------------------------------------------------------------------ mutation

        /// <summary>Removes a node (after it was deleted from disk) and subtracts its totals from all ancestors.</summary>
        public void Remove(int id)
        {
            _fullIndex?.Remove(id);
            if (id == Root || id < 0 || (Flags.Lo[id] & (ushort)NodeFlags.Deleted) != 0) return;
            if (_fullIndex == null) LiveSession?.Edited(GetPath(id), true);
            int p = Parent[id];
            if (p < 0) return;
            if (Mft != null) (Touched ??= new List<int>()).Add(id);
            int ps = _dirIndex.DirSlotOf(p);
            int s = _dirChildStart[ps], c = _dirChildCount[ps];
            int* cl = ChildList.Ptr;
            for (int k = 0; k < c; k++)
            {
                if (cl[s + k] != id) continue;
                int tail = c - k - 1;
                if (tail > 0)
                    Buffer.MemoryCopy(cl + s + k + 1, cl + s + k, (long)tail * sizeof(int), (long)tail * sizeof(int));
                _dirChildCount[ps] = c - 1;
                break;
            }
            int ids = _dirIndex.SlotOf(id);
            bool dir = ids >= 0;
            long dSize = Size[id], dAlloc = Alloc[id], dRecent = Recent[id];
            int dFiles = dir ? _dirFiles[ids] : 1;
            int dDirs = dir ? _dirDirs[ids] + 1 : 0;
            for (int a = p; a >= 0; a = Parent[a])
            {
                Size[a] -= dSize;
                Alloc[a] -= dAlloc;
                int aSlot = _dirIndex.SlotOf(a);
                if (aSlot >= 0)
                {
                    _dirRecent[aSlot] -= dRecent;
                    _dirFiles[aSlot] -= dFiles;
                    _dirDirs[aSlot] -= dDirs;
                }
                if (a == Root) break;
            }
            Flags[id] |= NodeFlags.Deleted;
            _hasDeleted = true;
            Resort(p);
            Version++;
        }

        /// <summary>
        /// After the sizes of <paramref name="from"/> and the folders it is in changed: each of them moved to where it now
        /// belongs among its siblings, largest first, as <see cref="SortChildren"/> would have put it. The charts stop
        /// at the first child too small to draw, so a folder emptied by a delete (or a copy made a hard link of size
        /// zero) left in front of larger ones hid them.
        /// </summary>
        void Resort(int from)
        {
            var key = MetricArray;
            for (int v = from; v >= 0 && v != Root; v = Parent[v]) Reposition(v, key);
        }

        /// <summary>Moves <paramref name="v"/> to its place by size among its siblings (the others being in order).</summary>
        void Reposition(int v, CompactLongs key)
        {
            int p = Parent[v];
            if (p < 0) return;
            int ps = _dirIndex.SlotOf(p);
            if (ps < 0) return;
            int s = _dirChildStart[ps], c = _dirChildCount[ps], k = -1;
            int* cl = ChildList.Ptr;
            for (int i = 0; i < c; i++)
                if (cl[s + i] == v) { k = i; break; }
            if (k < 0) return;
            long size = key[v];
            while (k + 1 < c && key[cl[s + k + 1]] > size) { cl[s + k] = cl[s + k + 1]; k++; }
            while (k > 0 && key[cl[s + k - 1]] < size) { cl[s + k] = cl[s + k - 1]; k--; }
            cl[s + k] = v;
        }

        /// <summary>
        /// What <see cref="Remove"/> does for each of <paramref name="ids"/>, with each folder's list of children gone
        /// through once and each folder's totals carried up once, however many of its entries go: removing them one by
        /// one searched and shifted the folder's list every time, which for a folder of 100,000 selected files is
        /// billions of steps. None of <paramref name="ids"/> may lie inside another (the caller leaves those out, as
        /// deleting a folder takes what is inside it along).
        /// </summary>
        public void RemoveMany(IList<int> ids)
        {
            _fullIndex?.RemoveMany(ids);
            if (ids.Count == 0) return;
            var gone = new HashSet<int>();
            var totals = new Dictionary<int, Totals>();     // per folder: what its removed children held
            foreach (int id in ids)
            {
                if (id == Root || id < 0 || (Flags.Lo[id] & (ushort)NodeFlags.Deleted) != 0) continue;
                if (_fullIndex == null) LiveSession?.Edited(GetPath(id), true);
                int p = Parent[id];
                if (p < 0) continue;
                if (Mft != null) (Touched ??= new List<int>()).Add(id);
                int idSlot = _dirIndex.SlotOf(id);
                bool dir = idSlot >= 0;
                totals.TryGetValue(p, out var d);
                d.Size += Size[id];
                d.Alloc += Alloc[id];
                d.Recent += Recent[id];
                d.Files += dir ? _dirFiles[idSlot] : 1;
                d.Dirs += dir ? _dirDirs[idSlot] + 1 : 0;
                totals[p] = d;
                Flags[id] |= NodeFlags.Deleted;
                _hasDeleted = true;
                gone.Add(id);
            }
            int* cl = ChildList.Ptr;
            foreach (var kv in totals)
            {
                int p = kv.Key, ps = _dirIndex.DirSlotOf(p);
                int s = _dirChildStart[ps], c = _dirChildCount[ps], kept = 0;
                for (int k = 0; k < c; k++)
                {
                    int ch = cl[s + k];
                    if (!gone.Contains(ch)) cl[s + kept++] = ch;
                }
                _dirChildCount[ps] = kept;
                var d = kv.Value;
                for (int a = p; a >= 0; a = Parent[a])
                {
                    Size[a] -= d.Size;
                    Alloc[a] -= d.Alloc;
                    int aSlot = _dirIndex.SlotOf(a);
                    if (aSlot >= 0)
                    {
                        _dirRecent[aSlot] -= d.Recent;
                        _dirFiles[aSlot] -= (int)d.Files;
                        _dirDirs[aSlot] -= (int)d.Dirs;
                    }
                    if (a == Root) break;
                }
            }
            var changed = new Dictionary<int, List<int>>();
            var seen = new HashSet<int>();
            foreach (int p in totals.Keys)
                for (int v = p; v >= 0 && v != Root && seen.Add(v); v = Parent[v])
                {
                    int q = Parent[v];
                    if (q < 0) break;
                    if (!changed.TryGetValue(q, out var list)) changed[q] = list = new List<int>(1);
                    list.Add(v);
                }
            var key = MetricArray;
            foreach (var kv in changed)
            {
                if (kv.Value.Count == 1) { Reposition(kv.Value[0], key); continue; }
                int qs = _dirIndex.DirSlotOf(kv.Key);
                int s = _dirChildStart[qs], c = _dirChildCount[qs];
                if (c < 2) continue;
                var keys = new long[c];
                var items = new int[c];
                for (int k = 0; k < c; k++)
                {
                    int ch = cl[s + k];
                    items[k] = ch;
                    keys[k] = -key[ch];
                }
                Array.Sort(keys, items, 0, c);
                ChildList.CopyFrom(items, 0, s, c);
            }
            Version++;
        }

        struct Totals
        {
            public long Size, Alloc, Recent, Files, Dirs;
        }

        /// <summary>Applies a size change to a file (e.g. after compressing or hard-linking it).</summary>
        public void AdjustFile(int id, long newSize, long newAlloc)
        {
            _fullIndex?.AdjustFile(id, newSize, newAlloc);
            if (_fullIndex == null) LiveSession?.Edited(GetPath(id), false, newSize, newAlloc);
            if (Mft != null) (Touched ??= new List<int>()).Add(id);
            long dS = newSize - Size[id], dA = newAlloc - Alloc[id];
            long dR = Modified[id] >= RecentCutoff ? dA : 0;
            for (int a = id; a >= 0; a = Parent[a])
            {
                Size[a] += dS;
                Alloc[a] += dA;
                int aSlot = _dirIndex.SlotOf(a);
                if (aSlot >= 0) _dirRecent[aSlot] += dR;
                if (a == Root) break;
            }
            Resort(id);
            Version++;
        }
    }
}
