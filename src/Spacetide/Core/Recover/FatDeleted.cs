using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Spacetide.Core.Scanning;

namespace Spacetide.Core.Recover
{
    /// <summary>
    /// Deleted files on a FAT12/16/32 or exFAT volume, read from its sectors the way <see cref="FatVolume"/> reads
    /// the files that are there (the same reader, the same checks of the boot sector; nothing is written).
    /// <para>FAT: deleting a file overwrites the first byte of its folder entry with E5 and wipes its chain in the
    /// allocation table.  The entry keeps the name (but for the first letter of an 8.3 name), size, dates and first
    /// cluster - not where the rest lay.  A file that was in one piece can be found again from that; one in several
    /// pieces cannot, and the entry does not say which it was.</para>
    /// <para>exFAT: deleting clears the "in use" bit of each entry of the file's set, and its clusters' bits in the
    /// map of clusters.  Everything else stays: the full name, the size, the first cluster, and the flag that says
    /// the file was in one piece - so for those files the clusters are known exactly.</para>
    /// <para>A deleted folder's own clusters still hold its entries until they are used again, so what was in it is
    /// looked for there: deleting a whole folder is how most files are lost on a camera card.</para>
    /// </summary>
    public sealed class FatDeleted
    {
        public readonly DeletedFiles Files = new DeletedFiles();
        public DeletedFiles.SampleResult Sample;
        public FatVolume.Kind Type;
        public int ClusterSize;
        public long ClusterCount;
        /// <summary>Folders read; deleted folders whose entries could still be read; deleted folders whose clusters
        /// are another file's now; exFAT entry sets that no longer add up.</summary>
        public int LiveFolders, DeletedFolders, DeletedFoldersGone, Damaged, Unread;
        /// <summary>exFAT files in several pieces: the chain still in the table, or gone.</summary>
        public int ChainKept, ChainGone;
        /// <summary>FAT32 keeps a first cluster in two halves.  Counted, to see whether Windows wipes the upper half
        /// when a file is deleted: files with contents, and those whose upper half is zero - deleted, and still there.</summary>
        public int DeletedWithData, DeletedUpperZero, LiveWithData, LiveUpperZero;
        public long ReadMs, ClassifyMs;

        const uint End = 0xFFFFFFFF, Bad = 0xFFFFFFF7;
        /// <summary>The allocation table is held in memory whole (4 bytes a cluster): enough for a 2 TB exFAT drive
        /// with 32 KB clusters.</summary>
        const long MaxClusters = 64L << 20;
        const int MaxFolderBytes = 256 << 20;

        readonly FatVolume.ReadAt _read;
        int _bps;
        long _fatOffset, _fatBytes, _dataOffset, _rootOffset, _rootBytes;
        uint _rootCluster;
        bool _secondTable;
        uint[] _next;       // per cluster: 0 free, End, Bad, or the next cluster of its chain
        byte[] _used;       // per cluster: one bit, set = in use now
        readonly HashSet<uint> _seen = new HashSet<uint>();
        readonly TimeSpan _bias = TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow);
        int _number;

        struct Dir
        {
            public uint First;
            public long Length;
            public bool Contiguous, Deleted;
            public int Folder;
        }

        FatDeleted(FatVolume.ReadAt read) { _read = read; }

        bool ExFat => Type == FatVolume.Kind.ExFat;

        /// <summary>The deleted files and folders of a volume, sorted by what became of their clusters; null with the
        /// reason when the volume is not FAT or does not add up.</summary>
        public static FatDeleted Read(FatVolume.ReadAt read, string root, CancellationToken ct, int sample, out string why) =>
            Read(read, root, ct, sample, out why, null);

        internal static FatDeleted Read(FatVolume.ReadAt read, string root, CancellationToken ct, int sample, out string why, DeletedSearchProgress progress)
        {
            var v = FatVolume.Open(read, out why);
            if (v == null) return null;
            if (v.ClusterCount > MaxClusters) { why = $"too many clusters ({v.ClusterCount:N0}) to hold its allocation table in memory"; return null; }
            var f = new FatDeleted(read) { Type = v.Type, ClusterSize = v.ClusterSize, ClusterCount = v.ClusterCount, _bps = v.BytesPerSector };
            f.Files.Root = root.TrimEnd('\\');
            f.Files.Folders = new List<string> { f.Files.Root };
            f.Files.FolderDeleted = new List<bool> { false };
            var sw = Stopwatch.StartNew();
            try
            {
                f.Layout();
                if (progress != null) progress.Read.Phase = "Reading allocation map";
                f.LoadTable(ct, progress);
                if (progress != null) { progress.PhasePercent = -1; progress.Read.Phase = "Reading folders"; }
                f.Walk(ct, progress);
            }
            catch (FatException ex) { why = ex.Message; return null; }
            f.ReadMs = sw.ElapsedMilliseconds;
            sw.Restart();
            if (progress != null) progress.Read.Phase = "Checking space";
            f.Files.Classify(f.Bits, ct, progress);
            f.ClassifyMs = sw.ElapsedMilliseconds;
            if (sample > 0) f.Sample = f.Files.Sample(sample, f.ClusterSize, f.ReadClusters);
            return f;
        }

        // ------------------------------------------------------------------ the volume

        /// <summary>Where the table, the clusters and the root folder lie: the same fields of the boot sector that
        /// FatVolume reads (and has checked by now), which it keeps to itself.</summary>
        void Layout()
        {
            var b = new byte[512];
            _read(0, b, 512);
            if (ExFat)
            {
                _fatOffset = (long)U32(b, 80) * _bps;
                _fatBytes = (long)U32(b, 84) * _bps;
                _secondTable = (U16(b, 106) & 1) != 0;
                if (_secondTable) _fatOffset += _fatBytes;
                _dataOffset = (long)U32(b, 88) * _bps;
                _rootCluster = U32(b, 96);
                return;
            }
            int reserved = U16(b, 14), fats = b[16], rootEntries = U16(b, 17);
            long fatSectors = U16(b, 22) != 0 ? U16(b, 22) : U32(b, 36);
            long rootSectors = (rootEntries * 32L + _bps - 1) / _bps;
            _fatOffset = (long)reserved * _bps;
            _fatBytes = fatSectors * _bps;
            _dataOffset = (reserved + fats * fatSectors + rootSectors) * _bps;
            if (Type == FatVolume.Kind.Fat32)
            {
                _rootCluster = U32(b, 44);
                int ext = U16(b, 40);
                if ((ext & 0x80) != 0) _fatOffset += (ext & 0x0F) * _fatBytes;
            }
            else
            {
                _rootOffset = (reserved + fats * fatSectors) * (long)_bps;
                _rootBytes = rootEntries * 32L;
            }
        }

        long Sectors(long bytes) => (bytes + _bps - 1) / _bps * _bps;

        void LoadTable(CancellationToken ct, DeletedSearchProgress progress)
        {
            long entries = ClusterCount + 2;
            _next = new uint[entries];
            if (Type == FatVolume.Kind.Fat12)
            {
                int bytes = (int)Math.Min(_fatBytes, Sectors(entries * 3 / 2 + 2));
                var t = new byte[bytes];
                _read(_fatOffset, t, bytes);
                for (long c = 0; c < entries; c++)
                {
                    long at = c + c / 2;
                    int raw = t[at] | t[at + 1] << 8;
                    uint v = (uint)((c & 1) != 0 ? raw >> 4 : raw & 0xFFF);
                    _next[c] = v >= 0xFF8 ? End : v == 0xFF7 ? Bad : v;
                }
            }
            else
            {
                int width = Type == FatVolume.Kind.Fat16 ? 2 : 4;
                const int Step = 1 << 20;
                var t = new byte[Step];
                long total = entries * width;
                if (total > _fatBytes) throw new FatException("the allocation table is too small for the clusters");
                for (long at = 0; at < total; at += Step)
                {
                    WorkPause.Point(ct);
                    ct.ThrowIfCancellationRequested();
                    if (progress != null) progress.PhasePercent = (int)(100 * at / total);
                    int n = (int)Math.Min(Step, Sectors(total - at));
                    _read(_fatOffset + at, t, n);
                    for (int k = 0; k + width <= n; k += width)
                    {
                        long c = (at + k) / width;
                        if (c >= entries) break;
                        uint v = width == 2 ? (uint)U16(t, k) : U32(t, k);
                        if (Type == FatVolume.Kind.Fat16) v = v >= 0xFFF8 ? End : v == 0xFFF7 ? Bad : v;
                        else if (Type == FatVolume.Kind.Fat32)
                        {
                            v &= 0x0FFFFFFF;
                            v = v >= 0x0FFFFFF8 ? End : v == 0x0FFFFFF7 ? Bad : v;
                        }
                        _next[c] = v;
                    }
                }
            }
            _used = new byte[(entries + 7) / 8];
            _used[0] = 3;       // clusters 0 and 1 do not exist
            if (ExFat) LoadExFatMap();
            else
                for (long c = 2; c < entries; c++)
                    if (_next[c] != 0) _used[c >> 3] |= (byte)(1 << (int)(c & 7));
        }

        /// <summary>exFAT keeps which clusters are in use in a map of its own, a file named by the root folder (the
        /// table is only for chains).</summary>
        void LoadExFatMap()
        {
            var root = ReadRuns(Chain(_rootCluster, mark: false));
            for (int at = 0; at + 32 <= root.Length && root[at] != 0; at += 32)
            {
                if (root[at] != 0x81 || ((root[at + 1] & 1) != 0) != _secondTable) continue;
                uint first = U32(root, at + 20);
                long length = (long)U64(root, at + 24);
                int bytes = (int)((ClusterCount + 7) / 8);
                if (!Valid(first) || length < bytes || length > ClusterCount * ClusterSize) break;
                long clusters = (bytes + ClusterSize - 1L) / ClusterSize;
                if (_next[first] == 0 && first + clusters > ClusterCount + 2) break;
                // written with a chain by Windows; some formatters leave the chain out for a map in one piece
                var runs = _next[first] == 0 ? new List<(uint, int)> { (first, (int)clusters) } : Chain(first, mark: false);
                var map = ReadRuns(runs);
                if (map.Length < bytes) break;
                // The map starts at cluster 2. Shift a byte at a time into our cluster-numbered map.
                int carry = 3;
                for (int i = 0; i < bytes; i++)
                {
                    int b = map[i];
                    _used[i] = (byte)((b << 2) | carry);
                    carry = b >> 6;
                }
                if (bytes < _used.Length) _used[bytes] = (byte)carry;
                return;
            }
            throw new FatException("exFAT: the map of the clusters in use was not found");
        }

        bool Valid(uint c) => c >= 2 && c < ClusterCount + 2;

        bool Used(uint c) => (_used[c >> 3] & (1 << (int)(c & 7))) != 0;

        long Offset(uint cluster) => _dataOffset + (long)(cluster - 2) * ClusterSize;

        /// <summary>A chain's clusters, joined into runs of neighbours.  <paramref name="mark"/>: a folder's - a
        /// cluster met twice is a loop or two folders sharing clusters.</summary>
        List<(uint Start, int Count)> Chain(uint first, bool mark)
        {
            var runs = new List<(uint Start, int Count)>();
            long clusters = 0;
            for (uint c = first; c != End;)
            {
                if (!Valid(c)) throw new FatException("a cluster chain leaves the volume");
                if (++clusters > ClusterCount) throw new FatException("a cluster chain loops");
                if (mark && !_seen.Add(c)) throw new FatException("two folders share a cluster");
                if (runs.Count > 0 && runs[runs.Count - 1].Start + runs[runs.Count - 1].Count == c)
                    runs[runs.Count - 1] = (runs[runs.Count - 1].Start, runs[runs.Count - 1].Count + 1);
                else runs.Add((c, 1));
                c = _next[c];
                if (c == 0 || c == Bad) throw new FatException("a cluster chain runs into a free or bad cluster");
            }
            return runs;
        }

        byte[] ReadRuns(List<(uint Start, int Count)> runs)
        {
            long total = 0;
            foreach (var r in runs) total += (long)r.Count * ClusterSize;
            if (total > MaxFolderBytes) throw new FatException("a folder larger than 256 MB");
            var data = new byte[total];
            int at = 0;
            foreach (var r in runs)
            {
                int n = r.Count * ClusterSize;
                var part = runs.Count == 1 ? data : new byte[n];
                _read(Offset(r.Start), part, n);
                if (!ReferenceEquals(part, data)) Buffer.BlockCopy(part, 0, data, at, n);
                at += n;
            }
            return data;
        }

        /// <summary>Which clusters were in use when the volume was read (see <see cref="ClusterBits"/>).</summary>
        public long Bits(long first, byte[] bits)
        {
            long from = first >> 3;
            if (from >= _used.Length) return 0;
            int n = (int)Math.Min(bits.Length, _used.Length - from);
            Buffer.BlockCopy(_used, (int)from, bits, 0, n);
            return Math.Min(n * 8L, ClusterCount + 2 - first);
        }

        /// <summary>Whole clusters of the volume, by the reader it was opened with (for as long as that is open).</summary>
        public bool ReadClusters(long cluster, int count, byte[] into)
        {
            if (cluster < 2 || count <= 0 || cluster + count > ClusterCount + 2 || (long)count * ClusterSize > into.Length) return false;
            try
            {
                _read(Offset((uint)cluster), into, count * ClusterSize);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is FatException) { return false; }
        }

        // ------------------------------------------------------------------ the folders

        void Walk(CancellationToken ct, DeletedSearchProgress progress)
        {
            var queue = new Queue<Dir>();
            if (Type == FatVolume.Kind.Fat12 || Type == FatVolume.Kind.Fat16)
            {
                var root = new byte[Sectors(_rootBytes)];
                _read(_rootOffset, root, root.Length);
                LiveFolders++;
                ParseFat(root, (int)_rootBytes, 0, false, true, queue);
                progress?.Found(Files, 0);
                if (progress != null) Interlocked.Increment(ref progress.Read.Dirs);
            }
            else queue.Enqueue(new Dir { First = _rootCluster, Folder = 0 });
            while (queue.Count > 0)
            {
                WorkPause.Point(ct);
                ct.ThrowIfCancellationRequested();
                var d = queue.Dequeue();
                byte[] bytes;
                try
                {
                    if (d.Deleted) bytes = ReadDeletedFolder(d);
                    else if (ExFat && d.Contiguous)
                    {
                        long n = Math.Max(1, (d.Length + ClusterSize - 1) / ClusterSize);
                        if (d.First + n > ClusterCount + 2) throw new FatException("a folder lies outside the volume");
                        for (uint c = d.First; c < d.First + n; c++)
                            if (!_seen.Add(c)) throw new FatException("two folders share a cluster");
                        bytes = ReadRuns(new List<(uint, int)> { (d.First, (int)n) });
                    }
                    else bytes = ReadRuns(Chain(d.First, mark: true));
                }
                catch (IOException) when (!ct.IsCancellationRequested)
                {
                    // A folder the drive would not give - a bad sector, on the kind of drive files are looked for on.
                    // The search goes on without that one folder instead of ending for the whole drive.
                    Unread++;
                    continue;
                }
                if (bytes == null) { DeletedFoldersGone++; continue; }
                if (d.Deleted) DeletedFolders++; else LiveFolders++;
                int start = Files.Count;
                if (ExFat) ParseExFat(bytes, d.Contiguous ? (int)Math.Min(d.Length, bytes.Length) : bytes.Length, d.Folder, d.Deleted, queue);
                else ParseFat(bytes, bytes.Length, d.Folder, d.Deleted, d.Folder == 0, queue);
                progress?.Found(Files, start);
                if (progress != null) Interlocked.Increment(ref progress.Read.Dirs);
            }
        }

        /// <summary>What a deleted folder's clusters still hold of its entries, or null when they are another file's
        /// now.  Only clusters that are free and belong to no folder read so far are taken.</summary>
        byte[] ReadDeletedFolder(Dir d)
        {
            if (!Valid(d.First) || Used(d.First) || _seen.Contains(d.First)) return null;
            var runs = new List<(uint Start, int Count)>();
            if (ExFat)
            {
                // in one piece: its clusters are known.  With a chain: the chain, if the table still has it.
                long n = Math.Max(1, (d.Length + ClusterSize - 1) / ClusterSize);
                var all = d.Contiguous ? null : KeptChain(d.First, n);
                if (all == null) all = new List<(uint, int)> { (d.First, (int)Math.Min(n, ClusterCount + 2 - d.First)) };
                foreach (var r in all)
                {
                    int free = 0;
                    while (free < r.Count && !Used(r.Start + (uint)free) && _seen.Add(r.Start + (uint)free)) free++;
                    if (free > 0) runs.Add((r.Start, free));
                    if (free < r.Count) break;
                }
                return runs.Count == 0 ? null : ReadRuns(runs);
            }
            // FAT wiped the folder's chain with it: its first cluster, and those after it for as long as they are
            // free and the entries go on
            var one = new byte[ClusterSize];
            var bytes = new List<byte[]>();
            for (uint c = d.First; Valid(c) && !Used(c) && !_seen.Contains(c) && bytes.Count < 4096; c++)
            {
                var cluster = new byte[ClusterSize];
                _read(Offset(c), cluster, ClusterSize);
                // a folder begins with an entry for itself ("."), naming its own first cluster
                if (bytes.Count == 0 && !BeginsAsFolder(cluster, d.First)) return null;
                _seen.Add(c);
                bytes.Add(cluster);
                bool ends = false;
                for (int at = 0; at < ClusterSize && !ends; at += 32) ends = cluster[at] == 0;
                if (ends) break;
            }
            if (bytes.Count == 0) return null;
            var data = new byte[bytes.Count * ClusterSize];
            for (int k = 0; k < bytes.Count; k++) Buffer.BlockCopy(bytes[k], 0, data, k * ClusterSize, ClusterSize);
            return data;
        }

        bool BeginsAsFolder(byte[] d, uint first)
        {
            if ((d[0] != '.' && d[0] != 0xE5) || (d[11] & 0x10) == 0) return false;
            for (int i = 1; i < 11; i++)
                if (d[i] != ' ') return false;
            return U16(d, 26) == (first & 0xFFFF);
        }

        /// <summary>A file's chain as the table still has it: exactly <paramref name="n"/> clusters, then the end.</summary>
        List<(uint Start, int Count)> KeptChain(uint first, long n)
        {
            if (n <= 0 || n > ClusterCount) return null;
            var runs = new List<(uint Start, int Count)>();
            uint c = first;
            for (long k = 0; k < n; k++)
            {
                if (!Valid(c)) return null;
                if (runs.Count > 0 && runs[runs.Count - 1].Start + runs[runs.Count - 1].Count == c)
                    runs[runs.Count - 1] = (runs[runs.Count - 1].Start, runs[runs.Count - 1].Count + 1);
                else runs.Add((c, 1));
                c = _next[c];
                if (k == n - 1) return c == End ? runs : null;
                if (c == 0 || c == End || c == Bad) return null;
            }
            return null;
        }

        int AddFolder(int parent, string name, bool deleted)
        {
            Files.Folders.Add(Files.Folders[parent] + "\\" + name);
            Files.FolderDeleted.Add(deleted);
            return Files.Folders.Count - 1;
        }

        // ------------------------------------------------------------------ FAT12/16/32 entries

        static readonly Encoding Oem = OemEncoding();

        static Encoding OemEncoding()
        {
            try { return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
            catch { return Encoding.GetEncoding(437); }
        }

        void ParseFat(byte[] d, int length, int folder, bool inDeleted, bool isRoot, Queue<Dir> queue)
        {
            // the parts of a long name lie before the entry they belong to, the last part first
            var parts = new List<int>(20);
            bool partsGone = false;
            int partsSum = 0;
            for (int at = 0; at + 32 <= length; at += 32)
            {
                byte b0 = d[at];
                if (b0 == 0x00) break;
                int attr = d[at + 11];
                bool gone = b0 == 0xE5;
                if ((attr & 0x3F) == 0x0F)
                {
                    if (parts.Count > 0 && (partsGone != gone || partsSum != d[at + 13] || parts.Count >= 20)) parts.Clear();
                    if (parts.Count == 0) { partsGone = gone; partsSum = d[at + 13]; }
                    parts.Add(at);
                    continue;
                }
                bool dir = (attr & 0x10) != 0;
                string longName = (gone || inDeleted || dir) && parts.Count > 0 && partsGone == gone ? LongName(d, parts, gone, at, partsSum) : null;
                parts.Clear();
                if ((attr & 0x08) != 0) continue;       // the volume label
                if (!isRoot && at < 64 && IsDotEntry(d, at)) continue;
                int upper = Type == FatVolume.Kind.Fat32 ? U16(d, at + 20) : 0;
                uint cluster = (uint)(U16(d, at + 26) | upper << 16);
                long size = dir ? 0 : U32(d, at + 28);
                if (!gone && !inDeleted)
                {
                    if (!dir)
                    {
                        if (size > 0) { LiveWithData++; if (upper == 0) LiveUpperZero++; }
                        continue;
                    }
                    if (!Valid(cluster)) continue;      // an empty folder (no cluster), or one FatVolume refuses
                    queue.Enqueue(new Dir { First = cluster, Folder = AddFolder(folder, longName ?? ShortName(d, at, false), false) });
                    continue;
                }

                // a deleted entry (inside a deleted folder, every entry is one)
                bool letterLost = gone && longName == null;
                string name = longName ?? ShortName(d, at, gone);
                long n = (size + ClusterSize - 1) / ClusterSize;
                byte flags = dir ? DeletedFiles.IsFolder : (byte)0, data;
                if (letterLost) flags |= DeletedFiles.FirstLetterLost;
                if (dir || size == 0) data = DeletedFiles.NoData;
                else if (!Valid(cluster) || cluster + n > ClusterCount + 2) data = DeletedFiles.Lost;
                else data = DeletedFiles.Clusters;
                if (!dir && size > 0) { DeletedWithData++; if (upper == 0) DeletedUpperZero++; }
                // the chain is gone: one cluster is certain, more are a file in one piece or not found again
                if (data == DeletedFiles.Clusters && n > 1) flags |= DeletedFiles.OnePieceAssumed;
                long created = FatTime(U16(d, at + 16), U16(d, at + 14), d[at + 13]);
                int i = Files.Add(_number++, folder, 0, Files.StoreName(name), name.Length, size, n * ClusterSize,
                                  FatTime(U16(d, at + 24), U16(d, at + 22), 0), created, created, flags, data);
                if (data == DeletedFiles.Clusters)
                {
                    Files.BeginRuns(i);
                    Files.AddRun(i, cluster, n);
                }
                if (dir && Valid(cluster)) queue.Enqueue(new Dir { First = cluster, Deleted = true, Folder = AddFolder(folder, name, true) });
            }
        }

        /// <summary>The entries every folder but the root begins with: itself (".") and the folder it is in ("..").</summary>
        static bool IsDotEntry(byte[] d, int at)
        {
            if ((d[at] != '.' && d[at] != 0xE5) || (d[at + 11] & 0x10) == 0 || (d[at + 1] != ' ' && d[at + 1] != '.')) return false;
            for (int i = 2; i < 11; i++)
                if (d[at + i] != ' ') return false;
            return true;
        }

        static int Checksum(byte[] d, int at)
        {
            int sum = 0;
            for (int i = 0; i < 11; i++) sum = (((sum & 1) << 7) | ((sum & 0xFE) >> 1)) + d[at + i] & 0xFF;
            return sum;
        }

        /// <summary>A long name from its parts.  Of a file that is there, the parts are numbered and carry a check
        /// sum of its 8.3 name; of a deleted one the first number and the 8.3 name's first letter are overwritten,
        /// so only the order they lie in and the check sum they share can be gone by.</summary>
        static string LongName(byte[] d, List<int> parts, bool gone, int shortAt, int sum)
        {
            int n = parts.Count;
            if (!gone)
            {
                if ((d[parts[0]] & 0x40) == 0 || Checksum(d, shortAt) != sum) return null;
                for (int k = 0; k < n; k++)
                    if ((d[parts[k]] & 0x3F) != n - k) return null;
            }
            var sb = new StringBuilder(n * 13);
            for (int k = n - 1; k >= 0; k--)
                for (int i = 0; i < 13; i++)
                {
                    int o = parts[k] + (i < 5 ? 1 + i * 2 : i < 11 ? 14 + (i - 5) * 2 : 28 + (i - 11) * 2);
                    char ch = (char)(d[o] | d[o + 1] << 8);
                    if (ch == 0) return k == 0 && sb.Length > 0 ? sb.ToString() : null;     // the name ends in its last part only
                    if (ch == 0xFFFF) return null;
                    sb.Append(ch);
                }
            return sb.Length > 0 ? sb.ToString() : null;
        }

        static string ShortName(byte[] d, int at, bool firstLetterLost)
        {
            var raw = new byte[11];
            Buffer.BlockCopy(d, at, raw, 0, 11);
            if (firstLetterLost) raw[0] = (byte)'_';
            else if (raw[0] == 0x05) raw[0] = 0xE5;
            string b = Oem.GetString(raw, 0, 8).TrimEnd(' '), x = Oem.GetString(raw, 8, 3).TrimEnd(' ');
            int nt = d[at + 12];
            if ((nt & 0x08) != 0) b = b.ToLowerInvariant();
            if ((nt & 0x10) != 0) x = x.ToLowerInvariant();
            return x.Length > 0 ? b + "." + x : b;
        }

        static readonly long Epoch1601 = new DateTime(1601, 1, 1).Ticks;

        /// <summary>FAT keeps local time; as Windows does, it is turned into UTC with the time zone's offset of today.</summary>
        long FatTime(int date, int time, int tenths)
        {
            if (date == 0) return 0;
            int y = 1980 + (date >> 9), m = (date >> 5) & 15, dd = date & 31;
            int h = time >> 11, mi = (time >> 5) & 63, s = (time & 31) * 2;
            if (m < 1 || m > 12 || dd < 1 || dd > DateTime.DaysInMonth(y, m) || h > 23 || mi > 59 || s > 59) return 0;
            return (new DateTime(y, m, dd, h, mi, s, DateTimeKind.Unspecified).AddMilliseconds(tenths * 10) - _bias).Ticks - Epoch1601;
        }

        // ------------------------------------------------------------------ exFAT entry sets

        void ParseExFat(byte[] d, int length, int folder, bool inDeleted, Queue<Dir> queue)
        {
            for (int at = 0; at + 32 <= length; at += 32)
            {
                byte type = d[at];
                if (type == 0x00) break;
                if (type != 0x85 && type != 0x05) continue;
                bool gone = type == 0x05;
                // A set is a file entry, a stream entry and the name's entries, all in use or all not: a deleted set
                // with an entry used again since, or one whose check sum no longer fits, is not taken for a file.
                int secondaries = d[at + 1], s = at + 32;
                bool whole = secondaries >= 2 && at + (secondaries + 1) * 32 <= length && d[s] == (gone ? 0x40 : 0xC0);
                int nameLength = whole ? d[s + 3] : 0, nameEntries = (nameLength + 14) / 15;
                whole = whole && nameLength > 0 && nameEntries <= secondaries - 1;
                for (int k = 2; whole && k < 2 + nameEntries; k++) whole = d[at + k * 32] == (gone ? 0x41 : 0xC1);
                // Vendor extensions may follow even a full 255-character name. A reused entry or an
                // unknown critical secondary makes the set unreliable.
                for (int k = 2 + nameEntries; whole && k <= secondaries; k++) whole = (d[at + k * 32] & 0xE0) == (gone ? 0x60 : 0xE0);
                if (!whole || SetChecksum(d, at, secondaries, gone) != U16(d, at + 2))
                {
                    if (gone) Damaged++;
                    continue;
                }
                int file = at;
                at += secondaries * 32;
                bool dir = (U16(d, file + 4) & 0x10) != 0, contiguous = (d[s + 1] & 2) != 0;
                if (!dir && !gone && !inDeleted) continue;
                long dataLength = (long)U64(d, s + 24), valid = (long)U64(d, s + 8);
                if (dataLength < 0 || dataLength > ClusterCount * ClusterSize || valid < 0 || valid > dataLength)
                {
                    Damaged++;
                    continue;
                }
                var chars = new char[nameLength];
                for (int k = 0; k < nameLength; k++)
                {
                    int o = file + (2 + k / 15) * 32 + 2 + k % 15 * 2;
                    chars[k] = (char)(d[o] | d[o + 1] << 8);
                }
                string name = new string(chars);
                uint cluster = U32(d, s + 20);
                if (!gone && !inDeleted)
                {
                    if (dir && dataLength > 0 && Valid(cluster))
                        queue.Enqueue(new Dir { First = cluster, Length = dataLength, Contiguous = contiguous, Folder = AddFolder(folder, name, false) });
                    continue;
                }

                long n = dir || dataLength <= 0 ? 0 : (dataLength + ClusterSize - 1) / ClusterSize;
                byte flags = dir ? DeletedFiles.IsFolder : (byte)0, data = DeletedFiles.NoData;
                List<(uint Start, int Count)> runs = null;
                if (n > 0)
                {
                    if (!Valid(cluster)) data = DeletedFiles.Lost;
                    else if (contiguous)
                    {
                        if (cluster + n <= ClusterCount + 2) runs = new List<(uint, int)> { (cluster, (int)n) };
                    }
                    else if ((runs = KeptChain(cluster, n)) != null) ChainKept++;
                    else
                    {
                        // in several pieces, and the chain is gone from the table: as on FAT, one piece is assumed
                        ChainGone++;
                        if (cluster + n <= ClusterCount + 2) runs = new List<(uint, int)> { (cluster, (int)n) };
                        if (n > 1) flags |= DeletedFiles.OnePieceAssumed;
                    }
                    data = runs != null ? DeletedFiles.Clusters : DeletedFiles.Lost;
                }
                long created = ExFatTime(U32(d, file + 8), d[file + 20], d[file + 22]);
                int i = Files.Add(_number++, folder, 0, Files.StoreName(name), name.Length, dir ? 0 : dataLength, n * ClusterSize,
                                  ExFatTime(U32(d, file + 12), d[file + 21], d[file + 23]), created, created, flags, data);
                // exFAT keeps how far a file was written apart from its length (space set aside ahead of writing)
                if (!dir && valid < dataLength) Files.Written[i] = valid;
                if (runs != null)
                {
                    Files.BeginRuns(i);
                    foreach (var r in runs) Files.AddRun(i, r.Start, r.Count);
                }
                if (dir && dataLength > 0 && Valid(cluster))
                    queue.Enqueue(new Dir { First = cluster, Length = dataLength, Contiguous = contiguous, Deleted = true, Folder = AddFolder(folder, name, true) });
            }
        }

        /// <summary>The set's check sum, worked out as it was before the set was marked deleted (each entry's "in
        /// use" bit set again).</summary>
        static int SetChecksum(byte[] d, int at, int secondaries, bool gone)
        {
            int sum = 0, n = (secondaries + 1) * 32;
            for (int i = 0; i < n; i++)
            {
                if (i == 2 || i == 3) continue;
                int b = d[at + i];
                if (gone && (i & 31) == 0) b |= 0x80;
                sum = (((sum & 1) != 0 ? 0x8000 : 0) + (sum >> 1) + b) & 0xFFFF;
            }
            return sum;
        }

        long ExFatTime(uint stamp, int tenMs, int utcOffset)
        {
            if (stamp == 0) return 0;
            int s = (int)(stamp & 31) * 2, mi = (int)(stamp >> 5) & 63, h = (int)(stamp >> 11) & 31;
            int dd = (int)(stamp >> 16) & 31, m = (int)(stamp >> 21) & 15, y = 1980 + (int)(stamp >> 25);
            if (m < 1 || m > 12 || dd < 1 || dd > DateTime.DaysInMonth(y, m) || h > 23 || mi > 59 || s > 59) return 0;
            var local = new DateTime(y, m, dd, h, mi, s, DateTimeKind.Unspecified).AddMilliseconds(Math.Min(tenMs, 199) * 10);
            if ((utcOffset & 0x80) == 0) return (local - _bias).Ticks - Epoch1601;
            int q = utcOffset & 0x7F;       // the offset from UTC it was written with, in quarter hours (signed, 7 bits)
            if (q >= 64) q -= 128;
            return (local - TimeSpan.FromMinutes(q * 15)).Ticks - Epoch1601;
        }

        static int U16(byte[] b, int at) => b[at] | b[at + 1] << 8;

        static uint U32(byte[] b, int at) => (uint)(b[at] | b[at + 1] << 8 | b[at + 2] << 16 | b[at + 3] << 24);

        static ulong U64(byte[] b, int at) => U32(b, at) | (ulong)U32(b, at + 4) << 32;
    }
}
