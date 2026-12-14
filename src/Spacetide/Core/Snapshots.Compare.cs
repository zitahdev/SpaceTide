using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace Spacetide.Core
{
    // Snapshots, which folders changed between two scans.  The file format and how the parts fit together: Snapshots.cs.
    public static partial class Snapshots
    {
        // ================================================================== comparing

        /// <summary>
        /// Folders whose size changed the most since the snapshot.  A folder is only reported when no single child
        /// explains most (80%) of its change, so the list points at the folders that are actually growing.
        /// </summary>
        public static List<Change> Compare(FileTree t, Data snap, long minDelta) => Compare(t, t.Root, snap, minDelta);

        internal static List<Change> Compare(FileTree t, int scope, Data snap, long minDelta)
        {
            var delta = new FolderChanges(snap, snap.ByPath.Count, minDelta);
            var stack = new Stack<(int node, string path, int parent, Entry before)>();
            string root = KeyOf(t, scope);
            snap.ByPath.TryGetValue(root, out var prior);
            stack.Push((scope, root, -1, prior));
            while (stack.Count > 0)
            {
                var folder = stack.Pop();
                int v = folder.node;
                int row = delta.Record(folder.path, folder.before, t.Alloc[v], v, folder.parent);
                int start = t.ChildStart[v], end = start + t.ChildCount[v];
                for (int k = start; k < end; k++)
                {
                    int child = t.ChildList[k];
                    if (!t.IsDir(child) || t.Has(child, NodeFlags.Virtual)) continue;
                    string path = ChildKey(t, v, folder.path, child);
                    bool existed = snap.ByPath.TryGetValue(path, out var entry);
                    if (!existed && t.Alloc[child] < MinDirBytes && !(t.IsSet && v == t.Root)) continue;
                    stack.Push((child, path, row, entry));
                }
            }
            // A recorded folder can be below the current threshold, gone, or replaced by a file.
            foreach (var kv in snap.ByPath)
            {
                if (delta.IndexOf(kv.Key, kv.Value) >= 0) continue;
                int node = t.FindByPath(kv.Key);
                delta.Record(kv.Key, kv.Value, node >= 0 ? t.Alloc[node] : 0, node, FolderChanges.ParentFromPath);
            }
            return delta.Unexplained();
        }

        /// <summary>Compare two saved scans. A folder that shrank below the recording threshold shows as gone.</summary>
        public static List<Change> Compare(Data then, Data now, long minDelta)
        {
            var delta = new FolderChanges(then, 0, minDelta);
            foreach (var kv in now.ByPath)
            {
                then.ByPath.TryGetValue(kv.Key, out var old);
                if ((old?.Alloc ?? 0) != kv.Value.Alloc || minDelta <= 0)
                    delta.Record(kv.Key, old, kv.Value.Alloc, -1, FolderChanges.ParentFromPath);
            }
            foreach (var kv in then.ByPath)
                if (!now.ByPath.ContainsKey(kv.Key)) delta.Record(kv.Key, kv.Value, 0, -1, FolderChanges.ParentFromPath);
            return delta.Unexplained();
        }

        /// <summary>Compare saved files without allocating per-folder Entry objects or a second dictionary for the later scan.</summary>
        internal static List<Change> CompareSaved(string fromFile, string toFile, long minDelta, out Info earlier, out Info later)
        {
            var from = ReadState(fromFile, out earlier);
            static Dictionary<string, int> IndexState(State s)
            {
                var map = new Dictionary<string, int>(s.Count, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < s.Count; i++) map[s.Paths[i]] = i;
                return map;
            }
            Dictionary<string, int> fromMap;
            State now;
            if (from.Count < 32768)
            {
                fromMap = IndexState(from);
                now = ReadState(toFile, out later);
            }
            else
            {
                // The earlier state is already in the history cache if the later scan builds on it.
                // Its case-insensitive lookup can be prepared while the later state is being reconstructed.
                var build = System.Threading.Tasks.Task.Run(() => IndexState(from));
                try { now = ReadState(toFile, out later); }
                finally { fromMap = build.GetAwaiter().GetResult(); }
            }
            var delta = new FolderChanges(from, fromMap, now.Count, minDelta);
            for (int i = 0; i < now.Count; i++)
            {
                string path = now.Paths[i];
                int oldSlot = fromMap.TryGetValue(path, out int idx) ? idx : -1;
                delta.RecordSlot(path, oldSlot, oldSlot >= 0 ? from.Alloc[oldSlot] : 0, now.Alloc[i], keepKey: true);
            }
            foreach (var kv in fromMap)
                if (!delta.HasSeenSlot(kv.Value))
                    delta.RecordSlot(kv.Key, kv.Value, from.Alloc[kv.Value], 0);
            return delta.Unexplained();
        }

        sealed class FolderChanges
        {
            public const int ParentFromPath = -2;
            struct Folder
            {
                public string Path;
                public int Node, Parent;
                public long Then, Now;
            }
            readonly Data _then;
            readonly Dictionary<string, int> _fromMap;
            readonly long _minimum;
            readonly int[] _seen;
            readonly Dictionary<string, int> _other = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            Folder[] _rows;
            int _count;

            public FolderChanges(Data then, int capacity, long minimum)
            {
                _then = then;
                _minimum = minimum;
                _seen = new int[then.ByPath.Count];
                _rows = new Folder[Math.Max(16, capacity + Math.Min(capacity / 16, 8192))];
            }

            public FolderChanges(State from, Dictionary<string, int> fromMap, int capacity, long minimum)
            {
                _fromMap = fromMap;
                _minimum = minimum;
                _seen = new int[from.Count];
                _rows = new Folder[Math.Max(16, capacity + Math.Min(capacity / 16, 8192))];
            }

            public bool HasSeenSlot(int slot) => (uint)slot < (uint)_seen.Length && _seen[slot] != 0;

            public int RecordSlot(string path, int oldSlot, long oldAlloc, long now, bool keepKey = false)
            {
                int i = -1;
                if ((uint)oldSlot < (uint)_seen.Length)
                    i = _seen[oldSlot] - 1;
                else if (_other.TryGetValue(path, out int other))
                    i = other;

                if (i < 0)
                {
                    if (_count == _rows.Length) Array.Resize(ref _rows, _count + _count / 2);
                    i = _count++;
                    if ((uint)oldSlot < (uint)_seen.Length) _seen[oldSlot] = i + 1;
                    else _other.Add(path, i);
                }
                else if (keepKey) path = _rows[i].Path; // a snapshot dictionary retains the first spelling and the last value
                _rows[i] = new Folder { Path = path, Node = -1, Parent = ParentFromPath, Then = oldAlloc, Now = now };
                return i;
            }

            // A loaded entry already has a slot: once its path matched the snapshot, that same slot finds the
            // comparison row. Check the key as well because callers can move, share or replace public entries.
            public int IndexOf(string path, Entry old)
            {
                int slot = (old?.LoadSlot ?? 0) - 1;
                if ((uint)slot < (uint)_seen.Length)
                {
                    int i = _seen[slot] - 1;
                    if (i < 0 || string.Equals(_rows[i].Path, path, StringComparison.OrdinalIgnoreCase)) return i;
                }
                return _other.TryGetValue(path, out int other) ? other : -1;
            }

            public int Record(string path, Entry old, long now, int node, int parent, bool keepKey = false)
            {
                int i = IndexOf(path, old);
                if (i < 0)
                {
                    if (_count == _rows.Length) Array.Resize(ref _rows, _count + _count / 2);
                    i = _count++;
                    int slot = (old?.LoadSlot ?? 0) - 1;
                    if ((uint)slot < (uint)_seen.Length && _seen[slot] == 0) _seen[slot] = i + 1;
                    else _other.Add(path, i);
                }
                else if (keepKey) path = _rows[i].Path; // a snapshot dictionary retains the first spelling and the last value
                _rows[i] = new Folder { Path = path, Node = node, Parent = parent, Then = old?.Alloc ?? 0, Now = now };
                return i;
            }

            public List<Change> Unexplained()
            {
                // One pass marks the immediate parent when this child explains 80% of its change.
                // Live children carry the actual parent row, including at the top of a set.
                var explained = new bool[_count];
                double smallestChild = _minimum * 0.8;
                for (int i = 0; i < _count; i++)
                {
                    var row = _rows[i];
                    long child = row.Now - row.Then;
                    if (child == 0 || Math.Abs(child) < smallestChild) continue;
                    int parent = row.Parent;
                    if (parent == ParentFromPath)
                    {
                        int cut = row.Path.LastIndexOf('\\');
                        if (cut <= 0) continue;
                        string path = row.Path.Substring(0, cut);
                        if (_fromMap != null)
                        {
                            if (_fromMap.TryGetValue(path, out int oldSlot)) parent = _seen[oldSlot] - 1;
                            else parent = _other.TryGetValue(path, out int other) ? other : -1;
                        }
                        else
                        {
                            _then.ByPath.TryGetValue(path, out var old);
                            parent = IndexOf(path, old);
                        }
                    }
                    if (parent < 0) continue;
                    long d = _rows[parent].Now - _rows[parent].Then;
                    if ((d > 0 && child >= d * 0.8) || (d < 0 && child <= d * 0.8)) explained[parent] = true;
                }
                var result = new List<Change>();
                for (int i = 0; i < _count; i++)
                {
                    var row = _rows[i];
                    if (!explained[i] && row.Path.Length > 0 && Math.Abs(row.Now - row.Then) >= _minimum)
                        result.Add(new Change { Path = row.Path, Node = row.Node, Now = row.Now, Then = row.Then });
                }
                result.Sort((a, b) => Math.Abs(b.Delta).CompareTo(Math.Abs(a.Delta)));
                return result;
            }
        }
    }
}
