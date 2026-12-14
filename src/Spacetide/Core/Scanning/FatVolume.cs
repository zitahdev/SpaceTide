using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;

namespace Spacetide.Core.Scanning
{
    /// <summary>
    /// The directory tree of a FAT12/16/32 or exFAT volume, read from its sectors - the "Fast scan" of those file
    /// systems, as the Master File Table is NTFS's.  FAT keeps no table of every file: each folder's entries are in
    /// that folder's own clusters, wherever they lie, and the sizes and times are in the entries.  So the reader goes
    /// folder by folder too, but it reads the clusters itself - a level of folders at a time, each folder's first 4 KB
    /// first, in the order they lie on the disk and several reads at once - instead of asking Windows to open each
    /// folder, which is where a standard scan of a USB stick or an SD card spends its time.
    /// <para>The reading is behind <see cref="ReadAt"/>, so the fixtures read made-up images from memory and the scan
    /// reads the drive.  Anything that does not add up - a boot sector that is not FAT, a chain that leaves the volume
    /// or loops, a folder reached twice - throws <see cref="FatException"/>, and the scan reads that drive the
    /// standard way instead.  Nothing is ever written.</para>
    /// </summary>
    public sealed unsafe class FatVolume
    {
        public enum Kind { Fat12, Fat16, Fat32, ExFat }

        /// <summary>Fills <paramref name="buffer"/>[0..count) with the volume's bytes from <paramref name="offset"/>
        /// (offset and count are whole sectors).</summary>
        public delegate void ReadAt(long offset, byte[] buffer, int count);

        /// <summary>One file or folder, in the order read: folders before what is in them.  The root is entry 0, its
        /// own parent -1.</summary>
        public struct Entry
        {
            public int Parent;
            public string Name;
            public long Size;          // bytes (a folder: 0)
            public long Allocated;     // whole clusters
            public long Modified;      // FILETIME, UTC
            public long Created;       // FILETIME, UTC (0 when the file system keeps none)
            public int Attributes;     // FILE_ATTRIBUTE_*: 1 read-only, 2 hidden, 4 system, 0x10 directory, 0x20 archive
            public bool IsDirectory => (Attributes & 0x10) != 0;
        }

        public Kind Type { get; private set; }
        public int BytesPerSector { get; private set; }
        public int ClusterSize { get; private set; }
        public long ClusterCount { get; private set; }
        public long TotalBytes { get; private set; }
        /// <summary>Entry sets that did not add up (a checksum, a name cut short) and were left out.</summary>
        public int Damaged => _damaged;
        int _damaged;
        /// <summary>Bytes read from the volume, and in how many reads.</summary>
        public long BytesRead => Interlocked.Read(ref _bytesRead);
        public int Reads => Volatile.Read(ref _reads);
        long _bytesRead;
        int _reads;
        /// <summary>The files' allocated bytes found so far (for the progress of a scan).</summary>
        public long AllocatedSoFar => Interlocked.Read(ref _allocatedSoFar);
        long _allocatedSoFar;

        readonly ReadAt _read;
        long _fatOffset;            // bytes
        long _fatBytes;
        long _dataOffset;           // bytes: where cluster 2 starts
        long _rootOffset, _rootBytes;   // FAT12/16: the fixed root folder
        uint _rootCluster;          // FAT32, exFAT
        readonly Dictionary<long, byte[]> _fatPages = new Dictionary<long, byte[]>();
        const int FatPage = 64 * 1024;
        long _lastPage = -1;        // the piece of the table asked last, without looking it up again (a link is four bytes of one piece)
        byte[] _lastBytes;
        readonly TimeSpan _bias;    // the time zone's offset now: FAT stores local time, and Windows turns it into UTC with the offset of today

        FatVolume(ReadAt read)
        {
            _read = read;
            _bias = TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow);
        }

        /// <summary>The volume's layout from its boot sector, or null with the reason when it is not FAT or exFAT.</summary>
        public static FatVolume Open(ReadAt read, out string why)
        {
            var v = new FatVolume(read);
            var boot = new byte[512];
            read(0, boot, 512);
            why = v.ParseBoot(boot);
            return why == null ? v : null;
        }

        string ParseBoot(byte[] b)
        {
            if (b[510] != 0x55 || b[511] != 0xAA) return "no boot sector signature";
            if (Encoding.ASCII.GetString(b, 3, 8) == "EXFAT   ")
            {
                int sectorShift = b[108], clusterShift = b[109];
                if (sectorShift < 9 || sectorShift > 12 || clusterShift > 25 - sectorShift) return "exFAT sizes out of range";
                Type = Kind.ExFat;
                BytesPerSector = 1 << sectorShift;
                ClusterSize = BytesPerSector << clusterShift;
                _fatOffset = (long)U32(b, 80) * BytesPerSector;
                _fatBytes = (long)U32(b, 84) * BytesPerSector;
                // with two tables (TexFAT), the volume flags say which one is in use
                if ((U16(b, 106) & 1) != 0)
                {
                    if (b[110] < 2) return "exFAT: the second allocation table is marked active, but there is only one";
                    _fatOffset += _fatBytes;
                }
                _dataOffset = (long)U32(b, 88) * BytesPerSector;
                ClusterCount = U32(b, 92);
                _rootCluster = U32(b, 96);
                TotalBytes = (long)U64(b, 72) * BytesPerSector;
                if (ClusterCount < 1 || _rootCluster < 2 || _rootCluster >= ClusterCount + 2) return "exFAT root folder out of range";
                return null;
            }
            int bps = U16(b, 11), spc = b[13], reserved = U16(b, 14), fats = b[16], rootEntries = U16(b, 17);
            long total = U16(b, 19) != 0 ? U16(b, 19) : U32(b, 32);
            long fatSectors = U16(b, 22) != 0 ? U16(b, 22) : U32(b, 36);
            if (bps < 512 || bps > 4096 || (bps & (bps - 1)) != 0) return "not FAT: sector size";
            if (spc == 0 || (spc & (spc - 1)) != 0 || reserved == 0 || fats == 0 || fats > 4 || fatSectors == 0 || total == 0) return "not FAT: layout";
            BytesPerSector = bps;
            ClusterSize = bps * spc;
            long rootSectors = (rootEntries * 32L + bps - 1) / bps;
            long dataStart = reserved + fats * fatSectors + rootSectors;
            if (dataStart >= total) return "not FAT: no room for data";
            ClusterCount = (total - dataStart) / spc;
            // the type is decided by the number of clusters alone, as Microsoft's specification says
            Type = ClusterCount < 4085 ? Kind.Fat12 : ClusterCount < 65525 ? Kind.Fat16 : Kind.Fat32;
            _fatOffset = (long)reserved * bps;
            _fatBytes = fatSectors * bps;
            _dataOffset = dataStart * bps;
            TotalBytes = total * bps;
            if (Type == Kind.Fat32)
            {
                if (rootEntries != 0) return "FAT32 with a fixed root folder";
                _rootCluster = U32(b, 44);
                if (_rootCluster < 2 || _rootCluster >= ClusterCount + 2) return "FAT32 root folder out of range";
                // the tables are normally kept the same; with mirroring off, the flags name the one in use
                int ext = U16(b, 40);
                if ((ext & 0x80) != 0)
                {
                    int active = ext & 0x0F;
                    if (active >= fats) return "FAT32: the active allocation table is not there";
                    _fatOffset += active * _fatBytes;
                }
            }
            else
            {
                if (rootEntries == 0) return "FAT12/16 without a root folder";
                _rootOffset = (reserved + fats * fatSectors) * (long)bps;
                _rootBytes = rootEntries * 32L;
            }
            // the table must have an entry for every cluster: 1.5, 2 or 4 bytes each
            long needed = Type == Kind.Fat12 ? ((ClusterCount + 2) * 3 + 1) / 2 : (ClusterCount + 2) * (Type == Kind.Fat16 ? 2 : 4);
            if (_fatBytes < needed) return "the allocation table is too small for the clusters";
            return null;
        }

        // ------------------------------------------------------------------ the allocation table

        /// <summary>The next cluster of a chain; 0 at its end.  Throws on a free, bad or out-of-range link.</summary>
        uint Next(uint cluster)
        {
            uint v;
            switch (Type)
            {
                case Kind.Fat12:
                {
                    long at = cluster + cluster / 2;
                    int raw = FatByte(at) | FatByte(at + 1) << 8;
                    v = (uint)((cluster & 1) != 0 ? raw >> 4 : raw & 0xFFF);
                    if (v >= 0xFF8) return 0;
                    if (v == 0xFF7) throw new FatException("a folder runs into a bad cluster");
                    break;
                }
                case Kind.Fat16:
                    v = (uint)(FatByte(cluster * 2L) | FatByte(cluster * 2L + 1) << 8);
                    if (v >= 0xFFF8) return 0;
                    if (v == 0xFFF7) throw new FatException("a folder runs into a bad cluster");
                    break;
                case Kind.Fat32:
                    v = FatU32(cluster * 4L) & 0x0FFFFFFF;
                    if (v >= 0x0FFFFFF8) return 0;
                    if (v == 0x0FFFFFF7) throw new FatException("a folder runs into a bad cluster");
                    break;
                default:
                    v = FatU32(cluster * 4L);
                    if (v == 0xFFFFFFFF) return 0;
                    if (v == 0xFFFFFFF7) throw new FatException("a folder runs into a bad cluster");
                    break;
            }
            if (v < 2 || v >= ClusterCount + 2) throw new FatException($"a cluster chain leaves the volume ({cluster} -> {v})");
            return v;
        }

        int FatByte(long at)
        {
            if (at < 0 || at >= _fatBytes) throw new FatException("a cluster outside the allocation table");
            long page = at / FatPage;
            if (page != _lastPage)
            {
                // not fetched ahead (FetchFat): a later link of a chain, or the root's
                if (!_fatPages.TryGetValue(page, out var bytes))
                {
                    long start = page * FatPage;
                    int n = (int)Math.Min(FatPage, _fatBytes - start);
                    n = (n + BytesPerSector - 1) / BytesPerSector * BytesPerSector;
                    bytes = new byte[n];
                    Read(_fatOffset + start, bytes, n);
                    _fatPages[page] = bytes;
                }
                _lastPage = page;
                _lastBytes = bytes;
            }
            return _lastBytes[at - page * FatPage];
        }

        uint FatU32(long at) => (uint)(FatByte(at) | FatByte(at + 1) << 8 | FatByte(at + 2) << 16 | FatByte(at + 3) << 24);

        /// <summary>
        /// Before the chains of a level of folders are followed: the pieces of the allocation table their first links
        /// are in, fetched as the folders themselves are - in the order they lie, pieces that touch (or lie closer
        /// than <see cref="MergeGap"/>) in one read, up to <see cref="Parallelism"/> reads at once.  Following the
        /// chains brings the same pieces, but one read after the other, each on its own.  (FAT12 and FAT16 tables are
        /// a read or two as they are.)
        /// </summary>
        void FetchFat(List<(int Index, uint First, long Length, bool Contiguous)> level, CancellationToken ct)
        {
            if (Type == Kind.Fat12 || Type == Kind.Fat16) return;
            var pages = new List<long>();
            foreach (var d in level)
            {
                // (exFAT writes no chain for a folder in one piece; a first cluster off the table is refused when its chain is followed)
                if (d.First < 2 || d.Contiguous || d.First * 4L >= _fatBytes) continue;
                long page = d.First * 4L / FatPage;
                if (!_fatPages.ContainsKey(page)) pages.Add(page);
            }
            if (pages.Count == 0) return;
            pages.Sort();
            var spans = new List<(long Page, int Pages)>();
            foreach (long page in pages)
            {
                if (spans.Count > 0)
                {
                    var s = spans[spans.Count - 1];
                    if (page < s.Page + s.Pages) continue;   // two folders' links in one piece
                    if ((page - (s.Page + s.Pages)) * FatPage <= MergeGap && (page + 1 - s.Page) * FatPage <= MaxSpan)
                    {
                        spans[spans.Count - 1] = (s.Page, (int)(page + 1 - s.Page));
                        continue;
                    }
                }
                spans.Add((page, 1));
            }
            var read = new byte[spans.Count][];
            void ReadSpan(int k)
            {
                long start = spans[k].Page * FatPage;
                int n = (int)Math.Min((long)spans[k].Pages * FatPage, _fatBytes - start);
                n = (n + BytesPerSector - 1) / BytesPerSector * BytesPerSector;
                read[k] = new byte[n];
                Read(_fatOffset + start, read[k], n);
            }
            if (Parallelism > 1 && spans.Count > 1)
                System.Threading.Tasks.Parallel.For(0, spans.Count, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = ct }, ReadSpan);
            else
                for (int k = 0; k < spans.Count; k++) { ct.ThrowIfCancellationRequested(); ReadSpan(k); }
            // kept piece by piece, as the pieces read one at a time are (a piece already there stays)
            for (int k = 0; k < spans.Count; k++)
                for (int at = 0; at < read[k].Length; at += FatPage)
                {
                    long page = spans[k].Page + at / FatPage;
                    if (_fatPages.ContainsKey(page)) continue;
                    var piece = new byte[Math.Min(FatPage, read[k].Length - at)];
                    Buffer.BlockCopy(read[k], at, piece, 0, piece.Length);
                    _fatPages[page] = piece;
                }
        }

        void Read(long offset, byte[] buffer, int count)
        {
#if TESTS
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
            _read(offset, buffer, count);
#if TESTS
            Interlocked.Add(ref ReaderTicks, System.Diagnostics.Stopwatch.GetTimestamp() - started);
#endif
            Interlocked.Add(ref _bytesRead, count);
            Interlocked.Increment(ref _reads);
        }

#if TESTS
        /// <summary>The developer copy's benchmark: Stopwatch ticks spent inside the reader (all threads added up), and
        /// taking the folders' entries apart.</summary>
        internal long ReaderTicks, ParseTicks;
#endif

        /// <summary>How many reads of one level of folders may be under way at once: 1 for a spinning disk (reads in
        /// order), more for flash and SSDs, which answer several at a time.  The reader must allow it (ReadAt from
        /// several threads at once).</summary>
        public int Parallelism { get; set; } = 1;

        /// <summary>Folders lying closer together than this are read in one go, the bytes between them included (0: only
        /// pieces that touch). One larger read costs less than two small ones on a slow device, more on a fast one.</summary>
        public int MergeGap { get; set; } = 0;

        const int MaxSpan = 8 << 20;

        long ClusterOffset(uint cluster) => _dataOffset + (long)(cluster - 2) * ClusterSize;

        /// <summary>Inline first cluster run plus optional overflow list (99%+ of folders are a single run).</summary>
        struct FolderRuns
        {
            public uint FirstStart;
            public int FirstCount;
            public List<(uint Start, int Count)> Extra;
        }

        /// <summary>A folder's contents: its clusters in chain order, read in runs of neighbours (one read per run).</summary>
        byte[] ReadChain(uint first, long knownLength, bool contiguous, HashSet<uint> seen)
        {
            var runs = Runs(first, knownLength, contiguous, seen, out long bytes);
            var data = new byte[bytes];
            if (runs.Extra == null)
            {
                Read(ClusterOffset(runs.FirstStart), data, runs.FirstCount * ClusterSize);
                return data;
            }
            long at = 0;
            int n0 = runs.FirstCount * ClusterSize;
            var part0 = new byte[n0];
            Read(ClusterOffset(runs.FirstStart), part0, n0);
            Buffer.BlockCopy(part0, 0, data, 0, n0);
            at += n0;
            foreach (var r in runs.Extra)
            {
                int n = r.Count * ClusterSize;
                var part = new byte[n];
                Read(ClusterOffset(r.Start), part, n);
                Buffer.BlockCopy(part, 0, data, (int)at, n);
                at += n;
            }
            return data;
        }

        /// <summary>
        /// The contents of one level of folders, in the order of <paramref name="level"/>, as far as each folder goes:
        /// first the first <see cref="HeadBytes"/> of every folder (most folders end there - a folder of a few files
        /// fills a few hundred bytes of a cluster that may be 128 KB), then, round by round, more of those that did
        /// not (<see cref="ReadOnTo"/>).  The pieces of each round are read in the order they lie on the drive,
        /// neighbours closer than <see cref="MergeGap"/> in one read, and up to <see cref="Parallelism"/> reads at
        /// once.  Null for a folder with no cluster (empty).
        /// </summary>
        byte[][] ReadLevel(List<(int Index, uint First, long Length, bool Contiguous)> level, HashSet<uint> seen, CancellationToken ct)
        {
            int n = level.Count;
            var data = new byte[n][];
            var runs = new FolderRuns[n];
            var total = new long[n];
            FetchFat(level, ct);
            // memory for the heads only: a level of 10,000 folders of 128 KB clusters would otherwise take over a GB
            // before a byte is read; each buffer is as long as what was read into it, which the parsers go by
            for (int i = 0; i < n; i++)
            {
                var d = level[i];
                if (d.First == 0) continue;
                runs[i] = Runs(d.First, d.Length, d.Contiguous, seen, out total[i]);
                data[i] = new byte[Math.Min(total[i], HeadBytes)];
            }
            var want = new List<(int Folder, long From, long To)>(n);
            for (int i = 0; i < n; i++)
                if (data[i] != null) want.Add((i, 0, data[i].Length));
            while (want.Count > 0)
            {
                ReadRanges(want, runs, data, ct);
                // the folders whose end is not in what was read: more of them, into a buffer that long
                var more = new List<(int Folder, long From, long To)>();
                foreach (var w in want)
                {
                    int f = w.Folder;
                    long have = data[f].Length;
                    if (have >= total[f] || EndsWithin(data[f], w.From, have)) continue;
                    long to = ReadOnTo(have, total[f]);
                    var longer = new byte[to];
                    Buffer.BlockCopy(data[f], 0, longer, 0, (int)have);
                    data[f] = longer;
                    more.Add((f, have, to));
                }
                want = more;
            }
            return data;
        }

        /// <summary>How much of a folder is read first: a page, a multiple of every sector size.</summary>
        public const int HeadBytes = 4096;

        /// <summary>
        /// How far to read on in a folder of <paramref name="total"/> bytes that did not end within the
        /// <paramref name="have"/> read so far.  A folder gets a cluster only when it needs one and never gives one
        /// back, so all its clusters but the last are full: those are read in one go.  Where in the last one it ends
        /// nobody knows - and with exFAT's 128 KB clusters (and larger) the rest of a folder of 60 files is 124 KB of
        /// nothing.  So the last cluster is read in steps, each eight times as far as the one before, as long as
        /// stopping early could save three reads' worth of bytes; what a read is worth is the device's
        /// <see cref="MergeGap"/>, and at least 32 KB.
        /// </summary>
        long ReadOnTo(long have, long total)
        {
            long worth = Math.Max(32 << 10, MergeGap);
            long last = Math.Max(0, total - ClusterSize);                 // where the last cluster starts
            long to = last + Math.Max((Math.Max(have, last) - last) * 8, worth);
            return total - to >= 3 * worth ? to : total;
        }

        /// <summary>Whether the folder's entries end (an entry whose first byte is 0, in FAT and exFAT alike) within
        /// <paramref name="d"/>[<paramref name="from"/>..<paramref name="upTo"/>) - the bytes just read.</summary>
        static bool EndsWithin(byte[] d, long from, long upTo)
        {
            fixed (byte* p = d)
                for (long at = from; at + 32 <= upTo; at += 32)
                    if (p[at] == 0) return true;
            return false;
        }

        /// <summary>Reads byte ranges of folders (positions within each folder) into <paramref name="data"/>: each range
        /// split over the folder's runs of clusters, the pieces sorted by where they lie, neighbours merged, read at
        /// once as far as <see cref="Parallelism"/> allows.</summary>
        void ReadRanges(List<(int Folder, long From, long To)> ranges, FolderRuns[] runs, byte[][] data, CancellationToken ct)
        {
            var pieces = new List<(long Offset, int Length, int Folder, int At)>(ranges.Count);
            foreach (var w in ranges)
            {
                ref var fr = ref runs[w.Folder];
                long runBytes = (long)fr.FirstCount * ClusterSize;
                long from = Math.Max(w.From, 0), to = Math.Min(w.To, runBytes);
                if (from < to) pieces.Add((ClusterOffset(fr.FirstStart) + from, (int)(to - from), w.Folder, (int)from));
                if (runBytes >= w.To || fr.Extra == null) continue;
                long logical = runBytes;
                foreach (var r in fr.Extra)
                {
                    runBytes = (long)r.Count * ClusterSize;
                    from = Math.Max(w.From, logical);
                    to = Math.Min(w.To, logical + runBytes);
                    if (from < to) pieces.Add((ClusterOffset(r.Start) + (from - logical), (int)(to - from), w.Folder, (int)from));
                    logical += runBytes;
                    if (logical >= w.To) break;
                }
            }
            pieces.Sort((a, b) => a.Offset.CompareTo(b.Offset));
            var spans = new List<(long Offset, long Length, int First, int Count)>();
            for (int p = 0; p < pieces.Count; p++)
            {
                var x = pieces[p];
                if (spans.Count > 0)
                {
                    var s = spans[spans.Count - 1];
                    long end = s.Offset + s.Length;
                    if (x.Offset >= end && x.Offset - end <= MergeGap && x.Offset + x.Length - s.Offset <= MaxSpan)
                    {
                        spans[spans.Count - 1] = (s.Offset, x.Offset + x.Length - s.Offset, s.First, s.Count + 1);
                        continue;
                    }
                }
                spans.Add((x.Offset, x.Length, p, 1));
            }
            // A read that is the whole of one folder's buffer goes straight into it; any other into a buffer the thread
            // keeps from read to read, and its pieces are copied out (a buffer made for every read was most of the
            // memory a scan went through: 1 GB for 20,000 folders read as from a spinning disk).
            byte[] ReadSpan(int k, byte[] scratch)
            {
                var s = spans[k];
                var only = pieces[s.First];
                if (s.Count == 1 && only.At == 0 && only.Length == data[only.Folder].Length)
                {
                    Read(s.Offset, data[only.Folder], only.Length);
                    return scratch;
                }
                if (scratch == null || scratch.Length < s.Length) scratch = new byte[Math.Max(s.Length, 64 << 10)];
                Read(s.Offset, scratch, (int)s.Length);
                for (int p = s.First; p < s.First + s.Count; p++)
                {
                    var x = pieces[p];
                    Buffer.BlockCopy(scratch, (int)(x.Offset - s.Offset), data[x.Folder], x.At, x.Length);
                }
                return scratch;
            }
            if (Parallelism > 1 && spans.Count > 1)
                System.Threading.Tasks.Parallel.For(0, spans.Count, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = ct },
                    () => (byte[])null, (k, state, scratch) => ReadSpan(k, scratch), scratch => { });
            else
            {
                byte[] scratch = null;
                for (int k = 0; k < spans.Count; k++) { ct.ThrowIfCancellationRequested(); scratch = ReadSpan(k, scratch); }
            }
        }

        /// <summary>Where a folder's clusters are, in chain order, joined into runs of neighbours; checked for loops,
        /// for leaving the volume and for clusters another folder has.</summary>
        FolderRuns Runs(uint first, long knownLength, bool contiguous, HashSet<uint> seen, out long bytes)
        {
            FolderRuns result = default;
            long clusters = 0;
            if (contiguous)
            {
                // exFAT's "no FAT chain": the clusters follow each other for the whole length
                long n = Math.Max(1, (knownLength + ClusterSize - 1) / ClusterSize);
                if (first < 2 || first + n > ClusterCount + 2) throw new FatException("a folder lies outside the volume");
                result.FirstStart = first;
                result.FirstCount = (int)n;
                clusters = n;
            }
            else
            {
                uint c = first;
                while (c != 0)
                {
                    if (++clusters > ClusterCount) throw new FatException("a cluster chain loops");
                    if (result.FirstCount == 0) { result.FirstStart = c; result.FirstCount = 1; }
                    else if (result.Extra == null && result.FirstStart + result.FirstCount == c) result.FirstCount++;
                    else
                    {
                        if (result.Extra == null) result.Extra = new List<(uint Start, int Count)>(2);
                        int last = result.Extra.Count - 1;
                        if (last >= 0 && result.Extra[last].Start + result.Extra[last].Count == c)
                            result.Extra[last] = (result.Extra[last].Start, result.Extra[last].Count + 1);
                        else result.Extra.Add((c, 1));
                    }
                    c = Next(c);
                }
            }
            // a folder reached twice (two entries sharing clusters, or a loop through ".") would be counted twice
            for (uint i = 0; i < result.FirstCount; i++)
                if (!seen.Add(result.FirstStart + i)) throw new FatException("two folders share a cluster");
            if (result.Extra != null)
                foreach (var r in result.Extra)
                    for (uint i = 0; i < r.Count; i++)
                        if (!seen.Add(r.Start + i)) throw new FatException("two folders share a cluster");
            bytes = clusters * ClusterSize;
            if (bytes > 256L << 20) throw new FatException("a folder larger than 256 MB");
            return result;
        }

        // ------------------------------------------------------------------ the tree

        /// <summary>
        /// Every file and folder of the volume, or of the folder <paramref name="under"/> it ("Photos\2024"; empty for
        /// all), folders before their contents.  Folders are read in the order their first cluster lies on the disk,
        /// one level at a time, so a slow device reads forward rather than back and forth.  A folder is found by
        /// reading only the folders on the way to it.
        /// </summary>
        public List<Entry> ReadTree(string under, CancellationToken ct, Action<int, int> progress = null,
            Action<List<Entry>> onRootListed = null)
        {
            var seen = new HashSet<uint>();
            // where the folder to read lies: (first cluster, length for exFAT folders in one piece, in one piece?);
            // FAT12/16's root is a fixed region (first cluster 0)
            var start = (First: Type == Kind.Fat12 || Type == Kind.Fat16 ? 0u : _rootCluster, Length: 0L, Contiguous: false);
            foreach (string part in (under ?? "").Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                ct.ThrowIfCancellationRequested();
                var inside = new Parser(new List<Entry>(), new List<(int Index, uint First, long Length, bool Contiguous)>());
                ParseFolder(start, new HashSet<uint>(), 0, inside);
                Count(inside);
                var dirs = inside.Folders;
                int k = dirs.FindIndex(d => string.Equals(inside.List[d.Index].Name, part, StringComparison.OrdinalIgnoreCase));
                if (k < 0) throw new FatException("no folder " + part + " on the volume");
                start = (dirs[k].First, dirs[k].Length, dirs[k].Contiguous);
                if (start.First == 0) return new List<Entry> { new Entry { Parent = -1, Name = "", Attributes = 0x10 } };   // an empty folder
            }

            var list = new List<Entry> { new Entry { Parent = -1, Name = "", Attributes = 0x10 } };
            var level = new List<(int Index, uint First, long Length, bool Contiguous)>();
            var parser = new Parser(list, level);
            int folders = 1;
            ParseFolder(start, seen, 0, parser);
            Count(parser);
            onRootListed?.Invoke(list);
            progress?.Invoke(list.Count, folders);
            while (level.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                level.Sort((a, b) => a.First.CompareTo(b.First));
                var next = new List<(int, uint, long, bool)>();
                var contents = ReadLevel(level, seen, ct);
#if TESTS
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                parser.Folders = next;
                for (int i = 0; i < level.Count; i++)
                {
                    var bytes = contents[i];
                    if (bytes == null) continue;   // an empty folder (FAT gives it no cluster)
                    if (onRootListed == null) Parse(bytes, bytes.Length, level[i], parser);
                    else lock (list) Parse(bytes, bytes.Length, level[i], parser);
                    Count(parser);
                    folders++;
                    progress?.Invoke(list.Count, folders);
                }
#if TESTS
                ParseTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started;
#endif
                level = next;
            }
            return list;
        }

        /// <summary>What a parser found since it was last counted goes to the volume's totals.</summary>
        void Count(Parser p)
        {
            if (p.Allocated != 0) Interlocked.Add(ref _allocatedSoFar, p.Allocated);
            if (p.Damaged != 0) Interlocked.Add(ref _damaged, p.Damaged);
            p.Allocated = 0;
            p.Damaged = 0;
        }

        /// <summary>
        /// Where the entries of folders go as they are taken apart, and what that work keeps from one entry to the
        /// next - so that a file costs one new object, its name, and nothing else.
        /// </summary>
        sealed class Parser
        {
            public readonly List<Entry> List;
            public List<(int Index, uint First, long Length, bool Contiguous)> Folders;
            /// <summary>Found since last counted (<see cref="Count"/>): entry sets left out, and the files' whole clusters.</summary>
            public int Damaged;
            public long Allocated;
            /// <summary>A name being put together: FAT's long names come in up to 20 parts of 13 letters, exFAT's have up to 255.</summary>
            public readonly char[] Name = new char[260];
            // the last date turned into the ticks of its midnight: a folder's files share a few dates
            int _date = -1;
            long _midnight;

            public Parser(List<Entry> list, List<(int Index, uint First, long Length, bool Contiguous)> folders)
            {
                List = list;
                Folders = folders;
            }

            /// <summary>The ticks of midnight of a day as FAT and exFAT write it (the year from 1980, month, day); -1 when
            /// there is no such day.</summary>
            public long Midnight(int y, int m, int dd)
            {
                int date = y << 9 | m << 5 | dd;
                if (date == _date) return _midnight;
                _date = date;
                return _midnight = m < 1 || m > 12 || dd < 1 || dd > DateTime.DaysInMonth(y, m) ? -1 : new DateTime(y, m, dd).Ticks;
            }
        }

        /// <summary>One folder's bytes, as far as they were read, into the parser's list.</summary>
        void Parse(byte[] bytes, int length, (int Index, uint First, long Length, bool Contiguous) folder, Parser into)
        {
            if (Type == Kind.ExFat) ParseExFat(bytes, folder.Contiguous ? (int)Math.Min(folder.Length, length) : length, folder.Index, into);
            else ParseFat(bytes, length, folder.Index, into);
        }

#if TESTS   // the developer copy only: tests and checks use it
        /// <summary>Every file and folder of the volume.</summary>
        public List<Entry> ReadTree(CancellationToken ct, Action<int, int> progress = null) => ReadTree("", ct, progress);
#endif

        /// <summary>One folder, read whole, into the parser's list (its sub folders into the parser's folders).</summary>
        void ParseFolder((uint First, long Length, bool Contiguous) at, HashSet<uint> seen, int parent, Parser into)
        {
            if (at.First == 0)
            {
                if (Type != Kind.Fat12 && Type != Kind.Fat16) throw new FatException("the root folder has no cluster");
                var fixedRoot = new byte[(_rootBytes + BytesPerSector - 1) / BytesPerSector * BytesPerSector];
                Read(_rootOffset, fixedRoot, fixedRoot.Length);
                ParseFat(fixedRoot, (int)_rootBytes, parent, into);
                return;
            }
            var data = ReadChain(at.First, at.Length, at.Contiguous, seen);
            Parse(data, data.Length, (parent, at.First, at.Length, at.Contiguous), into);
        }

        // ------------------------------------------------------------------ FAT12/16/32 entries

        static readonly Encoding Oem = OemEncoding();

        static Encoding OemEncoding()
        {
            try { return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
            catch { return Encoding.GetEncoding(437); }
        }

        void ParseFat(byte[] d, int length, int parent, Parser into)
        {
            var list = into.List;
            var folders = into.Folders;
            var lfn = into.Name;
            int lfnCount = 0, lfnNext = 0, lfnSum = -1;
            for (int at = 0; at + 32 <= length; at += 32)
            {
                byte b0 = d[at];
                if (b0 == 0x00) break;                       // the end of the folder
                if (b0 == 0xE5) { lfnNext = 0; lfnCount = 0; continue; }   // deleted
                int attr = d[at + 11];
                if ((attr & 0x3F) == 0x0F)
                {
                    // a part of a long name: the last part comes first, numbered down to 1
                    int ord = b0 & 0x3F;
                    if ((b0 & 0x40) != 0)
                    {
                        if (ord == 0 || ord > 20) { lfnNext = 0; lfnCount = 0; continue; }
                        lfnCount = ord;
                        lfnSum = d[at + 13];
                        for (int i = ord * 13 - 1; i >= 0; i--) lfn[i] = '￿';   // as far as this name's parts go
                    }
                    else if (ord == 0 || lfnCount == 0 || ord != lfnNext || d[at + 13] != lfnSum) { lfnNext = 0; lfnCount = 0; continue; }
                    int pos = (ord - 1) * 13;
                    fixed (byte* basePtr = d)
                    fixed (char* dst = &lfn[pos])
                    {
                        byte* p = basePtr + at;
                        dst[0] = *(char*)(p + 1); dst[1] = *(char*)(p + 3); dst[2] = *(char*)(p + 5); dst[3] = *(char*)(p + 7); dst[4] = *(char*)(p + 9);
                        dst[5] = *(char*)(p + 14); dst[6] = *(char*)(p + 16); dst[7] = *(char*)(p + 18); dst[8] = *(char*)(p + 20); dst[9] = *(char*)(p + 22); dst[10] = *(char*)(p + 24);
                        dst[11] = *(char*)(p + 28); dst[12] = *(char*)(p + 30);
                    }
                    lfnNext = ord - 1;
                    continue;
                }
                bool longOk = lfnNext == 0 && lfnCount > 0 && Checksum(d, at) == lfnSum;
                int count = lfnCount;
                lfnCount = 0;
                lfnNext = 0;
                if ((attr & 0x08) != 0) continue;            // the volume label
                if (b0 == '.' && (d[at + 1] == ' ' || d[at + 1] == '.' && d[at + 2] == ' ')) continue;   // . and ..
                string name = longOk ? LongName(lfn, count) : ShortName(d, at, lfn);
                if (name == null) { into.Damaged++; name = ShortName(d, at, lfn); }
                uint cluster = (uint)(U16(d, at + 26) | (Type == Kind.Fat32 ? U16(d, at + 20) << 16 : 0));
                long size = (attr & 0x10) != 0 ? 0 : U32(d, at + 28);
                var e = new Entry
                {
                    Parent = parent,
                    Name = name,
                    Size = size,
                    Allocated = Round(size),
                    Modified = FatTime(into, U16(d, at + 24), U16(d, at + 22), 0),
                    Created = FatTime(into, U16(d, at + 16), U16(d, at + 14), d[at + 13]),
                    Attributes = attr & 0x37,
                };
                if (e.IsDirectory)
                {
                    if (cluster == 1 || cluster >= ClusterCount + 2) throw new FatException("a folder starts outside the volume");
                    folders.Add((list.Count, cluster, 0, false));
                }
                list.Add(e);
                into.Allocated += e.Allocated;
            }
        }

        static int Checksum(byte[] d, int at)
        {
            int sum = 0;
            for (int i = 0; i < 11; i++) sum = (((sum & 1) << 7) | ((sum & 0xFE) >> 1)) + d[at + i] & 0xFF;
            return sum;
        }

        static string LongName(char[] lfn, int parts)
        {
            int end = 0, max = parts * 13;
            while (end < max && lfn[end] != '\0' && lfn[end] != '￿') end++;
            for (int i = 0; i < end; i++) if (lfn[i] == '￿') return null;
            return end == 0 ? null : new string(lfn, 0, end);
        }

        /// <summary>An 8.3 name as Windows shows it: the two halves trimmed and joined by a dot, each in lower case
        /// when the entry says so (names such as "readme.txt" made by Windows NT and later are stored that way).</summary>
        static string ShortName(byte[] d, int at, char[] scratch)
        {
            // plain letters, digits and signs - nearly every 8.3 name - need no code page: straight into the scratch
            // (free here: a long name was either not there or not valid), the two halves trimmed as below
            fixed (byte* basePtr = d)
            {
                byte* p = basePtr + at;
                bool plain = true;
                for (int i = 0; i < 11; i++)
                    if (p[i] < 0x20 || p[i] >= 0x7F) { plain = false; break; }
                if (plain)
                {
                    int flags = p[12], n = 0, last = 7;
                    while (last >= 0 && p[last] == ' ') last--;
                    bool lowBase = (flags & 0x08) != 0;
                    for (int i = 0; i <= last; i++)
                    {
                        byte b = p[i];
                        if (lowBase && (uint)(b - 'A') <= 25) b = (byte)(b + 32);
                        scratch[n++] = (char)b;
                    }
                    last = 10;
                    while (last >= 8 && p[last] == ' ') last--;
                    if (last >= 8) scratch[n++] = '.';
                    bool lowExt = (flags & 0x10) != 0;
                    for (int i = 8; i <= last; i++)
                    {
                        byte b = p[i];
                        if (lowExt && (uint)(b - 'A') <= 25) b = (byte)(b + 32);
                        scratch[n++] = (char)b;
                    }
                    return new string(scratch, 0, n);
                }
            }
            var raw = new byte[11];
            Buffer.BlockCopy(d, at, raw, 0, 11);
            if (raw[0] == 0x05) raw[0] = 0xE5;
            string bs = Oem.GetString(raw, 0, 8).TrimEnd(' '), x = Oem.GetString(raw, 8, 3).TrimEnd(' ');
            int nt = d[at + 12];
            if ((nt & 0x08) != 0) bs = bs.ToLowerInvariant();
            if ((nt & 0x10) != 0) x = x.ToLowerInvariant();
            return x.Length > 0 ? bs + "." + x : bs;
        }

        long FatTime(Parser p, int date, int time, int tenths)
        {
            if (date == 0) return 0;
            int y = 1980 + (date >> 9), m = (date >> 5) & 15, dd = date & 31;
            int h = time >> 11, mi = (time >> 5) & 63, s = (time & 31) * 2;
            long midnight = p.Midnight(y, m, dd);
            if (midnight < 0 || h > 23 || mi > 59 || s > 59) return 0;
            // local time, in ticks of 100 ns; the tenths are hundredths of a second
            long local = midnight + (h * 3600L + mi * 60 + s) * TimeSpan.TicksPerSecond + tenths * 10 * TimeSpan.TicksPerMillisecond;
            return local - _bias.Ticks - Epoch1601;
        }

        // ------------------------------------------------------------------ exFAT entry sets

        void ParseExFat(byte[] d, int length, int parent, Parser into)
        {
            var list = into.List;
            var folders = into.Folders;
            var name = into.Name;
            fixed (byte* basePtr = d)
            fixed (char* namePtr = name)
            for (int at = 0; at + 32 <= length; at += 32)
            {
                byte* p = basePtr + at;
                byte type = p[0];
                if (type == 0x00) break;                     // the end of the folder
                if (type != 0x85) continue;                  // bitmap, up-case table, label, deleted or a lone secondary
                int secondaries = p[1];
                if (secondaries < 2 || at + (secondaries + 1) * 32 > length) { into.Damaged++; continue; }
                if (SetChecksum(p, secondaries) != *(ushort*)(p + 2)) { into.Damaged++; continue; }
                byte* s = p + 32;
                if (s[0] != 0xC0) { into.Damaged++; continue; }
                int nameLength = s[3];
                int flags = s[1];
                uint cluster = *(uint*)(s + 20);
                long dataLength = *(long*)(s + 24);
                if (nameLength == 0 || (nameLength + 14) / 15 > secondaries - 1) { into.Damaged++; continue; }
                int got = 0;
                for (int k = 2; k <= secondaries && got < nameLength; k++)
                {
                    byte* n = p + k * 32;
                    if (n[0] != 0xC1) break;
                    int take = Math.Min(15, nameLength - got);
                    Buffer.MemoryCopy(n + 2, namePtr + got, (name.Length - got) * 2, take * 2);
                    got += take;
                }
                if (got < nameLength) { into.Damaged++; continue; }
                int attr = *(ushort*)(p + 4) & 0x37;
                bool dir = (attr & 0x10) != 0;
                var e = new Entry
                {
                    Parent = parent,
                    Name = new string(namePtr, 0, nameLength),
                    Size = dir ? 0 : dataLength,
                    Allocated = dir ? 0 : Round(dataLength),
                    Modified = ExFatTime(into, *(uint*)(p + 12), p[21], p[23]),
                    Created = ExFatTime(into, *(uint*)(p + 8), p[20], p[22]),
                    Attributes = attr,
                };
                if (dir)
                {
                    if (dataLength > 0)
                    {
                        if (cluster < 2 || cluster >= ClusterCount + 2) throw new FatException("a folder starts outside the volume");
                        folders.Add((list.Count, cluster, dataLength, (flags & 2) != 0));
                    }
                }
                list.Add(e);
                into.Allocated += e.Allocated;
                at += secondaries * 32;
            }
        }

        /// <summary>The checksum of an entry set: every byte of it but the two that hold the checksum, each added to the
        /// sum so far turned right by one bit (16 bits wide).</summary>
        static int SetChecksum(byte* p, int secondaries)
        {
            uint sum = p[0];
            sum = ((sum << 15) | (sum >> 1)) + p[1] & 0xFFFF;
            byte* cur = p + 4, end = p + (secondaries + 1) * 32;
            while (cur < end)
            {
                sum = ((sum << 15) | (sum >> 1)) + cur[0] & 0xFFFF;
                sum = ((sum << 15) | (sum >> 1)) + cur[1] & 0xFFFF;
                sum = ((sum << 15) | (sum >> 1)) + cur[2] & 0xFFFF;
                sum = ((sum << 15) | (sum >> 1)) + cur[3] & 0xFFFF;
                cur += 4;
            }
            return (int)sum;
        }

        long ExFatTime(Parser p, uint stamp, int tenMs, int utcOffset)
        {
            if (stamp == 0) return 0;
            int s = (int)(stamp & 31) * 2, mi = (int)(stamp >> 5) & 63, h = (int)(stamp >> 11) & 31;
            int dd = (int)(stamp >> 16) & 31, m = (int)(stamp >> 21) & 15, y = 1980 + (int)(stamp >> 25);
            long midnight = p.Midnight(y, m, dd);
            if (midnight < 0 || h > 23 || mi > 59 || s > 59) return 0;
            long local = midnight + (h * 3600L + mi * 60 + s) * TimeSpan.TicksPerSecond + Math.Min(tenMs, 199) * 10 * TimeSpan.TicksPerMillisecond;
            if ((utcOffset & 0x80) != 0)
            {
                // the offset from UTC it was written with, in quarter hours (signed, 7 bits)
                int q = utcOffset & 0x7F;
                if (q >= 64) q -= 128;
                return local - q * 15 * TimeSpan.TicksPerMinute - Epoch1601;
            }
            return local - _bias.Ticks - Epoch1601;
        }

        // ------------------------------------------------------------------ small helpers

        long Round(long size) => size <= 0 ? 0 : (size + ClusterSize - 1) / ClusterSize * ClusterSize;

        static readonly long Epoch1601 = new DateTime(1601, 1, 1).Ticks;

        static int U16(byte[] b, int at) => b[at] | b[at + 1] << 8;

        static uint U32(byte[] b, int at) => (uint)(b[at] | b[at + 1] << 8 | b[at + 2] << 16 | b[at + 3] << 24);

        static ulong U64(byte[] b, int at) => U32(b, at) | (ulong)U32(b, at + 4) << 32;
    }

    /// <summary>A FAT or exFAT volume that does not add up: the scan reads it the standard way instead.</summary>
    public sealed class FatException : Exception
    {
        public FatException(string message) : base(message) { }
    }

    /// <summary>The drive could be read directly only the slow way: the scan takes the standard way, as it would
    /// anyway - nothing failed.</summary>
    public sealed class FatNotFaster : Exception
    {
        public FatNotFaster(string message) : base(message) { }
    }
}
