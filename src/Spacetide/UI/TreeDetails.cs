using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Spacetide.Core;

namespace Spacetide.UI
{
    /// <summary>
    /// Explore-only rows. A scan, its cache, the charts and file commands only ever see the original nodes.
    /// ~folder is its hard-link group, ~file a shortcut to the original row. Capacity rows are beyond both.
    /// </summary>
    internal sealed class TreeDetails
    {
        internal enum Kind { Free, Unaccounted, Links }
        internal sealed class Detail
        {
            internal int Parent;
            internal Kind Type;
            internal long Bytes;
            internal string Name => Type == Kind.Free ? "Free space" : Type == Kind.Unaccounted ? "Unaccounted space" : "Hard links";
        }

        readonly FileTree _tree;
        readonly Dictionary<int, Detail> _details = new Dictionary<int, Detail>();
        readonly Dictionary<int, List<int>> _children = new Dictionary<int, List<int>>();
        readonly Dictionary<int, long> _totals = new Dictionary<int, long>();
        readonly int _version;
        Dictionary<int, int[]> _links;

        internal static TreeDetails Create(FileTree tree, TreeDetails previous)
        {
            var s = Settings.Current;
            if (tree == null || tree.LiveSession != null || tree.FilteredFrom != null) return null;
            bool disk = tree.Metric == SizeMetric.OnDisk && s.ExploreMeasure != TreeMeasure.Files;
            bool links = s.TreeHardLinks && tree.HardLinkCount > 0;
            if (!links && !(disk && (s.TreeFreeSpace || s.TreeUnaccounted))) return null;
            var result = new TreeDetails(tree);
            // Reuse the small index when reordering, changing columns or browsing another drive in this scan.
            if (links)
                result._links = previous?._tree == tree && previous._version == tree.Version && previous._links != null
                    ? previous._links : result.IndexLinks();
            foreach (int id in result.Locations()) result.AddLocation(id, disk, links);
            return result._details.Count == 0 ? null : result;
        }

        TreeDetails(FileTree tree) { _tree = tree; _version = tree.Version; }

        IEnumerable<int> Locations()
        {
            if (!_tree.IsSet) yield return _tree.Root;
            else foreach (int id in _tree.Children(_tree.Root)) yield return id;
        }

        void AddLocation(int parent, bool disk, bool links)
        {
            var s = Settings.Current;
            var space = _tree.Capacity(parent);
            if (disk && space.Total > 0 && space.Free >= 0 && space.Free <= space.Total)
            {
                long used = space.Total - space.Free;
                long scanned = _tree.Alloc[parent];
                var source = _tree.Source;
                long ignored = source.FullIndex.Alloc[parent] - source.Alloc[parent];
                long unknown = Math.Max(0, used - scanned - ignored);
                if (s.TreeFreeSpace) Add(parent, Kind.Free, space.Free);
                if (s.TreeUnaccounted && unknown > 0) Add(parent, Kind.Unaccounted, unknown);
                // Keep the share of free space relative to the drive even with the unknown row hidden.
                long extra = (s.TreeFreeSpace ? space.Free : 0) + (s.TreeFreeSpace || s.TreeUnaccounted ? unknown : 0);
                if (extra > 0)
                {
                    _totals[parent] = scanned + extra;
                    if (_tree.IsSet) _totals[_tree.Root] = Bytes(_tree.Root) + extra;
                }
            }
            if (links && _links.ContainsKey(parent)) Add(parent, Kind.Links, 0);
        }

        void Add(int parent, Kind type, long bytes)
        {
            int id = type == Kind.Links ? ~parent : ~(_tree.Count + _details.Count);
            _details.Add(id, new Detail { Parent = parent, Type = type, Bytes = bytes });
            if (!_children.TryGetValue(parent, out var list)) _children[parent] = list = new List<int>(3);
            list.Add(id);
        }

        internal bool HasDetails(int id) => (id == _tree.Root || _tree.IsSet && _tree.Parent[id] == _tree.Root) && _children.ContainsKey(id);
        internal bool IsGroup(int id) => id < 0 && _details.TryGetValue(id, out var d) && d.Type == Kind.Links;
        internal Detail Get(int id) => _details.TryGetValue(id, out var d) ? d : null;
        internal long Bytes(int id) => id < 0 ? _details[id].Bytes : _totals.TryGetValue(id, out var size) ? size : _tree.MetricOf(id);
        internal bool NeedsOrder(int id) => HasDetails(id) || (id == _tree.Root && _tree.IsSet && _totals.Count != 0);

        // Insert just the two or three extra rows into the already size-sorted list. In a set the
        // handful of drives themselves may need to change order when their free space is included.
        internal int[] Include(int parent, int[] nodes, bool largestFirst)
        {
            if (!_children.TryGetValue(parent, out var additions))
            {
                if (largestFirst) Array.Sort(nodes, (a, b) => Bytes(b).CompareTo(Bytes(a)));
                return nodes;
            }
            int count = nodes.Length;
            Array.Resize(ref nodes, count + additions.Count);
            foreach (int id in additions)
            {
                int at = count;
                if (largestFirst && Bytes(id) > 0)
                {
                    int lo = 0;
                    while (lo < at)
                    {
                        int mid = lo + (at - lo) / 2;
                        if (Bytes(nodes[mid]) >= Bytes(id)) lo = mid + 1;
                        else at = mid;
                    }
                    Array.Copy(nodes, at, nodes, at + 1, count - at);
                }
                nodes[at] = id;
                count++;
            }
            return nodes;
        }

        internal int[] LinkNames(int group) => _links[~group];

        // Only when enabled, read the packed flags once across all drives. Never open a file.
        // The results are node numbers, so paths are only built for rows that actually come into view.
        Dictionary<int, int[]> IndexLinks()
        {
            const int block = 262144;
            var matches = new Dictionary<int, List<int>>[(_tree.Count - 1) / block + 1];
            var flags = _tree.Flags.LoBuf;
            bool whole = !_tree.IsSet && _tree.AllReachable;
            void Read(int part)
            {
                int start = part * block;
                int end = start + Math.Min(_tree.Count - start, block);
                var groups = new Dictionary<int, List<int>>();
                matches[part] = groups;
                for (int i = start; i < end; i++)
                {
                    var f = (NodeFlags)flags[i];
                    if ((f & (NodeFlags.HardLink | NodeFlags.LinkDuplicate)) == 0 ||
                        (f & (NodeFlags.Exists | NodeFlags.Deleted | NodeFlags.Directory)) != NodeFlags.Exists) continue;
                    int location = whole ? _tree.Root : Location(i);
                    if (location < 0) continue;
                    if (!groups.TryGetValue(location, out var list)) groups[location] = list = new List<int>();
                    list.Add(i);
                }
            }
            if (matches.Length == 1) Read(0);
            else Parallel.For(0, matches.Length, Read);
            var result = new Dictionary<int, int[]>();
            foreach (int location in Locations())
            {
                int count = 0;
                foreach (var group in matches)
                    if (group.TryGetValue(location, out var list)) count += list.Count;
                if (count == 0) continue;
                var nodes = new int[count];
                int at = 0;
                foreach (var group in matches)
                {
                    if (!group.TryGetValue(location, out var list)) continue;
                    list.CopyTo(nodes, at);
                    at += list.Count;
                }
                result.Add(location, nodes);
            }
            return result;
        }

        // Only reachable names belong in the group, even when a previous edit removed a parent.
        int Location(int file)
        {
            int remaining = _tree.Count;
            for (int v = _tree.Parent[file]; (uint)v < (uint)_tree.Count && remaining-- > 0; v = _tree.Parent[v])
            {
                if (_tree.Has(v, NodeFlags.Deleted)) break;
                if (v == _tree.Root || _tree.IsSet && _tree.Parent[v] == _tree.Root) return v;
            }
            return -1;
        }
    }
}
