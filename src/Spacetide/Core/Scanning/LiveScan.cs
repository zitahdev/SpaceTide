using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Spacetide.Core.Scanning
{
    // Only foreground scans publish results. Each location becomes usable independently of the final combined tree.
    internal sealed class LiveScan
    {
        internal sealed class Part
        {
            public readonly string Path;
            public volatile DirectoryScanner Listing;
            public volatile FileTree Ready;
            public volatile bool Unavailable;
            public bool Checking;
            public volatile ScanProgress Progress;
            // Folders on the same drive share progress counters and are enumerated in turn.
            public long EnumerationStartBytes = -1;
            public volatile VolumeInfo Volume;
            internal volatile FileTree LastIndex;
            internal FileTree Previous;
            internal int PreviousRoot;
            internal volatile FolderListings Listings = new FolderListings();
            internal (FileTree Source, Dictionary<string, FileTree> Listings, FileTree Result) Overlay;
            public Part(string path) { Path = path; }
            public string Status
            {
                get
                {
                    var progress = Progress;
                    return Unavailable ? "Unavailable" : Ready != null ? "Ready" : progress == null ? "Queued"
                        : progress.Pause?.Paused == true ? "Paused" : Checking ? "Checking" : "Scanning";
                }
            }
        }

        public readonly string Target;
        public readonly Part[] Parts;
        public readonly bool TrackFolders;
        public DateTime SetStarted;
        public Action<FileTree, int, string, DateTime> PartFinished;
#if TESTS
        internal Action<string, int> ListedForTest;
        internal Func<int, int, int> DirectoryStatusForTest;
        internal Action ChunkPublishedForTest;
#endif
        public LiveScan(string target, bool trackFolders = true)
        {
            TrackFolders = trackFolders;
            Target = ScanSet.Canonical(target);
            Parts = ScanSet.Parts(Target).Select(path => new Part(path)).ToArray();
        }

        public Part For(string path) => string.IsNullOrEmpty(path) || ScanSet.IsSet(path) ? null
            : Parts.FirstOrDefault(p => ScanSet.Contains(p.Path, path));

        internal void Clear()
        {
            FolderRequested = null;
            PartFinished = null;
            foreach (var p in Parts)
            {
                p.Ready = null;
                p.LastIndex = null;
                p.Previous = null;
                p.Overlay = default;
                p.Listings = new FolderListings();
                p.Listing = null;
                p.Progress = null;
            }
        }

        internal volatile string PreferredPath;
        internal Action<string> FolderRequested;

        internal sealed class FolderListings
        {
            internal readonly Dictionary<string, FileTree> Entries;
            internal readonly HashSet<string> Complete;

            internal FolderListings(FolderListings previous = null)
            {
                var comparer = StringComparer.OrdinalIgnoreCase;
                Entries = previous == null ? new Dictionary<string, FileTree>(comparer) : new Dictionary<string, FileTree>(previous.Entries, comparer);
                Complete = previous == null ? new HashSet<string>(comparer) : new HashSet<string>(previous.Complete, comparer);
            }

            internal void Add(string path, FileTree listing, bool complete)
            {
                if (complete) Complete.Add(path);
                else if (Entries.TryGetValue(path, out var existing))
                {
                    int child = listing.ChildList[listing.ChildStart[listing.Root]];
                    if (existing.FindChild(existing.Root, listing.GetName(child)) >= 0) return;
                    var b = TreeBuilder.FromTree(existing, 1, listing.NameLen[child]);
                    int id = b.AddNode(existing.Root, listing.GetName(child), listing.Flags[child]);
                    b.Modified[id] = listing.Modified[child];
                    listing = FileTree.Build(b, existing.Root, path);
                }
                Entries[path] = listing;
            }
        }

        // Readers keep their own snapshot of the dictionary. A slow read of an old selection never holds
        // a lock needed by a newer request or by the scan publishing its normal progress.
        void ReadFolder(Part part, string path, CancellationToken token)
        {
            var listings = part.Listings;
            if (listings.Complete.Contains(path)) return;
            var parents = new Stack<string>();
            for (string p = path; p != null && !string.Equals(p, part.Path, StringComparison.OrdinalIgnoreCase); p = Path.GetDirectoryName(p))
                parents.Push(p);
            var additions = new List<(string Path, FileTree Listing, bool Complete)>();
            string folder = part.Path;
            bool linux = Wsl.IsBridgePath(folder);
            while (parents.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                string next = parents.Pop(), name = Path.GetFileName(next);
                listings.Entries.TryGetValue(folder, out var parent);
                int child = parent?.FindChild(parent.Root, name) ?? -1;
                if (child < 0)
                {
                    // Ask Windows for the one name on the route. Linux also needs the distro's mount and link information.
                    parent = linux ? WslScanner.BrowseOne(folder, token) : DirectoryScanner.BrowseOne(folder, token, name);
                    child = parent.FindChild(parent.Root, name);
                    if (child >= 0) additions.Add((folder, parent, linux));
                }
                if (child < 0 || !parent.IsDir(child) || parent.Has(child, NodeFlags.Junction)) return;
                folder = next;
            }
            var listed = part.Listing?.ReadListing(path) ?? BrowseOne(path, token);
            additions.Add((path, listed, true));
            lock (part)
            {
                token.ThrowIfCancellationRequested();
                var updated = new FolderListings(part.Listings);
                foreach (var entry in additions) updated.Add(entry.Path, entry.Listing, entry.Complete);
                part.Listings = updated;
            }
        }

        static FileTree BrowseOne(string path, CancellationToken token) =>
            Wsl.IsBridgePath(path) ? WslScanner.BrowseOne(path, token) : DirectoryScanner.BrowseOne(path, token);

        // The source may be a combined saved scan. Work with only this location's entries.
        static FileTree WithListings(FileTree source, int node, Part part, SizeMetric metric, int days, Dictionary<string, FileTree> listings)
        {
            if (listings.Count == 0) return source;
            lock (part)
                if (part.Overlay.Source == source && part.Overlay.Listings == listings) return part.Overlay.Result;
            var result = source;
            foreach (var entry in listings)
            {
                int folder = source.FindByPath(entry.Key);
                var listed = entry.Value;
                if (folder >= 0 && (!listed.Has(listed.Root, NodeFlags.Denied) || source.Has(folder, NodeFlags.Denied)) &&
                    listed.ChildCount[listed.Root] <= source.ChildCount[folder] &&
                    listed.Children(listed.Root).All(n => source.FindChild(folder, listed.GetName(n)) >= 0)) continue;
                var scope = node == source.Root && !source.IsSet ? source : FileTree.FolderFromScan(source, node, part.Path);
                var b = TreeBuilder.FromTree(scope, 16, 256);
                AddListings(b, scope.Root, scope.RootPath, listings);
                result = FileTree.Build(b, scope.Root, scope.RootPath, metric, days);
                break;
            }
            lock (part) part.Overlay = (source, listings, result);
            return result;
        }

        // File actions on the dispatcher can finish after the scanner has already read that file.
        readonly Dictionary<string, (bool Removed, long Size, long Alloc)> _edits =
            new Dictionary<string, (bool, long, long)>(StringComparer.OrdinalIgnoreCase);
        internal void Edited(string path, bool removed, long size = 0, long alloc = 0) =>
            _edits[path] = (removed, size, alloc);

        internal void ApplyEdits(FileTree t)
        {
            if (_edits.Count == 0) return;
            var session = t.LiveSession;
            t.FullIndex.LiveSession = t.LiveSession = null;
            try
            {
                var removed = new List<int>();
                foreach (var entry in _edits)
                {
                    int node = t.FindByPath(entry.Key);
                    if (node < 0 || node == t.Root) continue;
                    if (entry.Value.Removed) removed.Add(node);
                    else if (!t.IsDir(node)) t.AdjustFile(node, entry.Value.Size, entry.Value.Alloc);
                }
                t.RemoveMany(removed);
            }
            finally { t.FullIndex.LiveSession = t.LiveSession = session; }
        }

        internal FileTree Snapshot(SizeMetric metric, int days, string focus, CancellationToken token, bool shell = false)
        {
            var requested = For(focus);
            if (!shell && requested != null && requested.Ready == null && !requested.Unavailable)
                ReadFolder(requested, focus, token);
            var pieces = new List<(FileTree Tree, int Node, string Path)>(Parts.Length);
            var recordsRead = new Dictionary<LiveRecords, FileTree>();
            foreach (var part in Parts)
            {
                token.ThrowIfCancellationRequested();
                var t = shell ? null : part.Ready;
                int node = t?.FindByPath(part.Path) ?? -1;
                var listings = part.Listings.Entries;
                if (!shell && node < 0 && part.Previous != null && !part.Unavailable)
                {
                    t = WithListings(part.Previous.FullIndex, part.PreviousRoot, part, metric, days, listings);
                    node = t == part.Previous.FullIndex ? part.PreviousRoot : t.Root;
                }
                if (!shell && node < 0 && !part.Unavailable)
                {
                    if (requested == null)
                    {
                        var records = part.Progress?.Records;
                        if (records != null && !recordsRead.TryGetValue(records, out t))
                        {
                            var shared = listings;
                            foreach (var other in Parts)
                                if (other != part && other.Progress?.Records == records && other.Listings.Entries.Count > 0)
                                {
                                    if (shared == listings) shared = new Dictionary<string, FileTree>(listings, StringComparer.OrdinalIgnoreCase);
                                    foreach (var entry in other.Listings.Entries) shared[entry.Key] = entry.Value;
                                }
                            recordsRead[records] = t = records.Read(metric, days, token, shared);
                        }
                        if (records == null) t = part.Progress?.FatIndex?.Invoke(metric, days, listings);
                        node = t?.FindByPath(part.Path) ?? -1;
                        if (node >= 0) part.LastIndex = t;
                    }
                    if (node < 0 && part.LastIndex is FileTree last)
                    {
                        t = last;
                        node = t.FindByPath(part.Path);
                        if (node >= 0)
                        {
                            t = WithListings(last, node, part, metric, days, listings);
                            if (t != last) node = t.Root;
                        }
                    }
                }
                if (node < 0)
                {
                    var b = new TreeBuilder(1, part.Path.Length, false);
                    node = b.AddNode(-1, part.Path, NodeFlags.Directory);
                    if (!shell) AddListings(b, node, part.Path, listings);
                    t = FileTree.Build(b, node, part.Path, metric, days);
                }
                pieces.Add((t, node, part.Path));
            }
            var one = pieces[0];
            var tree = pieces.Count > 1 ? FileTree.Combine(pieces, Target, metric, days)
                : one.Node == one.Tree.Root && one.Tree != Parts[0].Ready && Parts[0].Previous == null ? one.Tree
                : FileTree.FolderFromScan(one.Tree, one.Node, one.Path);
            tree.LiveSession = this;
            foreach (var part in Parts)
            {
                var v = part.Volume;
                if (v == null || !string.Equals(v.Root, part.Path, StringComparison.OrdinalIgnoreCase)) continue;
                if (tree.IsSet)
                {
                    tree.DriveSpace ??= new Dictionary<int, (long, long)>();
                    tree.DriveSpace[tree.FindByPath(part.Path)] = (v.TotalBytes, v.FreeBytes);
                }
                else { tree.VolumeRoot = v.Root; tree.VolumeTotalBytes = v.TotalBytes; tree.VolumeFreeBytes = v.FreeBytes; }
            }
            return IgnoredPaths.Current.Apply(tree);
        }

        internal static unsafe void AddListings(TreeBuilder b, int root, string rootPath, IDictionary<string, FileTree> listings)
        {
            // The parent listing was opened first. Attach only names absent from the committed records,
            // retaining the scanner's sizes, names and metadata whenever they are available.
            if (listings.Count == 0) return;
            int n = b.Count;
            using (var firstBuf = new NativeScratch<int>(n))
            using (var nextBuf = new NativeScratch<int>(n))
            {
                int* first = firstBuf.Ptr, next = nextBuf.Ptr;
                for (int i = 0; i < n; i++)
                    if (i != root && (b.Flags[i] & NodeFlags.Exists) != 0 && (uint)b.Parent[i] < (uint)n)
                    {
                        int p = b.Parent[i];
                        next[i] = first[p];
                        first[p] = i + 1;
                    }
                var folders = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [rootPath] = root };
                foreach (var entry in listings.OrderBy(x => x.Key.Length))
                {
                    if (entry.Value == null || !ScanSet.Contains(rootPath, entry.Key)) continue;
                    if (!folders.TryGetValue(entry.Key, out int parent))
                    {
                        parent = root;
                        foreach (string segment in entry.Key.Substring(rootPath.TrimEnd('\\').Length).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            int ch = parent < n ? first[parent] - 1 : -1;
                            while (ch >= 0 && !b.NameIs(ch, segment)) ch = next[ch] - 1;
                            if ((parent = ch) < 0) break;
                        }
                        if (parent < 0) continue;
                    }
                    if ((b.Flags[parent] & (NodeFlags.Directory | NodeFlags.Junction)) != NodeFlags.Directory) continue;
                    var t = entry.Value;
                    b.Flags[parent] |= t.Flags[t.Root] & NodeFlags.Denied;
                    var children = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    int s = t.ChildStart[t.Root], count = t.ChildCount[t.Root];
                    for (int i = parent < n ? first[parent] - 1 : -1; i >= 0; i = next[i] - 1)
                        children[b.NameOf(i)] = i;
                    for (int i = s; i < s + count; i++)
                    {
                        int child = t.ChildList[i];
                        string name = t.GetName(child);
                        if (!children.TryGetValue(name, out int id))
                        {
                            id = b.AddNode(parent, name, t.Flags[child]);
                            if (!t.IsDir(child)) { b.Size[id] = t.Size[child]; b.Alloc[id] = t.Alloc[child]; }
                            b.Modified[id] = t.Modified[child];
                        }
                        if (t.IsDir(child))
                        {
                            string path = Path.Combine(entry.Key, name);
                            if (listings.ContainsKey(path)) folders[path] = id;
                        }
                    }
                }
            }
        }
    }
}
