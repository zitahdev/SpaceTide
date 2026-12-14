using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Spacetide.Core
{
    /// <summary>
    /// Concurrent, growable unmanaged struct-of-arrays node store used while scanning. Writers reserve id and name
    /// ranges with a single interlocked add per directory (or MFT chunk) and then write their slots under a shared
    /// lock; growth takes the exclusive lock. Backing columns live in <see cref="NativeGrowBuffer{T}"/> off the .NET
    /// Large Object Heap so multi-million-file scans never build LOH pressure and release memory deterministically.
    /// </summary>
    public sealed unsafe class TreeBuilder : IDisposable
    {
        readonly ReaderWriterLockSlim _rw = new ReaderWriterLockSlim(LockRecursionPolicy.NoRecursion);
        public NativeGrowBuffer<int> Parent;
        public NativeGrowBuffer<long> Size;
        public NativeGrowBuffer<long> Alloc;
        public NativeGrowBuffer<long> Modified;
        public NativeGrowBuffer<int> NameStart;
        public NativeGrowBuffer<ushort> NameLen;
        public NativeGrowBuffer<NodeFlags> Flags;
        public NativeGrowBuffer<long> FileId;      // optional: file ids for hard-link detection (directory-enumeration scanner)
        /// <summary>The names, one byte a letter (<see cref="FileTree.Names"/>).</summary>
        public NativeGrowBuffer<byte> Names;
        /// <summary>Names with a letter beyond U+00FF; their NameStart is the complement of their start here.</summary>
        public NativeGrowBuffer<char> WideNames;
        int _count, _cap, _nameLen, _nameCap, _wideLen, _wideCap;
        int _disposed;

        const int MaxNameChars = 0x7FFFFFC7; // keeps compatibility with saved name offsets
        const int MaxWideChars = 0x3FFFFFDF; // ~1G chars

        public TreeBuilder(int nodeCapacity, int nameCapacity, bool trackFileIds)
        {
            _cap = Math.Max(16, nodeCapacity);
            int nameCap = Math.Max(4096, nameCapacity);
            // Temporary scan buffers are disposed deterministically inside FileTree.Build; keep them on fast
            // 64-bit VirtualAlloc with generous MEM_RESERVE ranges (zero RAM/commit until committed) so even
            // 50M+ file drives never pay NTFS temp-file fault overhead or copy-on-grow during scanning.
            bool small = _cap < 4096;
            long node4Reserve = small ? (1L << 20) : (512L << 20);
            long node8Reserve = small ? (2L << 20) : (1024L << 20);
            long node2Reserve = small ? (512L << 10) : (256L << 20);
            long nameReserve = nameCap < 65536 ? (4L << 20) : (2048L << 20);
            long wideReserve = small ? (64L << 10) : (64L << 20);
            Parent = new NativeGrowBuffer<int>(_cap, node4Reserve, preferFileBacked: false);
            Size = new NativeGrowBuffer<long>(_cap, node8Reserve, preferFileBacked: false);
            Alloc = new NativeGrowBuffer<long>(_cap, node8Reserve, preferFileBacked: false);
            Modified = new NativeGrowBuffer<long>(_cap, node8Reserve, preferFileBacked: false);
            NameStart = new NativeGrowBuffer<int>(_cap, node4Reserve, preferFileBacked: false);
            NameLen = new NativeGrowBuffer<ushort>(_cap, node2Reserve, preferFileBacked: false);
            Flags = new NativeGrowBuffer<NodeFlags>(_cap, node4Reserve, preferFileBacked: false);
            if (trackFileIds) FileId = new NativeGrowBuffer<long>(_cap, node8Reserve, preferFileBacked: false);
            Names = new NativeGrowBuffer<byte>(nameCap, nameReserve, preferFileBacked: false);
            WideNames = new NativeGrowBuffer<char>(64, wideReserve, preferFileBacked: false);
            _nameCap = Names.Capacity;
            _wideCap = WideNames.Capacity;
        }

        /// <summary>When set, the name pool grows by this many letters at a time instead of doubling (a refresh
        /// adds little to a pool that is already large).</summary>
        public int NameGrowth;

        // Used once, under the write lock, by a full MFT scan without a prior size hint.
        internal Func<int, long> EstimateNameCapacity;

        public int Count => Volatile.Read(ref _count);
        public int NamesLength => Volatile.Read(ref _nameLen);
        public int WideLength => Volatile.Read(ref _wideLen);

        /// <summary>
        /// A builder holding a copy of an existing scan, with room to append, for refreshing it. Entries that are not
        /// reachable in <paramref name="t"/> (deleted during the session) are dropped, and folders get their totals
        /// reset to zero so <see cref="FileTree.Build"/> can add them up again (folder Modified is left as it is).
        /// </summary>
        public static TreeBuilder FromTree(FileTree t, int extraNodes, int extraNameChars)
        {
            int n = t.Count;
            var b = new TreeBuilder(n + extraNodes, t.Names.Length + extraNameChars, trackFileIds: t.FileId != null);
            try
            {
                if (t.WideNames.Length > 0)
                {
                    b.WideNames.EnsureCapacity(t.WideNames.Length);
                    b._wideCap = b.WideNames.Capacity;
                }
                if (n < 200_000)
                {
                    if (n > 0)
                    {
                        NativeArray<int>.CopyMemory(t.Parent.Ptr, b.Parent.Ptr, (long)n * sizeof(int));
                        t.Size.CopyTo(b.Size.Ptr, n);
                        t.Alloc.CopyTo(b.Alloc.Ptr, n);
                        NativeArray<long>.CopyMemory(t.Modified.Ptr, b.Modified.Ptr, (long)n * sizeof(long));
                        NativeArray<int>.CopyMemory(t.NameStart.Ptr, b.NameStart.Ptr, (long)n * sizeof(int));
                        t.NameLen.CopyTo(b.NameLen.Ptr, n);
                        t.Flags.CopyTo(b.Flags.Ptr, n);
                        if (t.FileId != null) t.FileId.CopyTo(b.FileId.Ptr, n);
                    }
                    if (t.Names.Length > 0) NativeArray<byte>.CopyMemory(t.Names.Ptr, b.Names.Ptr, t.Names.Length);
                    if (t.WideNames.Length > 0) NativeArray<char>.CopyMemory(t.WideNames.Ptr, b.WideNames.Ptr, (long)t.WideNames.Length * sizeof(char));
                }
                else
                {
                    Parallel.Invoke(
                        () => NativeArray<int>.CopyMemory(t.Parent.Ptr, b.Parent.Ptr, (long)n * sizeof(int)),
                        () => t.Size.CopyTo(b.Size.Ptr, n),
                        () => t.Alloc.CopyTo(b.Alloc.Ptr, n),
                        () => NativeArray<long>.CopyMemory(t.Modified.Ptr, b.Modified.Ptr, (long)n * sizeof(long)),
                        () => NativeArray<int>.CopyMemory(t.NameStart.Ptr, b.NameStart.Ptr, (long)n * sizeof(int)),
                        () => t.NameLen.CopyTo(b.NameLen.Ptr, n),
                        () => t.Flags.CopyTo(b.Flags.Ptr, n),
                        () => { if (t.FileId != null) t.FileId.CopyTo(b.FileId.Ptr, n); },
                        () => { if (t.Names.Length > 0) NativeArray<byte>.CopyMemory(t.Names.Ptr, b.Names.Ptr, t.Names.Length); },
                        () => { if (t.WideNames.Length > 0) NativeArray<char>.CopyMemory(t.WideNames.Ptr, b.WideNames.Ptr, (long)t.WideNames.Length * sizeof(char)); });
                }
                b._count = n;
                b._nameLen = t.Names.Length;
                b._wideLen = t.WideNames.Length;
                var alive = t.AllReachable ? null : t.Reachable();
                NodeFlags* flags = b.Flags.Ptr;
                long* size = b.Size.Ptr;
                long* alloc = b.Alloc.Ptr;
                if (alive == null)
                {
                    for (int i = 0; i < n; i++)
                        if ((flags[i] & NodeFlags.Directory) != 0) { size[i] = 0; alloc[i] = 0; }
                }
                else
                {
                    for (int i = 0; i < n; i++)
                    {
                        if (!alive[i]) { flags[i] = NodeFlags.None; continue; }
                        if ((flags[i] & NodeFlags.Directory) != 0) { size[i] = 0; alloc[i] = 0; }
                    }
                }
                return b;
            }
            catch
            {
                b.Dispose();
                throw;
            }
        }

        /// <summary>Use a fixed id space (the MFT scanner uses record numbers as node ids).</summary>
        public void SetCount(int count)
        {
            EnsureNodes(count);
            Volatile.Write(ref _count, count);
        }

        /// <summary>Reserves <paramref name="n"/> consecutive node ids. Must not be called inside BeginWrite/EndWrite.</summary>
        public int ReserveNodes(int n)
        {
            int start = Interlocked.Add(ref _count, n) - n;
            EnsureNodes(start + n);
            return start;
        }

        /// <summary>Like <see cref="ReserveNodes"/> but grows the arrays to exactly the required size (one-off appends).</summary>
        public int ReserveNodesExact(int n)
        {
            int start = Interlocked.Add(ref _count, n) - n;
            EnsureNodes(start + n, exact: true);
            return start;
        }

        /// <summary>Reserves letters in the one-byte pool. Must not be called inside BeginWrite/EndWrite.</summary>
        public int ReserveNames(int chars)
        {
            int start = Interlocked.Add(ref _nameLen, chars) - chars;
            if (start < 0 || start > MaxNameChars - chars)
                throw new OutOfMemoryException("Too many file names for one scan (name pool limit reached).");
            EnsureNames(start + chars);
            return start;
        }

        /// <summary>Reserves letters in the two-byte pool (a name's NameStart is the complement of the start
        /// returned). Must not be called inside BeginWrite/EndWrite.</summary>
        public int ReserveWide(int chars)
        {
            if (chars == 0) return Volatile.Read(ref _wideLen);
            int start = Interlocked.Add(ref _wideLen, chars) - chars;
            if (start < 0 || start > MaxWideChars - chars)
                throw new OutOfMemoryException("Too many file names for one scan (name pool limit reached).");
            if (start + chars > Volatile.Read(ref _wideCap))
            {
                _rw.EnterWriteLock();
                try
                {
                    if (start + chars > _wideCap)
                    {
                        int newCap = (int)Math.Min(Math.Max((long)start + chars, (long)_wideCap * 2), MaxWideChars);
                        WideNames.EnsureCapacity(newCap);
                        Volatile.Write(ref _wideCap, WideNames.Capacity);
                    }
                }
                finally { _rw.ExitWriteLock(); }
            }
            return start;
        }

        public void BeginWrite() => _rw.EnterReadLock();
        public void EndWrite() => _rw.ExitReadLock();

        void EnsureNodes(int needed, bool exact = false)
        {
            if (needed <= Volatile.Read(ref _cap)) return;
            _rw.EnterWriteLock();
            try
            {
                if (needed <= _cap) return;
                long grown = _cap >= 2_000_000 ? (long)_cap + (_cap >> 1) : (long)_cap * 2;
                long grow = exact ? needed : Math.Max((long)needed, grown);
                int newCap = (int)Math.Min(grow, int.MaxValue - 64);
                if (_cap < 200_000)
                {
                    Parent.EnsureCapacity(newCap);
                    Size.EnsureCapacity(newCap);
                    Alloc.EnsureCapacity(newCap);
                    Modified.EnsureCapacity(newCap);
                    NameStart.EnsureCapacity(newCap);
                    NameLen.EnsureCapacity(newCap);
                    Flags.EnsureCapacity(newCap);
                    FileId?.EnsureCapacity(newCap);
                }
                else
                {
                    Parallel.Invoke(
                        () => Parent.EnsureCapacity(newCap), () => Size.EnsureCapacity(newCap), () => Alloc.EnsureCapacity(newCap),
                        () => Modified.EnsureCapacity(newCap), () => NameStart.EnsureCapacity(newCap), () => NameLen.EnsureCapacity(newCap),
                        () => Flags.EnsureCapacity(newCap), () => FileId?.EnsureCapacity(newCap));
                }
                Volatile.Write(ref _cap, newCap);
            }
            finally { _rw.ExitWriteLock(); }
        }

        void EnsureNames(int needed)
        {
            if (needed <= Volatile.Read(ref _nameCap)) return;
            _rw.EnterWriteLock();
            try
            {
                if (needed <= _nameCap) return;
                long grow = Math.Max((long)needed, NameGrowth > 0 ? (long)_nameCap + NameGrowth : (long)_nameCap * 2);
                if (EstimateNameCapacity != null)
                {
                    grow = Math.Max(needed, EstimateNameCapacity(needed));
                    EstimateNameCapacity = null;
                }
                int newCap = (int)Math.Min(grow, MaxNameChars);
                Names.EnsureCapacity(newCap);
                Volatile.Write(ref _nameCap, Names.Capacity);
            }
            finally { _rw.ExitWriteLock(); }
        }

        internal void CopyNamesFrom(byte[] src, int srcIndex, int dstIndex, int count) =>
            Names.CopyFrom(src, srcIndex, dstIndex, count);

        internal void CopyWideFrom(char[] src, int srcIndex, int dstIndex, int count) =>
            WideNames.CopyFrom(src, srcIndex, dstIndex, count);

        /// <summary>Single-threaded helper: appends one node.</summary>
        public int AddNode(int parent, string name, NodeFlags flags)
        {
            int id = ReserveNodes(1);
            SetName(id, name);
            BeginWrite();
            try
            {
                Parent[id] = parent;
                Flags[id] = flags | NodeFlags.Exists;
            }
            finally { EndWrite(); }
            return id;
        }

        public void SetName(int id, string name)
        {
            if (name.Length > ushort.MaxValue) name = name.Substring(0, ushort.MaxValue);
            bool narrow = Letters.Narrow(name);
            int start = narrow ? ReserveNames(name.Length) : ReserveWide(name.Length);
            BeginWrite();
            try
            {
                if (narrow) Letters.CopyNarrow(name, 0, Names.Ptr + start, name.Length);
                else if (name.Length > 0)
                {
                    fixed (char* sp = name)
                        Buffer.MemoryCopy(sp, WideNames.Ptr + start, (long)name.Length * sizeof(char), (long)name.Length * sizeof(char));
                }
                NameStart[id] = narrow ? start : ~start;
                NameLen[id] = (ushort)name.Length;
            }
            finally { EndWrite(); }
        }

        /// <summary>A letter of a name, from whichever pool holds it.</summary>
        internal char LetterAt(int start, int i) => start >= 0 ? (char)Names[start + i] : WideNames[~start + i];

        /// <summary>The name of an entry as a string.</summary>
        public string NameOf(int id)
        {
            BeginWrite();
            try { return Letters.Text(Names.Ptr, WideNames.Ptr, NameStart[id], NameLen[id]); }
            finally { EndWrite(); }
        }

        /// <summary>Builds a path by walking parents (usable before the tree is finalized).</summary>
        public string PathOf(int id, int root, string rootPath)
        {
            var parts = new List<string>();
            BeginWrite();
            try
            {
                int guard = 0;
                for (int v = id; v != root && v >= 0 && guard < 4096; v = Parent[v], guard++)
                    parts.Add(Letters.Text(Names.Ptr, WideNames.Ptr, NameStart[v], NameLen[v]));
            }
            finally { EndWrite(); }
            var sb = new StringBuilder(rootPath);
            for (int i = parts.Count - 1; i >= 0; i--)
            {
                if (sb.Length > 0 && sb[sb.Length - 1] != '\\') sb.Append('\\');
                sb.Append(parts[i]);
            }
            return sb.ToString();
        }

        public bool NameIs(int id, string s)
        {
            BeginWrite();
            try { return NameIsUnlocked(id, s); }
            finally { EndWrite(); }
        }

        internal bool NameIsUnlocked(int id, string s)
        {
            if (NameLen[id] != s.Length) return false;
            int start = NameStart[id];
            for (int i = 0; i < s.Length; i++)
            {
                char c = start >= 0 ? (char)Names[start + i] : WideNames[~start + i];
                if (char.ToUpperInvariant(c) != char.ToUpperInvariant(s[i])) return false;
            }
            return true;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Parent?.Dispose(); Parent = null;
            Size?.Dispose(); Size = null;
            Alloc?.Dispose(); Alloc = null;
            Modified?.Dispose(); Modified = null;
            NameStart?.Dispose(); NameStart = null;
            NameLen?.Dispose(); NameLen = null;
            Flags?.Dispose(); Flags = null;
            FileId?.Dispose(); FileId = null;
            Names?.Dispose(); Names = null;
            WideNames?.Dispose(); WideNames = null;
            _rw.Dispose();
        }
    }
}
