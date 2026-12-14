using System;
using System.Collections.Generic;
using Spacetide.Core;

namespace Spacetide.UI.Controls
{
    public partial class TreemapChart
    {
        internal bool? ExtensionsOverride;
        internal bool ByExtension => ExploreMode && Mode == ColorMode.Folder && (ExtensionsOverride ?? Settings.Current.TreemapExtensions);
        uint[] _palette;
        bool _extensionLayout;
        FileTree _paletteTree;
        int _paletteVersion, _legendRoot = -1;
        SizeMetric _paletteMetric;
        readonly Dictionary<ulong, int> _preferredSlots = new Dictionary<ulong, int>();
        (string Name, int Slot)[] _legend = Array.Empty<(string, int)>();

        sealed class ExtensionSample
        {
            public ulong Key;
            public int Start, Length, Hits;
        }

        // Take equally spaced samples of bytes. Only directories containing a sample are opened, and each
        // visited directory's child array is read once. The key is ready before the chart footer is measured.
        static List<ExtensionSample> SampleExtensions(FileTree tree, int root)
        {
            var byKey = new Dictionary<ulong, ExtensionSample>();
            double step = tree.MetricOf(root) / 256.0;
            var pending = new Stack<(int Folder, double First, int Count)>();
            if (step > 0) pending.Push((root, step / 2, 256));
            while (pending.Count > 0)
            {
                var (dir, next, left) = pending.Pop();
                int end = tree.ChildStart[dir] + tree.ChildCount[dir];
                for (int i = tree.ChildStart[dir]; i < end && left > 0; i++)
                {
                    int node = tree.ChildList[i];
                    long bytes = tree.MetricOf(node);
                    if (next < bytes)
                    {
                        int hits = Math.Min(left, (int)Math.Ceiling((bytes - next) / step));
                        if (tree.IsDir(node)) pending.Push((node, next, hits));
                        else
                        {
                            ulong key = ExtensionKey(tree, node, out int start, out int length);
                            if (!byKey.TryGetValue(key, out var sample))
                                byKey.Add(key, sample = new ExtensionSample { Key = key, Start = start, Length = length });
                            sample.Hits += hits;
                        }
                        next += hits * step;
                        left -= hits;
                    }
                    next = Math.Max(0, next - bytes);
                }
            }
            var ranked = new List<ExtensionSample>(byKey.Values);
            ranked.Sort((a, b) => a.Hits != b.Hits ? b.Hits.CompareTo(a.Hits) : a.Key.CompareTo(b.Key));
            return ranked;
        }

        internal (string Name, int Slot)[] ExtensionLegend(FileTree tree, int folder)
        {
            if (tree == null || folder < 0) return Array.Empty<(string, int)>();
            List<ExtensionSample> ranked = null;
            if (_paletteTree != tree || _paletteVersion != tree.Version || _paletteMetric != tree.Metric)
            {
                _paletteTree = tree;
                _paletteVersion = tree.Version;
                _paletteMetric = tree.Metric;
                _legendRoot = -1;
                _preferredSlots.Clear();
                ranked = SampleExtensions(tree, tree.Root);
                foreach (var sample in ranked)
                {
                    if (sample.Key != 0) _preferredSlots.Add(sample.Key, _preferredSlots.Count);
                    if (_preferredSlots.Count == Settings.Current.Treemap.Colours.Length - 1) break;
                }
            }
            if (folder == _legendRoot) return _legend;
            if (folder != tree.Root || ranked == null) ranked = SampleExtensions(tree, folder);
            _legendRoot = folder;
            _legend = new (string, int)[Math.Min(10, ranked.Count)];
            for (int i = 0; i < _legend.Length; i++)
            {
                var sample = ranked[i];
                _legend[i] = (sample.Length == 0 ? "No extension" : Letters.Text(tree.Names, tree.WideNames, sample.Start, sample.Length).ToLowerInvariant(),
                    SlotForKey(sample.Key, Settings.Current.Treemap.Colours.Length));
            }
            return _legend;
        }

        /// <summary>The extension of an entry's name as a number; <paramref name="dot"/> is where its dot is in the
        /// names (the complement of where, for a name of the two-byte pool).</summary>
        static ulong ExtensionKey(FileTree tree, int node, out int dot, out int length)
        {
            int start = tree.NameStart[node], len = tree.NameLen[node];
            if (start >= 0) return ExtensionKey(new ByteLetters(tree.Names), start, start + len, out dot, out length);
            ulong key = ExtensionKey(new CharLetters(tree.WideNames), ~start, ~start + len, out dot, out length);
            dot = ~dot;
            return key;
        }

        static ulong ExtensionKey<T>(T chars, int start, int end, out int dot, out int length) where T : struct, ILetters
        {
            dot = end - 1;
            while (dot > start && chars[dot] != '.') dot--;
            length = dot > start && dot + 1 < end ? end - dot : 0;
            if (length == 0) return 0;
            ulong hash = 14695981039346656037UL;
            for (int i = dot + 1; i < end; i++)
            {
                char c = chars[i];
                if (c >= 'A' && c <= 'Z') c = (char)(c + 32);
                else if (c > 127) c = char.ToLowerInvariant(c);
                hash = unchecked((hash ^ c) * 1099511628211UL);
            }
            return hash;
        }

        int SlotForKey(ulong key, int count) => key == 0 ? count - 1 :
            _preferredSlots.TryGetValue(key, out int slot) ? slot : (int)((key ^ (key >> 32)) % (uint)(count - 1));

        int ExtensionSlot(int node) => _tree.IsDir(node) ? _palette.Length :
            SlotForKey(ExtensionKey(_tree, node, out _, out _), _palette.Length);
    }
}
