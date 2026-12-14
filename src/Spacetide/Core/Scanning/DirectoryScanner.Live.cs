using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace Spacetide.Core.Scanning
{
    public sealed unsafe partial class DirectoryScanner
    {
        struct LiveFolder
        {
            public int Node, Start, Count, Revision, Pending;
            public long Bytes;
        }

        // Each directory publishes one contiguous range after writing it. Readers never touch reserved, unwritten slots.
        List<LiveFolder> _listed;
        readonly Dictionary<int, LiveFolder> _totals = new Dictionary<int, LiveFolder>();
        int _indexed;
        readonly Stack<Work> _priority = new Stack<Work>();
        int _preferred = -1;
        string _preferredPath;
        string[] _segments;
        int _nextSegment, _ancestor;

        // Resolve the part of the route already published. As each missing ancestor is listed,
        // its child on the route goes straight to the front of the queue.
        void UpdatePreference(string path)
        {
            if (ReferenceEquals(path, _preferredPath)) return;
            _preferredPath = path;
            _ancestor = _root;
            _nextSegment = 0;
            _segments = path != null && ScanSet.Contains(_rootPath, path)
                ? path.Substring(_rootPath.TrimEnd('\\').Length).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries) : null;
            if (_segments != null)
                foreach (var folder in _listed)
                {
                    if (_nextSegment == _segments.Length) break;
                    FollowRoute(folder);
                }
            Prefer(_ancestor);
        }

        void FollowRoute(LiveFolder folder)
        {
            if (folder.Node != _ancestor || _segments == null || _nextSegment == _segments.Length) return;
            int child = FindFolderChild(folder, _segments[_nextSegment]);
            _nextSegment = child < 0 ? _segments.Length : _nextSegment + 1;
            _ancestor = child < 0 ? _root : child;
        }

        int FindFolderChild(LiveFolder folder, string name)
        {
            _b.BeginWrite();
            try
            {
                for (int i = folder.Start; i < folder.Start + folder.Count; i++)
                    if ((_b.Flags[i] & (NodeFlags.Directory | NodeFlags.Junction)) == NodeFlags.Directory && _b.NameIsUnlocked(i, name)) return i;
                return -1;
            }
            finally { _b.EndWrite(); }
        }

        void PublishFolder(int node, Worker w, int queued)
        {
            var folder = new LiveFolder { Node = node, Start = w.ListedStart, Count = w.ListedCount, Bytes = w.ListedBytes,
                Pending = queued, Revision = 1 };
            _listed.Add(folder);
            if (_segments != null && _nextSegment < _segments.Length && node == _ancestor)
            {
                FollowRoute(folder);
                Prefer(_ancestor);
            }
        }

        (int Start, int Count)[] PublishedRanges()
        {
            lock (_q)
            {
                if (_listed == null) return null;
                var ranges = new (int, int)[_listed.Count];
                for (int i = 0; i < ranges.Length; i++) ranges[i] = (_listed[i].Start, _listed[i].Count);
                return ranges;
            }
        }

        bool InPreferredFolder(int id)
        {
            if (_preferred < 0) return false;
            _b.BeginWrite();
            try
            {
                for (; id >= 0; id = _b.Parent[id]) if (id == _preferred) return true;
                return false;
            }
            finally { _b.EndWrite(); }
        }

        void Prefer(int id)
        {
            if (id == _root) id = -1;
            if (_preferred == id) return;
            _preferred = id;
            while (_priority.Count > 0) _stack.Push(_priority.Pop());
            if (id < 0) return;
            var pending = _stack.ToArray();
            _stack.Clear();
            for (int i = pending.Length - 1; i >= 0; i--)
                (InPreferredFolder(pending[i].Id) ? _priority : _stack).Push(pending[i]);
        }

        // Called away from the dispatcher. Only the open folder is copied; the full tree is built once at the end.
        internal FileTree Browse(string path, ref int revision, out bool[] complete)
        {
            _p.Live.PreferredPath = path;
            // Scan workers append one range. Only a browser asks for totals, and adds the new ranges on its own thread.
            lock (_totals) return BrowseFolder(path, ref revision, out complete);
        }

        FileTree BrowseFolder(string path, ref int revision, out bool[] complete)
        {
            complete = null;
            LiveFolder[] newFolders;
            lock (_q)
            {
                if (_listed == null) return null;
                newFolders = new LiveFolder[_listed.Count - _indexed];
                _listed.CopyTo(_indexed, newFolders, 0, newFolders.Length);
                _indexed += newFolders.Length;
            }
            _b.BeginWrite();
            try
            {
                foreach (var f in newFolders)
                {
                    _totals.Add(f.Node, f);
                    if (f.Bytes == 0 && f.Pending == 1) continue;
                    for (int p = _b.Parent[f.Node]; p >= 0; p = _b.Parent[p])
                    {
                        var parent = _totals[p];
                        parent.Bytes += f.Bytes;
                        parent.Pending += f.Pending - 1;
                        parent.Revision++;
                        _totals[p] = parent;
                    }
                }
            }
            finally { _b.EndWrite(); }
            TreeBuilder copy;
            lock (_q)
            {
                if (_listed == null || !ScanSet.Contains(_rootPath, path)) return null;
                int node = _root;
                foreach (string name in path.Substring(_rootPath.TrimEnd('\\').Length).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!_totals.TryGetValue(node, out var parent)) return null;
                    node = FindFolderChild(parent, name);
                    if (node < 0) return null;
                }
                if (!_totals.TryGetValue(node, out var folder) || folder.Revision == revision) return null;
                revision = folder.Revision;
                complete = new bool[folder.Count + 1];
                complete[0] = folder.Pending == 0;
                copy = CopyListing(folder, path);
                for (int i = 0; i < folder.Count; i++)
                {
                    int ch = folder.Start + i;
                    if ((copy.Flags[i + 1] & NodeFlags.Directory) != 0 && _totals.TryGetValue(ch, out var child))
                    {
                        copy.Alloc[i + 1] = child.Bytes;
                        complete[i + 1] = child.Pending == 0;
                    }
                }
            }
            return FileTree.Build(copy, 0, path, SizeMetric.OnDisk, 30);
        }

        // A path request only needs immediate children. Leave aggregation of the rest of the drive
        // to the regular snapshot. The ranges are published in parent-before-child order.
        internal FileTree ReadListing(string path)
        {
            TreeBuilder copy = null;
            lock (_q)
            {
                if (_listed == null || !ScanSet.Contains(_rootPath, path)) return null;
                var segments = path.Substring(_rootPath.TrimEnd('\\').Length).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
                int node = _root, next = 0;
                foreach (var folder in _listed)
                {
                    if (folder.Node != node) continue;
                    if (next == segments.Length) { copy = CopyListing(folder, path); break; }
                    node = FindFolderChild(folder, segments[next++]);
                    if (node < 0) break;
                }
            }
            return copy == null ? null : FileTree.Build(copy, 0, path, SizeMetric.OnDisk, 30);
        }

        TreeBuilder CopyListing(LiveFolder folder, string path)
        {
            int n = folder.Count, src = folder.Start;
            _b.BeginWrite();
            try
            {
                // A folder's names went into each pool in one piece: copy the two pieces.
                int first = int.MaxValue, end = 0, wideFirst = int.MaxValue, wideEnd = 0;
                for (int i = 0; i < n; i++)
                {
                    int s = _b.NameStart[src + i], l = _b.NameLen[src + i];
                    if (l == 0) continue;
                    if (s >= 0) { first = Math.Min(first, s); end = Math.Max(end, s + l); }
                    else { wideFirst = Math.Min(wideFirst, ~s); wideEnd = Math.Max(wideEnd, ~s + l); }
                }
                if (end == 0) first = 0;
                if (wideEnd == 0) wideFirst = 0;
                int chars = end - first, wideChars = wideEnd - wideFirst;
                var copy = new TreeBuilder(n + 1, chars + path.Length, false);
                try
                {
                    copy.AddNode(-1, path, _b.Flags[folder.Node]);
                    copy.ReserveNodes(n);
                    int names = copy.ReserveNames(chars);
                    int wide = copy.ReserveWide(wideChars);
                    if (chars > 0) Buffer.MemoryCopy(_b.Names.Ptr + first, copy.Names.Ptr + names, chars, chars);
                    if (wideChars > 0) Buffer.MemoryCopy(_b.WideNames.Ptr + wideFirst, copy.WideNames.Ptr + wide, (long)wideChars * sizeof(char), (long)wideChars * sizeof(char));
                    if (n > 0)
                    {
                        Buffer.MemoryCopy(_b.Flags.Ptr + src, copy.Flags.Ptr + 1, (long)n * sizeof(NodeFlags), (long)n * sizeof(NodeFlags));
                        Buffer.MemoryCopy(_b.NameLen.Ptr + src, copy.NameLen.Ptr + 1, (long)n * sizeof(ushort), (long)n * sizeof(ushort));
                        Buffer.MemoryCopy(_b.Modified.Ptr + src, copy.Modified.Ptr + 1, (long)n * sizeof(long), (long)n * sizeof(long));
                        Buffer.MemoryCopy(_b.Size.Ptr + src, copy.Size.Ptr + 1, (long)n * sizeof(long), (long)n * sizeof(long));
                        Buffer.MemoryCopy(_b.Alloc.Ptr + src, copy.Alloc.Ptr + 1, (long)n * sizeof(long), (long)n * sizeof(long));
                        for (int i = 0; i < n; i++)
                        {
                            int s = _b.NameStart[src + i];
                            copy.NameStart[i + 1] = _b.NameLen[src + i] == 0 ? names : s >= 0 ? s - first + names : s + wideFirst - wide;
                        }
                    }
                    return copy;
                }
                catch
                {
                    copy.Dispose();
                    throw;
                }
            }
            finally { _b.EndWrite(); }
        }

        // A raw volume index has no folder work queue. Read just the opened directory through Windows while the
        // sequential read continues. Its entries never go into the authoritative scan or its counters.
        internal static FileTree BrowseOne(string path, CancellationToken token, string child = null)
        {
            token.ThrowIfCancellationRequested();
            var b = new TreeBuilder(128, 4096, false);
            try
            {
                int root = b.AddNode(-1, path, NodeFlags.Directory);
                var scan = new DirectoryScanner(b, new ScanProgress(), token, 64 * 1024) { _root = root, _rootPath = path };
                var worker = new Worker { Buffer = Marshal.AllocHGlobal(scan._bufferSize) };
                try
                {
                    fixed (char* name = child)
                    {
                        ushort length = (ushort)((child?.Length ?? 0) * sizeof(char));
                        var match = new Native.UNICODE_STRING { Length = length, MaximumLength = length, Buffer = (IntPtr)name };
                        scan.ProcessDirectory(worker, new Work { Id = root }, null, child == null ? IntPtr.Zero : (IntPtr)(&match));
                    }
                }
                finally { Marshal.FreeHGlobal(worker.Buffer); }
                token.ThrowIfCancellationRequested();
                var tree = FileTree.Build(b, root, path, SizeMetric.OnDisk, 30);
                b = null;
                return tree;
            }
            finally { b?.Dispose(); }
        }
    }
}
