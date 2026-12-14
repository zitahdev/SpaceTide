using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Spacetide.Core.Scanning
{
    // Workers publish whole directories or MFT chunks only after their names and metadata are committed.
    internal sealed unsafe class LiveRecords
    {
        readonly TreeBuilder _source;
        readonly int _root;
        readonly string _path;
        readonly NativeGrowBuffer<ushort> _sequence, _parentSequence;
        readonly Func<(int Start, int Count)[]> _directoryRanges;
        readonly List<(int Start, int Count)> _ranges = new List<(int, int)>();
        readonly object _capture = new object();
        bool _closed;

        internal LiveRecords(TreeBuilder source, int root, string path, NativeGrowBuffer<ushort> sequence = null,
            NativeGrowBuffer<ushort> parentSequence = null, Func<(int Start, int Count)[]> directoryRanges = null)
        {
            _source = source;
            _root = root;
            _path = path;
            _sequence = sequence;
            _parentSequence = parentSequence;
            _directoryRanges = directoryRanges;
        }

        internal void Publish(int start, int count)
        {
            if (count > 0) lock (_ranges) _ranges.Add((start, count));
        }

        internal void Close() { lock (_capture) _closed = true; }

        internal FileTree Read(SizeMetric metric, int days, CancellationToken token, IDictionary<string, FileTree> listings)
        {
            TreeBuilder copy = null;
            try
            {
                lock (_capture)
                {
                    if (_closed) return null;
                    (int Start, int Count)[] ranges;
                    if (_directoryRanges != null)
                    {
                        ranges = _directoryRanges();
                        if (ranges == null) return null;
                    }
                    else lock (_ranges) ranges = _ranges.ToArray();
                    int n = _root + 1;
                    foreach (var range in ranges) n = Math.Max(n, range.Start + range.Count);
                    _source.BeginWrite();
                    try
                    {
                        int chars = Math.Min(_source.NamesLength, _source.Names.Capacity);
                        int wide = Math.Min(_source.WideLength, _source.WideNames.Capacity);
                        copy = new TreeBuilder(n + 1, chars + _path.Length, false);
                        copy.SetCount(n);
                        copy.ReserveNames(chars);
                        copy.ReserveWide(wide);
                        // The validity flags below are the publication boundary. Bulk-copying the columns
                        // avoids six small copies for every directory. Unpublished slots stay unreachable.
                        if (n < 200_000)
                        {
                            if (chars > 0) NativeArray<byte>.CopyMemory(_source.Names.Ptr, copy.Names.Ptr, chars);
                            if (wide > 0) NativeArray<char>.CopyMemory(_source.WideNames.Ptr, copy.WideNames.Ptr, (long)wide * sizeof(char));
                            NativeArray<int>.CopyMemory(_source.Parent.Ptr, copy.Parent.Ptr, (long)n * sizeof(int));
                            NativeArray<int>.CopyMemory(_source.NameStart.Ptr, copy.NameStart.Ptr, (long)n * sizeof(int));
                            NativeArray<ushort>.CopyMemory(_source.NameLen.Ptr, copy.NameLen.Ptr, (long)n * sizeof(ushort));
                            NativeArray<long>.CopyMemory(_source.Size.Ptr, copy.Size.Ptr, (long)n * sizeof(long));
                            NativeArray<long>.CopyMemory(_source.Alloc.Ptr, copy.Alloc.Ptr, (long)n * sizeof(long));
                            NativeArray<long>.CopyMemory(_source.Modified.Ptr, copy.Modified.Ptr, (long)n * sizeof(long));
                        }
                        else
                        {
                            var dst = copy;
                            Parallel.Invoke(
                                () => { if (chars > 0) NativeArray<byte>.CopyMemory(_source.Names.Ptr, dst.Names.Ptr, chars); },
                                () => { if (wide > 0) NativeArray<char>.CopyMemory(_source.WideNames.Ptr, dst.WideNames.Ptr, (long)wide * sizeof(char)); },
                                () => NativeArray<int>.CopyMemory(_source.Parent.Ptr, dst.Parent.Ptr, (long)n * sizeof(int)),
                                () => NativeArray<int>.CopyMemory(_source.NameStart.Ptr, dst.NameStart.Ptr, (long)n * sizeof(int)),
                                () => NativeArray<ushort>.CopyMemory(_source.NameLen.Ptr, dst.NameLen.Ptr, (long)n * sizeof(ushort)),
                                () => NativeArray<long>.CopyMemory(_source.Size.Ptr, dst.Size.Ptr, (long)n * sizeof(long)),
                                () => NativeArray<long>.CopyMemory(_source.Alloc.Ptr, dst.Alloc.Ptr, (long)n * sizeof(long)),
                                () => NativeArray<long>.CopyMemory(_source.Modified.Ptr, dst.Modified.Ptr, (long)n * sizeof(long)));
                        }
                        NodeFlags* srcFlags = _source.Flags.Ptr, dstFlags = copy.Flags.Ptr;
                        foreach (var range in ranges)
                        {
                            token.ThrowIfCancellationRequested();
                            int s = range.Start, c = range.Count;
                            if (c > 0) Buffer.MemoryCopy(srcFlags + s, dstFlags + s, (long)c * sizeof(NodeFlags), (long)c * sizeof(NodeFlags));
                        }
                    }
                    finally { _source.EndWrite(); }
                    if (_sequence != null) KeepRootedRecords(copy, ranges);
                }
                copy.Parent[_root] = -1;
                copy.Flags[_root] = NodeFlags.Exists | NodeFlags.Directory;
                copy.SetName(_root, _path);
                LiveScan.AddListings(copy, _root, _path, listings);
                // Transient live-browsing snapshots are replaced every few seconds; keep them on fast VirtualAlloc
                // instead of creating and deleting temporary NTFS mappings while the drive is still being read.
                var tree = FileTree.Build(copy, _root, _path, metric, days, preferFileBacked: false);
                copy = null;
                return tree;
            }
            finally { copy?.Dispose(); }
        }

        // A parent may be in a later chunk, or its record number may have been reused.
        // Only names with a complete path to this volume root can be exposed as actionable search results.
        void KeepRootedRecords(TreeBuilder b, (int Start, int Count)[] ranges)
        {
            int n = b.Count;
            using (var stateBuf = new NativeScratch<byte>(n))
            {
                byte* state = stateBuf.Ptr;
                int* parent = b.Parent.Ptr;
                ushort* nameLen = b.NameLen.Ptr;
                NodeFlags* flags = b.Flags.Ptr;
                ushort* seq = _sequence.Ptr, parentSeq = _parentSequence.Ptr;
                state[_root] = 2;
                foreach (var range in ranges)
                    for (int i = range.Start; i < range.Start + range.Count; i++)
                    {
                        if (state[i] != 0 || (flags[i] & NodeFlags.Exists) == 0) continue;
                        int v = i;
                        while (state[v] == 0)
                        {
                            state[v] = 1;
                            int p = parent[v];
                            if (nameLen[v] == 0 || (uint)p >= (uint)n ||
                                (p != _root && (flags[p] & (NodeFlags.Exists | NodeFlags.Directory)) != (NodeFlags.Exists | NodeFlags.Directory)) ||
                                (parentSeq[v] != 0 && seq[p] != parentSeq[v])) { v = -1; break; }
                            v = p;
                        }
                        byte result = v >= 0 && state[v] == 2 ? (byte)2 : (byte)3;
                        for (v = i; (uint)v < (uint)n && state[v] == 1; v = parent[v])
                        {
                            state[v] = result;
                            if (result == 3) flags[v] = NodeFlags.None;
                        }
                    }
            }
        }
    }
}
