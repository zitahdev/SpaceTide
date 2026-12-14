using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;

namespace Spacetide.Core.Recover
{
    /// <summary>
    /// What the file system's own records say about a deleted file's contents - never more than that.  "All free"
    /// is the most they can say: the clusters the file had belong to no file now.  Whether its bytes are still in
    /// them is another question (an SSD erases freed clusters, and a file made and deleted in between leaves no
    /// trace once its record is used again), which only reading the clusters answers (<see cref="DeletedFiles.Sample"/>).
    /// </summary>
    public enum Verdict : byte
    {
        Folder,         // a deleted folder: listed for the paths of what was in it
        Empty,          // it had no contents
        InRecord,       // NTFS: the contents are inside the index record itself, which is still there
        AllFree,        // every cluster it had is free now
        Superseded,     // free now, but a file deleted later had the same clusters after it: the contents are that file's
        PartlyReused,   // some of its clusters are another file's now
        AllReused,      // all of them are
        NotRecorded,    // the record no longer says where the contents lay, or not all of it
    }

    /// <summary>Which clusters are in use now: fills <paramref name="bits"/> from cluster <paramref name="first"/>
    /// on (a multiple of 8), one bit per cluster, the lowest bit first - as NTFS and exFAT keep their maps.  Returns
    /// how many clusters the bits cover (0: none, the volume ends before <paramref name="first"/>).</summary>
    public delegate long ClusterBits(long first, byte[] bits);

    /// <summary><paramref name="count"/> whole clusters from <paramref name="cluster"/> on into the start of
    /// <paramref name="into"/>; false when they could not be read.  No more than <see cref="DeletedFiles.MaxRead"/>
    /// bytes are asked for at a time.</summary>
    public delegate bool ClusterRead(long cluster, int count, byte[] into);

    /// <summary>
    /// The deleted files and folders a drive's own records still name, as arrays (a drive in long use has hundreds of
    /// thousands): name, folder, size, dates, where the contents lay, and - after <see cref="Classify"/> - what became
    /// of those clusters.  Filled by the NTFS reader (NtfsMftScanner.Deleted.cs) and the FAT one (<see cref="FatDeleted"/>).
    /// Nothing here writes anything anywhere.
    /// </summary>
    public sealed unsafe class DeletedFiles
    {
        // Flags
        public const byte IsFolder = 1, Compressed = 2, Encrypted = 4, Sparse = 8;
        /// <summary>FAT: the chain of clusters was wiped with the file, so "one piece from its first cluster on" is assumed.</summary>
        public const byte OnePieceAssumed = 16;
        /// <summary>FAT: the first letter of an 8.3 name is overwritten when a file is deleted.</summary>
        public const byte FirstLetterLost = 32;
        /// <summary>FAT: whether the file lay in pieces around other files' clusters has been tried
        /// (<see cref="Recovery"/>); and it did - its own check sums say so.</summary>
        public const byte ReadingTried = 64, InPieces = 128;
        // Data: where the contents are
        public const byte NoData = 0, Resident = 1, Clusters = 2, Lost = 3;

        public int Count;
        public int[] Record;            // NTFS: the index record; FAT: a running number
        public int[] Parent;            // NTFS: the folder's record; FAT: the folder's number in Folders
        public ushort[] ParentSeq;      // NTFS: which use of that record the folder was
        public int[] NameStart;
        public ushort[] NameLen;
        public long[] Size, Allocated, Modified, Created;   // times: FILETIME, UTC
        /// <summary>Held while one of these files is read from the drive: one at a time (see <see cref="Recovery.Examine(DeletedFiles, int, int, ClusterRead, ClusterBits)"/>).</summary>
        internal readonly object ReadTurn = new object();
        /// <summary>How far the contents were ever written: past this a file reads as zeros, whatever its clusters
        /// hold (space set aside ahead of writing).  The size, for nearly every file.</summary>
        public long[] Written;
        /// <summary>Contents kept inside the record (<see cref="Resident"/>): where they are in <see cref="Inline"/>, -1 = not kept.</summary>
        public int[] InlineStart;
        public byte[] Inline = new byte[4096];
        public int InlineLength;
        /// <summary>The most a <see cref="ClusterRead"/> is asked for at once (bytes), unless one cluster is larger.</summary>
        public const int MaxRead = 1 << 20;

        // Preserve large sequential reads while allowing a short read before a bad cluster or on
        // a device which rejects a larger request. Only the named-file salvage path records a gap.
        internal static int ReadPrefix(ClusterRead read, long first, int count, byte[] into, bool allowGap = false)
        {
            while (!read(first, count, into))
            {
                if (count == 1)
                {
                    if (allowGap) return 0;
                    throw new System.IO.IOException($"cluster {first:N0} could not be read");
                }
                count /= 2;
            }
            return count;
        }
        public long[] Order;            // larger = changed later (NTFS: the record's log number; FAT: the time made)
        public long[] DeletedAt;        // FILETIME, UTC; 0 = not known (only Windows' record of changes knows it)
        public long DeletedOrModified(int i) => DeletedAt[i] > 0 ? DeletedAt[i] : Modified[i];
        public byte[] Flags, Data;
        public int[] RunStart, RunCount;
        public Verdict[] Class;
        public long[] ClustersHad, InUseNow, TakenLater;
        public char[] Names = new char[4096];
        public int NamesLength;

        // where the contents lay, all files' runs one after another
        public long[] RunLcn = new long[256], RunLen = new long[256];
        public int[] RunOwner = new int[256];
        public int Runs;
        ClusterIndex _clusterIndex;
        int _classifiedRuns = -1;
        bool _sweepTruncated;

        /// <summary>Per verdict: how many files, and their sizes added up.</summary>
        public readonly long[] CountBy = new long[8], BytesBy = new long[8];

        /// <summary>"C:" - what paths start with.</summary>
        public string Root = "X:";

        // NTFS: what the index says of every record, to put paths together from
        public const byte RecUnknown = 0, RecLive = 1, RecLiveFolder = 2, RecDeleted = 3, RecDeletedFolder = 4;
        public byte[] RecState;
        /// <summary>NTFS: the deletions Windows' record of changes still holds, when it could be read - it names
        /// deleted folders whose own record is gone.</summary>
        public DeleteJournal Journal;
        public int[] RecParent, RecNameStart;
        public ushort[] RecSeq, RecParentSeq, RecNameLen;
        public char[] RecNames;
        /// <summary>NTFS: for a record that was an item of the Recycle Bin ("$R..."), where the item came from - read
        /// from the bin's own note about it ("$I..."), deleted along with it when the bin was emptied.</summary>
        public readonly Dictionary<int, string> OriginalByRecord = new Dictionary<int, string>();

        // FAT: the folders by number, each with its whole path
        public List<string> Folders;
        public List<bool> FolderDeleted;

        public DeletedFiles(int capacity = 256) : this(capacity, false) { }

        internal DeletedFiles(int capacity, bool beforeMerge)
        {
            int n = Math.Max(16, capacity);
            Record = new int[n]; Parent = new int[n]; ParentSeq = new ushort[n]; NameStart = new int[n]; NameLen = new ushort[n];
            Size = new long[n]; Allocated = new long[n]; Modified = new long[n]; Created = new long[n]; Order = new long[n];
            Written = new long[n]; InlineStart = new int[n];
            Flags = new byte[n]; Data = new byte[n]; RunStart = new int[n]; RunCount = new int[n];
            // Classification and journal dates belong to the assembled list, never to a reader's part.
            if (beforeMerge) return;
            DeletedAt = new long[n]; Class = new Verdict[n];
            ClustersHad = new long[n]; InUseNow = new long[n]; TakenLater = new long[n];
        }

        void Grow()
        {
            int n = Record.Length * 2;
            Array.Resize(ref Record, n); Array.Resize(ref Parent, n); Array.Resize(ref ParentSeq, n); Array.Resize(ref NameStart, n); Array.Resize(ref NameLen, n);
            Array.Resize(ref Size, n); Array.Resize(ref Allocated, n); Array.Resize(ref Modified, n); Array.Resize(ref Created, n); Array.Resize(ref Order, n);
            Array.Resize(ref Written, n); Array.Resize(ref InlineStart, n);
            Array.Resize(ref Flags, n); Array.Resize(ref Data, n); Array.Resize(ref RunStart, n); Array.Resize(ref RunCount, n);
            if (Class == null) return;
            Array.Resize(ref DeletedAt, n); Array.Resize(ref Class, n);
            Array.Resize(ref ClustersHad, n); Array.Resize(ref InUseNow, n); Array.Resize(ref TakenLater, n);
        }

        // ------------------------------------------------------------------ filling

        public int StoreName(char* src, int len)
        {
            if (NamesLength + len > Names.Length) Array.Resize(ref Names, Math.Max(Names.Length * 2, NamesLength + len));
            int at = NamesLength;
            if (len > 0) fixed (char* dst = &Names[at]) Buffer.MemoryCopy(src, dst, len * 2, len * 2);
            NamesLength += len;
            return at;
        }

        public int StoreName(string s)
        {
            fixed (char* p = s) return StoreName(p, s.Length);
        }

        public int Add(int record, int parent, ushort parentSeq, int nameStart, int nameLen, long size, long allocated, long modified, long created, long order, byte flags, byte data)
        {
            if (Count == Record.Length) Grow();
            int i = Count++;
            Record[i] = record; Parent[i] = parent; ParentSeq[i] = parentSeq; NameStart[i] = nameStart; NameLen[i] = (ushort)nameLen;
            Size[i] = size; Allocated[i] = allocated; Modified[i] = modified; Created[i] = created; Order[i] = order;
            Flags[i] = flags; Data[i] = data;
            Written[i] = size;
            InlineStart[i] = -1;
            return i;
        }

        /// <summary>Keeps contents that lie inside a record (a few hundred bytes), so that they can be given back
        /// without reading the record again; returns where they were put.</summary>
        public int StoreInline(byte* src, int len)
        {
            if (InlineLength + len > Inline.Length) Array.Resize(ref Inline, Math.Max(Inline.Length * 2, InlineLength + len));
            int at = InlineLength;
            if (len > 0) fixed (byte* dst = &Inline[at]) Buffer.MemoryCopy(src, dst, len, len);
            InlineLength += len;
            return at;
        }

        /// <summary>The runs of file <paramref name="i"/> follow: one <see cref="AddRun"/> each, none of another file in between.</summary>
        public void BeginRuns(int i)
        {
            RunStart[i] = Runs;
            RunCount[i] = 0;
        }

        public void AddRun(int i, long lcn, long clusters)
        {
            if (Runs == RunLcn.Length)
            {
                Array.Resize(ref RunLcn, Runs * 2);
                Array.Resize(ref RunLen, Runs * 2);
                Array.Resize(ref RunOwner, Runs * 2);
            }
            if (Runs < _classifiedRuns) { _clusterIndex = null; _classifiedRuns = -1; }
            RunLcn[Runs] = lcn; RunLen[Runs] = clusters; RunOwner[Runs] = i;
            Runs++;
            RunCount[i]++;
        }

        /// <summary>The lists several readers filled, as one, in the order of the records (so that the result does not
        /// depend on which reader met which record).</summary>
        public static DeletedFiles Merge(IList<DeletedFiles> parts)
        {
            int total = 0;
            foreach (var p in parts) total += p.Count;
            var keys = new long[total];
            var from = new long[total];
            int k = 0;
            for (int p = 0; p < parts.Count; p++)
                for (int i = 0; i < parts[p].Count; i++)
                {
                    keys[k] = parts[p].Record[i];
                    from[k++] = ((long)p << 32) | (uint)i;
                }
            Array.Sort(keys, from);
            var d = new DeletedFiles(total);
            for (k = 0; k < total; k++)
            {
                var s = parts[(int)(from[k] >> 32)];
                int i = (int)from[k];
                int name;
                fixed (char* src = s.Names) name = d.StoreName(src + s.NameStart[i], s.NameLen[i]);
                int at = d.Add(s.Record[i], s.Parent[i], s.ParentSeq[i], name, s.NameLen[i], s.Size[i], s.Allocated[i], s.Modified[i], s.Created[i], s.Order[i], s.Flags[i], s.Data[i]);
                d.Written[at] = s.Written[i];
                if (s.InlineStart[i] >= 0)
                    fixed (byte* src = s.Inline) d.InlineStart[at] = d.StoreInline(src + s.InlineStart[i], (int)s.Size[i]);
                if (s.RunCount[i] == 0) continue;
                d.BeginRuns(at);
                for (int r = s.RunStart[i]; r < s.RunStart[i] + s.RunCount[i]; r++) d.AddRun(at, s.RunLcn[r], s.RunLen[r]);
            }
            return d;
        }

        internal static DeletedFiles MergeChunks(DeletedFiles[] parts)
        {
            // The readers hand back whole chunks in disk order. Their destinations, including names, contents
            // and cluster runs, are known before copying anything. A failed read leaves an empty slot.
            var offsets = new (int File, int Name, int Inline, int Run)[parts.Length];
            int total = 0, names = 0, bytes = 0, runs = 0;
            for (int k = 0; k < parts.Length; k++)
            {
                var s = parts[k];
                if (s == null) continue;
                offsets[k] = (total, names, bytes, runs);
                checked { total += s.Count; names += s.NamesLength; bytes += s.InlineLength; runs += s.Runs; }
            }
            var d = new DeletedFiles(total) { Count = total, NamesLength = names, InlineLength = bytes, Runs = runs };
            if (names > d.Names.Length) d.Names = new char[names];
            if (bytes > d.Inline.Length) d.Inline = new byte[bytes];
            if (runs > d.RunLcn.Length) { d.RunLcn = new long[runs]; d.RunLen = new long[runs]; d.RunOwner = new int[runs]; }
            Parallel.For(0, parts.Length, k =>
            {
                var s = parts[k];
                if (s == null) return;
                var at = offsets[k];
                Array.Copy(s.Names, 0, d.Names, at.Name, s.NamesLength);
                Array.Copy(s.Inline, 0, d.Inline, at.Inline, s.InlineLength);
                Array.Copy(s.RunLcn, 0, d.RunLcn, at.Run, s.Runs);
                Array.Copy(s.RunLen, 0, d.RunLen, at.Run, s.Runs);
                for (int i = 0; i < s.Count; i++)
                {
                    int j = at.File + i;
                    d.Record[j] = s.Record[i]; d.Parent[j] = s.Parent[i]; d.ParentSeq[j] = s.ParentSeq[i];
                    d.NameStart[j] = at.Name + s.NameStart[i]; d.NameLen[j] = s.NameLen[i];
                    d.Size[j] = s.Size[i]; d.Allocated[j] = s.Allocated[i]; d.Written[j] = s.Written[i];
                    d.Modified[j] = s.Modified[i]; d.Created[j] = s.Created[i]; d.Order[j] = s.Order[i];
                    d.Flags[j] = s.Flags[i]; d.Data[j] = s.Data[i];
                    d.InlineStart[j] = s.InlineStart[i] < 0 ? -1 : at.Inline + s.InlineStart[i];
                    d.RunCount[j] = s.RunCount[i];
                    if (s.RunCount[i] == 0) continue;
                    int start = d.RunStart[j] = at.Run + s.RunStart[i];
                    for (int r = 0; r < s.RunCount[i]; r++) d.RunOwner[start + r] = j;
                }
            });
            return d;
        }

        /// <summary>NTFS, after <see cref="Merge"/>: the file whose record this is, or -1.</summary>
        public int IndexOfRecord(int record)
        {
            int i = Array.BinarySearch(Record, 0, Count, record);
            return i < 0 ? -1 : i;
        }

        /// <summary>NTFS: the number file <paramref name="i"/> had in the index while it was there - its record
        /// number, and in the top 16 bits the use count (a record's count goes up when it is freed, so it is one
        /// below what the record says now).  0: not known.  A restore point finds the very file by it.</summary>
        public long Reference(int i)
        {
            if (RecSeq == null || Record[i] < 0 || Record[i] >= RecSeq.Length || RecSeq[Record[i]] == 0) return 0;
            return (uint)Record[i] | (long)(ushort)(RecSeq[Record[i]] - 1) << 48;
        }

        public string NameOf(int i) => new string(Names, NameStart[i], NameLen[i]);

        public bool Has(int i, byte flag) => (Flags[i] & flag) != 0;

        // ------------------------------------------------------------------ where it was

        /// <summary>The folder it was in is still there (or was put together from the Recycle Bin's own note).</summary>
        public const int PathKnown = 0;
        /// <summary>It was in a folder that is deleted too, whose record still names it.</summary>
        public const int PathThroughDeleted = 1;
        /// <summary>The record of the folder it was in belongs to something else now: only the name is known.</summary>
        public const int PathLost = 2;

        /// <summary>Where the file was, as far as the records still say (see the Path constants).</summary>
        public string PathOf(int i, out int kind)
        {
            string name = NameOf(i);
            if (Folders != null)
            {
                int f = Parent[i];
                kind = FolderDeleted[f] ? PathThroughDeleted : PathKnown;
                return Folders[f] + "\\" + name;
            }
            kind = PathKnown;
            if (RecState == null) return name;
            if (OriginalByRecord.TryGetValue(Record[i], out string original)) return original;
            return PathIn(name, Parent[i], ParentSeq[i], out kind);
        }

        /// <summary>NTFS: where something named <paramref name="name"/> was, given the record of the folder it was in
        /// (<paramref name="p"/>) and which use of that record the folder was (<paramref name="want"/>).</summary>
        public string PathIn(string name, int p, ushort want, out int kind)
        {
            kind = PathKnown;
            if (RecState == null) return name;
            var parts = new List<string> { name };
            string start = Root;
            for (int guard = 0; ; guard++)
            {
                if (p == 5) break;      // the root folder
                if (guard > 255 || p < 0 || p >= RecState.Length) { kind = PathLost; break; }
                // A record's use count goes up when it is freed: a folder still there has the count the name asks
                // for, a deleted one that count plus one.  Anything else is another file's or folder's record now.
                if (RecState[p] == RecLiveFolder && (want == 0 || RecSeq[p] == want)) { }
                else if (RecState[p] == RecDeletedFolder && (RecSeq[p] == (ushort)(want + 1) || RecSeq[p] == want))
                {
                    if (OriginalByRecord.TryGetValue(p, out string folder)) { start = folder; break; }
                    kind = PathThroughDeleted;
                }
                else if (Journal != null && Journal.Folder((uint)p | (long)want << 48, out string gone, out long above))
                {
                    // The record is another file's by now, but Windows' record of changes still says which folder
                    // was deleted from it, and where that one was.
                    kind = PathThroughDeleted;
                    parts.Add(gone);
                    p = (int)(above & 0x0000FFFFFFFFFFFFL);
                    want = (ushort)((ulong)above >> 48);
                    continue;
                }
                else { kind = PathLost; break; }
                parts.Add(new string(RecNames, RecNameStart[p], RecNameLen[p]));
                want = RecParentSeq[p];
                p = RecParent[p];
            }
            parts.Reverse();
            return (kind == PathLost ? "?" : start) + "\\" + string.Join("\\", parts);
        }

        // ------------------------------------------------------------------ what became of the clusters

        /// <summary>How much of the map of clusters is asked for at a time (1 MB: 8 million clusters).</summary>
        public const int WindowBytes = 1 << 20;

        static readonly byte[] Pop = MakePop();

        static byte[] MakePop()
        {
            var t = new byte[256];
            for (int i = 1; i < 256; i++) t[i] = (byte)(t[i >> 1] + (i & 1));
            return t;
        }

        internal static long CountSet(byte[] bits, long from, long to)
        {
            if (to <= from) return 0;
            if (from < 0 || to > bits.LongLength * 8) throw new ArgumentOutOfRangeException();
            int first = (int)(from >> 3), last = (int)((to - 1) >> 3);
            int beginMask = 255 << (int)(from & 7), endMask = 255 >> (7 - (int)((to - 1) & 7));
            if (first == last) return Pop[bits[first] & beginMask & endMask];
            long n = Pop[bits[first] & beginMask] + Pop[bits[last] & endMask];
            int i = first + 1;
            fixed (byte* data = bits)
            {
                for (; i <= last - 8; i += 8)
                {
                    ulong x = *(ulong*)(data + i);
                    x -= (x >> 1) & 0x5555555555555555UL;
                    x = (x & 0x3333333333333333UL) + ((x >> 2) & 0x3333333333333333UL);
                    n += (long)((((x + (x >> 4)) & 0x0F0F0F0F0F0F0F0FUL) * 0x0101010101010101UL) >> 56);
                }
            }
            for (; i < last; i++) n += Pop[bits[i]];
            return n;
        }

        /// <summary>
        /// Sorts every file into a <see cref="Verdict"/>.  The runs of all files are gone through once, in the order
        /// they lie on the drive: first against each other (two deleted files that both had a cluster: the one changed
        /// later is the one whose bytes are there), then against the map of clusters in use now, which is asked for
        /// only where a deleted file lay.
        /// </summary>
        public void Classify(ClusterBits inUse) => Classify(inUse, default);

        internal void Classify(ClusterBits inUse, System.Threading.CancellationToken ct, DeletedSearchProgress progress = null)
        {
            if (progress != null) progress.PhasePercent = 0;
            _clusterIndex = null;
            _classifiedRuns = -1;
            _sweepTruncated = false;
            Array.Clear(InUseNow, 0, Count);
            Array.Clear(TakenLater, 0, Count);
            Array.Clear(CountBy, 0, CountBy.Length);
            Array.Clear(BytesBy, 0, BytesBy.Length);
            int n = Runs;
            var order = new int[n];
            var keys = new long[n];
            for (int k = 0; k < n; k++) { order[k] = k; keys[k] = RunLcn[k]; }
            Array.Sort(keys, order);

            // 1. clusters two deleted files both had
            bool shared = false;
            var open = new List<int>();     // runs that reach past where the sweep is
            for (int k = 0; k < n; k++)
            {
                if ((k & 4095) == 0)
                {
                    WorkPause.Point(ct);
                    ct.ThrowIfCancellationRequested();
                    if (progress != null) progress.PhasePercent = (int)(100L * k / (2L * n + Count));
                }
                int r = order[k], o = RunOwner[r];
                long s = RunLcn[r], e = s + RunLen[r];
                for (int a = open.Count - 1; a >= 0; a--)
                {
                    int q = open[a], other = RunOwner[q];
                    long end = RunLcn[q] + RunLen[q];
                    if (end <= s) { open.RemoveAt(a); continue; }
                    if (other == o) continue;
                    shared = true;
                    long both = Math.Min(e, end) - s;
                    // no telling which was later: neither can be relied on
                    if (Order[o] <= Order[other]) TakenLater[o] += both;
                    if (Order[other] <= Order[o]) TakenLater[other] += both;
                }
                // very many runs over the same clusters: the list stays short, the one ending soonest goes
                if (open.Count >= 64)
                {
                    _sweepTruncated = true;
                    int soonest = 0;
                    for (int a = 1; a < open.Count; a++)
                        if (RunLcn[open[a]] + RunLen[open[a]] < RunLcn[open[soonest]] + RunLen[open[soonest]]) soonest = a;
                    open.RemoveAt(soonest);
                }
                open.Add(r);
            }

            // 2. clusters that are another file's now
            var outside = new bool[Count];
            var win = new byte[WindowBytes];
            long winFirst = 0, winCount = 0;
            for (int k = 0; k < n; k++)
            {
                int r = order[k], o = RunOwner[r];
                long c = RunLcn[r], e = c + RunLen[r];
                if ((k & 4095) == 0 && progress != null) progress.PhasePercent = (int)(100L * (n + (long)k) / (2L * n + Count));
                while (c < e)
                {
                    if (c < winFirst || c >= winFirst + winCount)
                    {
                        ct.ThrowIfCancellationRequested();
                        winFirst = c & ~7L;
                        winCount = c < 0 ? 0 : inUse(winFirst, win);
                        if (c >= winFirst + winCount) { outside[o] = true; winCount = 0; break; }
                    }
                    long upTo = Math.Min(e, winFirst + winCount);
                    InUseNow[o] += CountSet(win, c - winFirst, upTo - winFirst);
                    c = upTo;
                }
            }

            // 3. the verdicts
            for (int i = 0; i < Count; i++)
            {
                if ((i & 4095) == 0)
                {
                    WorkPause.Point(ct);
                    ct.ThrowIfCancellationRequested();
                    if (progress != null) progress.PhasePercent = (int)(100L * (2L * n + i) / (2L * n + Count));
                }
                long had = 0;
                for (int r = RunStart[i]; r < RunStart[i] + RunCount[i]; r++) had += RunLen[r];
                ClustersHad[i] = had;
                Verdict v;
                if ((Flags[i] & IsFolder) != 0) v = Verdict.Folder;
                else if (Data[i] == NoData) v = Verdict.Empty;
                else if (Data[i] == Resident) v = Verdict.InRecord;
                else if (Data[i] == Lost || outside[i]) v = Verdict.NotRecorded;
                else if (had == 0) v = Verdict.Empty;       // a sparse file that never had a cluster
                else if (InUseNow[i] >= had) v = Verdict.AllReused;
                else if (InUseNow[i] > 0) v = Verdict.PartlyReused;
                else if (TakenLater[i] > 0) v = Verdict.Superseded;
                else v = Verdict.AllFree;
                Class[i] = v;
                CountBy[(int)v]++;
                BytesBy[(int)v] += Size[i];
            }
            if (shared || _sweepTruncated) _clusterIndex = new ClusterIndex(this, order, ct);
            _classifiedRuns = Runs;
            if (progress != null) progress.PhasePercent = 100;
        }

        // The classification sweep already sorted the runs by physical cluster. Keep that order
        // on scans with shared extents, so each later file check can skip unrelated runs.
        sealed class ClusterIndex
        {
            const int Block = 64;
            readonly int[] _order;
            readonly long[] _end, _prefixEnd;
            public int Count => _order.Length;

            public ClusterIndex(DeletedFiles files, int[] order, System.Threading.CancellationToken ct)
            {
                _order = order;
                int blocks = (order.Length - 1) / Block + 1;
                _end = new long[blocks];
                _prefixEnd = new long[blocks];
                long prefix = 0;
                for (int b = 0; b < blocks; b++)
                {
                    if ((b & 63) == 0) { WorkPause.Point(ct); ct.ThrowIfCancellationRequested(); }
                    long end = 0;
                    int first = b * Block, stop = first + Math.Min(Block, order.Length - first);
                    for (int j = first; j < stop; j++)
                    {
                        int r = order[j];
                        end = Math.Max(end, files.RunLcn[r] + files.RunLen[r]);
                    }
                    _end[b] = end;
                    _prefixEnd[b] = prefix = Math.Max(prefix, end);
                }
            }

            public void Visit(DeletedFiles files, long start, long end, Action<int> visit)
            {
                int lo = 0, hi = _prefixEnd.Length;
                while (lo < hi)
                {
                    int mid = lo + (hi - lo) / 2;
                    if (_prefixEnd[mid] <= start) lo = mid + 1; else hi = mid;
                }
                for (int b = lo; b < _end.Length; b++)
                {
                    int first = b * Block;
                    if (files.RunLcn[_order[first]] >= end) break;
                    if (_end[b] <= start) continue;
                    int stop = first + Math.Min(Block, _order.Length - first);
                    for (int j = first; j < stop; j++)
                    {
                        int r = _order[j];
                        if (files.RunLcn[r] >= end) break;
                        visit(r);
                    }
                }
            }
        }


        /// <summary>
        /// Which of file <paramref name="i"/>'s clusters are not its own any more: in use by another file now, or had
        /// by a file that was deleted later.  Pairs (from, to), counted in the file's own clusters and in rising
        /// order.  What lies there is another file's contents: it is never read as this one's.
        /// </summary>
        public long[] NotItsOwn(int i, ClusterBits inUse)
        {
            int n = RunCount[i], first = RunStart[i];
            if (n == 0) return Array.Empty<long>();
            var before = new long[n + 1];       // per run: how many of the file's clusters lie before it
            for (int k = 0; k < n; k++) before[k + 1] = before[k] + RunLen[first + k];
            var from = new List<long>();
            var to = new List<long>();

            // in use now
            // A single short extent still gets a fresh map. One page already covers 32,768 clusters.
            int windowBytes = 1 << 16;
            if (n == 1 && RunLen[first] < windowBytes * 8 - 7)
                windowBytes = Math.Max(4096, (int)(RunLen[first] + (RunLcn[first] & 7) + 7) / 8);
            var win = new byte[windowBytes];
            long winFirst = 0, winCount = 0;
            for (int k = 0; k < n; k++)
            {
                long lcn = RunLcn[first + k], end = lcn + RunLen[first + k], open = -1;
                for (long c = lcn; c < end; c++)
                {
                    if (c < winFirst || c >= winFirst + winCount)
                    {
                        winFirst = c & ~7L;
                        winCount = c < 0 ? 0 : inUse(winFirst, win);
                        if (c >= winFirst + winCount) { winCount = 0; open = open < 0 ? c : open; c = end - 1; continue; }   // past the map: not to be read
                    }
                    bool used = (win[(c - winFirst) >> 3] >> (int)((c - winFirst) & 7) & 1) != 0;
                    if (used && open < 0) open = c;
                    else if (!used && open >= 0)
                    {
                        from.Add(before[k] + open - lcn); to.Add(before[k] + c - lcn);
                        open = -1;
                    }
                }
                if (open >= 0) { from.Add(before[k] + open - lcn); to.Add(before[k + 1]); }
            }

            // had by a file deleted later (or at a time that cannot be told apart: neither can be relied on)
            // A later FAT layout or a crowded classification sweep can contain overlaps that the
            // original verdict did not see. Check actual runs before trusting those bytes.
            if (TakenLater[i] > 0 || Runs != _classifiedRuns || _sweepTruncated)
            {
                var index = _clusterIndex;
                if (index != null && index.Count > Runs) index = null;
                for (int k = 0; k < n; k++)
                {
                    long start = RunLcn[first + k], end = start + RunLen[first + k], offset = before[k];
                    void Overlap(int r)
                    {
                        int other = RunOwner[r];
                        if (other == i || Order[i] > Order[other]) return;
                        // A proven fragmented FAT layout replaces its earlier contiguous guess.
                        if ((uint)(r - RunStart[other]) >= (uint)RunCount[other]) return;
                        long a = Math.Max(start, RunLcn[r]);
                        long b = Math.Min(end, RunLcn[r] + RunLen[r]);
                        if (a < b) { from.Add(offset + (a - start)); to.Add(offset + (b - start)); }
                    }
                    index?.Visit(this, start, end, Overlap);
                    // Trying a fragmented FAT reading can append runs and later roll them back.
                    for (int r = index?.Count ?? 0; r < Runs; r++) Overlap(r);
                }
            }

            // in rising order, stretches that touch joined
            var f = from.ToArray();
            var t = to.ToArray();
            Array.Sort(f, t);
            var pairs = new List<long>();
            for (int k = 0; k < f.Length; k++)
            {
                if (pairs.Count > 0 && f[k] <= pairs[pairs.Count - 1]) pairs[pairs.Count - 1] = Math.Max(pairs[pairs.Count - 1], t[k]);
                else { pairs.Add(f[k]); pairs.Add(t[k]); }
            }
            return pairs.ToArray();
        }

        // ------------------------------------------------------------------ are the bytes there?

        public sealed class SampleResult
        {
            public int Files, Zeros, FirstZero, Matches, Differs, OtherData, Unreadable;
            public long Bytes, Ms;
            /// <summary>One line per file read.</summary>
            public readonly List<string> Lines = new List<string>();
        }

        /// <summary>
        /// Reads the first and the last cluster of up to <paramref name="max"/> "all free" files, spread evenly over
        /// the list, and says what is in them: nothing but zeros (an SSD that erased them), the beginning a file of
        /// that type has, the beginning of something else, or data that cannot be told either way.  Only the part of
        /// each cluster that was the file's is looked at.  The bytes are looked at and dropped - none is kept or written.
        /// </summary>
        public SampleResult Sample(int max, int clusterSize, ClusterRead read)
        {
            var sw = Stopwatch.StartNew();
            var res = new SampleResult();
            var free = new List<int>();
            for (int i = 0; i < Count; i++)
                if (Class[i] == Verdict.AllFree && ClustersHad[i] > 0 && Size[i] > 0) free.Add(i);
            if (free.Count == 0 || max <= 0) return res;
            double step = Math.Max(1.0, (double)free.Count / max);
            var first = new byte[clusterSize];
            var last = new byte[clusterSize];
            for (double at = 0; (int)at < free.Count && res.Files < max; at += step)
            {
                int i = free[(int)at];
                int lastRun = RunStart[i] + RunCount[i] - 1;
                long firstCluster = RunLcn[RunStart[i]], lastCluster = RunLcn[lastRun] + RunLen[lastRun] - 1;
                // how much of each of the two clusters was the file's (a file smaller than what was set aside for it
                // ends before its last cluster; then that one is not looked at)
                long inLast = Size[i] - (ClustersHad[i] - 1) * (long)clusterSize;
                int firstBytes = (int)Math.Min(Size[i], clusterSize), lastBytes = inLast > 0 ? (int)Math.Min(inLast, clusterSize) : 0;
                res.Files++;
                res.Bytes += Size[i];
                string name = PathOf(i, out _);
                if (!read(firstCluster, 1, first) || (lastBytes > 0 && lastCluster != firstCluster && !read(lastCluster, 1, last)))
                {
                    res.Unreadable++;
                    res.Lines.Add("could not be read      " + Describe(i, name));
                    continue;
                }
                bool firstZero = AllZero(first, 0, firstBytes);
                bool lastZero = lastBytes == 0 || lastCluster == firstCluster ? firstZero : AllZero(last, 0, lastBytes);
                int signature = FileSignatures.Check(name, first, firstBytes);
                string what;
                if (firstZero && lastZero) { res.Zeros++; what = "only zeros"; }
                else if (firstZero) { res.FirstZero++; what = "zeros at the start"; }
                else if (signature == FileSignatures.Matches) { res.Matches++; what = "starts as its type does"; }
                else if (signature == FileSignatures.Differs) { res.Differs++; what = "starts as something else"; }
                else { res.OtherData++; what = "data, type not checked"; }
                res.Lines.Add($"{what,-23}" + Describe(i, name));
            }
            res.Ms = sw.ElapsedMilliseconds;
            return res;
        }

        internal static bool AllZero(byte[] bytes, int start, int count)
        {
            fixed (byte* buffer = bytes)
            {
                byte* p = buffer + start, end = p + count;
                while (end - p >= 8)
                {
                    if (*(ulong*)p != 0) return false;
                    p += 8;
                }
                while (p < end) if (*p++ != 0) return false;
                return true;
            }
        }

        /// <summary>One row of a report: size, when it was last changed, where it was.</summary>
        public string Describe(int i, string path = null)
        {
            var sb = new StringBuilder();
            sb.Append($"{Format.Bytes(Size[i]),10}  {Day(Modified[i])}  {path ?? PathOf(i, out _)}");
            if (Has(i, Compressed)) sb.Append("  [compressed]");
            if (Has(i, Encrypted)) sb.Append("  [encrypted]");
            if (Has(i, Sparse)) sb.Append("  [sparse]");
            if (Has(i, OnePieceAssumed)) sb.Append("  [if it was in one piece]");
            if (Has(i, FirstLetterLost)) sb.Append("  [first letter lost]");
            if (Class[i] == Verdict.PartlyReused && ClustersHad[i] > 0) sb.Append($"  [{InUseNow[i] * 100 / ClustersHad[i]}% reused]");
            if (DeletedAt[i] != 0) sb.Append("  deleted " + Day(DeletedAt[i], minutes: true));
            return sb.ToString();
        }

        public static string Day(long fileTime, bool minutes = false)
        {
            if (fileTime <= 0) return minutes ? "?" : "          ";
            try { return DateTime.FromFileTimeUtc(fileTime).ToLocalTime().ToString(minutes ? "yyyy-MM-dd HH:mm" : "yyyy-MM-dd"); }
            catch (ArgumentOutOfRangeException) { return minutes ? "?" : "          "; }
        }
    }
}
