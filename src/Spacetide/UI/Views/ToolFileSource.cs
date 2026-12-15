using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Spacetide.Core;
using Spacetide.Core.Scanning;

namespace Spacetide.UI.Views
{
    // A tool can read an existing scan without navigating Explore or replacing its scan.
    internal static class ToolFileSource
    {
        // Prefer a single tree so even a whole PC can be searched without copying entries.
        // Keep partial matches when drives were scanned individually or a new drive was attached.
        internal sealed class Index
        {
            internal FileTree Tree;
            internal int[] Roots;
            internal string Missing;
            internal readonly List<(FileTree Tree, int Node, string Path, int Version)> Parts = new List<(FileTree, int, string, int)>();

            internal string DateLabel => Parts.Count == 0 ? $"Using scan from {Tree.ScannedAt:g}" : $"Oldest scan from {Tree.ScannedAt:g}";

            // Only the newly read locations belong in the scan cache. A combined view can span different dates.
            internal FileTree Scan(string source, ScanOptions options, ScanProgress progress, CancellationToken token)
            {
                var fresh = ScanEngine.Scan(options, progress, token);
                token.ThrowIfCancellationRequested();
                if (Parts.Count == 0)
                {
                    Tree = fresh;
                    Roots = new[] { Root(fresh, source) };
                }
                else
                {
                    progress.Phase = Words.Get("Combining scan results");
                    Combine(source, options, fresh, token);
                }
                return fresh;
            }

            internal void Combine(string source, ScanOptions options, FileTree fresh, CancellationToken token)
            {
                if (fresh != null)
                {
                    foreach (string path in ScanSet.Parts(Missing))
                    {
                        int node = fresh.FindByPath(path);
                        if (node >= 0 && fresh.IsAlive(node) && fresh.IsDir(node)) Parts.Add((fresh, node, path, fresh.Version));
                    }
                }
                Parts.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path));
                // A selection may wait for Scan now while a background task updates a cached tree.
                void CheckSources()
                {
                    token.ThrowIfCancellationRequested();
                    if (Parts.Any(p => p.Version != p.Tree.Version))
                        throw new IOException(Words.Get("A scan changed. Choose the locations again."));
                }
                CheckSources();
                var full = FileTree.Combine(Parts.Select(p => (p.Tree.FullIndex, p.Node, p.Path)).ToArray(), source, options.Metric, options.RecentDays);
                CheckSources();
                full.ScannedAt = Parts.Min(p => p.Tree.ScannedAt);
                if (fresh != null) full.MissingParts = fresh.MissingParts;
                Tree = IgnoredPaths.Current.Apply(full);
                Roots = new[] { Tree.Root };
            }
        }

        internal static Task<Index> OpenIndex(ScanOptions options, FileTree previous, bool saved, CancellationToken token)
        {
            string source = options.Path;
            var match = FindIndexed(source, previous, out var roots);
            if (match != null) return Task.FromResult(new Index { Tree = match, Roots = roots });
            var open = AppState.I.Trees.Values.Concat(new[] { previous, AppState.I.Tree })
                .Where(t => t != null && t.LiveSession == null).Distinct().OrderByDescending(t => t.ScannedAt).ToList();
            return Task.Run(() =>
            {
                var index = new Index();
                var paths = ScanSet.Parts(source);
                var missing = new List<string>();
                foreach (string path in paths)
                {
                    token.ThrowIfCancellationRequested();
                    bool found = false;
                    foreach (var tree in open)
                    {
                        int node = tree.FindByPath(path);
                        if (node < 0 || !tree.IsDir(node) || !tree.IsAlive(node)) continue;
                        index.Parts.Add((tree, node, path, tree.Version));
                        found = true;
                        break;
                    }
                    if (!found) missing.Add(path);
                }

                if (saved && missing.Count > 0)
                {
                    var exact = ScanCache.LoadComplete(source, options.Metric, options.RecentDays);
                    if (exact != null) return new Index { Tree = exact, Roots = new[] { exact.Root } };
                    foreach (var info in ScanCache.List(removeObsolete: false))
                    {
                        token.ThrowIfCancellationRequested();
                        if (string.Equals(info.Target, source, StringComparison.OrdinalIgnoreCase)) continue;
                        var covers = ScanSet.Parts(info.Target);
                        if (!missing.Any(path => covers.Any(root => ScanSet.Contains(root, path)))) continue;
                        var tree = ScanCache.LoadComplete(info.Target, options.Metric, options.RecentDays);
                        if (tree == null) continue;
                        if (index.Parts.Count == 0 && IndexedFolders(tree, source) is int[] all)
                            return new Index { Tree = tree, Roots = all };
                        for (int i = missing.Count - 1; i >= 0; i--)
                        {
                            int node = tree.FindByPath(missing[i]);
                            if (node < 0 || !tree.IsDir(node) || !tree.IsAlive(node)) continue;
                            index.Parts.Add((tree, node, missing[i], tree.Version));
                            missing.RemoveAt(i);
                        }
                        if (missing.Count == 0) break;
                    }
                }

                if (missing.Count == 0 && index.Parts.Count > 0) index.Combine(source, options, null, token);
                else index.Missing = string.Join("|", missing);
                return index;
            }, token);
        }

        internal static FileTree FindIndexed(string source, FileTree previous, out int[] roots)
        {
            roots = IndexedFolders(previous, source);
            if (roots != null) return previous;
            var state = AppState.I;
            var tree = state.Tree;
            if (state.Trees.TryGetValue(source, out var exact) && (tree == null || exact.ScannedAt >= tree.ScannedAt))
                tree = exact;
            if (tree != previous && (roots = IndexedFolders(tree, source)) != null) return tree;
            if (state.Tree != tree && state.Tree != previous && (roots = IndexedFolders(state.Tree, source)) != null) return state.Tree;
            foreach (var indexed in state.Trees.Values.OrderByDescending(t => t.ScannedAt))
            {
                if (indexed == tree || indexed == previous) continue;
                roots = IndexedFolders(indexed, source);
                if (roots != null) return indexed;
            }
            return null;
        }

        // A selection can cover several branches of an index already open in the finder or Explore.
        internal static int[] IndexedFolders(FileTree tree, string source)
        {
            if (tree == null || tree.LiveSession != null || string.IsNullOrEmpty(source)) return null;
            if (string.Equals(source, tree.Target, StringComparison.OrdinalIgnoreCase) && tree.MissingParts.Length == 0)
                return new[] { tree.Root };
            var paths = ScanSet.Parts(source);
            var roots = new int[paths.Length];
            for (int i = 0; i < roots.Length; i++)
            {
                int node = tree.FindByPath(paths[i]);
                if (node < 0 || !tree.IsDir(node) || !tree.IsAlive(node)) return null;
                roots[i] = node;
            }
            return roots;
        }

        // The picker displays logical bytes even when Explore sorts by size on disk.
        // Apply those bounds before ranking so the first page never needs a full sort.
        internal static NameSearch.FolderScope BySize(FileTree tree, NameSearch.FolderScope scope, long min, long max, CancellationToken token)
        {
            if (min == 0 && max == long.MaxValue) return scope;
            var nodes = scope?.Nodes;
            int count = nodes?.Length ?? tree.Count;
            if (count == 0) return scope;
            var sizes = tree.Size;
            if (nodes != null)
            {
                token.ThrowIfCancellationRequested();
                return new NameSearch.FolderScope { Nodes = Array.FindAll(nodes, n => sizes[n] >= min && sizes[n] <= max) };
            }
            var reachable = scope?.Mask ?? (scope == null && !tree.AllReachable ? tree.Reachable() : null);
            var within = scope?.Bits;
            var bits = new uint[((count - 1) >> 5) + 1];
            // Ranges end at word boundaries, so workers never update the same word.
            Parallel.ForEach(Partitioner.Create(0, count, 32768), new ParallelOptions { CancellationToken = token }, range =>
            {
                for (int i = range.Item1; i < range.Item2; i++)
                {
                    if (reachable != null && !reachable[i] || within != null && (within[i >> 5] & (1u << i)) == 0) continue;
                    long size = sizes[i];
                    if (size >= min && size <= max) bits[i >> 5] |= 1u << i;
                }
            });
            return new NameSearch.FolderScope { Bits = bits };
        }

        internal static Task<FileTree> Read(string source, CancellationToken token)
        {
            var tree = MainWindow.AvailableTree("explore", source);
            if (tree != null && tree.LiveSession == null) return Task.FromResult(tree);
            var options = new ScanOptions { Path = source, LimitToFolder = true, KeepRefreshState = false };
            return Task.Run(() => ScanEngine.Scan(options, new ScanProgress(), token), token);
        }

        internal static int Root(FileTree tree, string source)
        {
            int node = ScanSet.IsSet(source) && string.Equals(source, tree.Target, StringComparison.OrdinalIgnoreCase)
                ? tree.Root : tree.FindByPath(source);
            if (node < 0 || !tree.IsDir(node) || !tree.IsAlive(node)) throw new IOException(Words.Get("The selected folder is unavailable."));
            return node;
        }
    }
}
