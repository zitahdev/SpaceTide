using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Spacetide.Core
{
    public static partial class NameSearch
    {
        static readonly ConditionalWeakTable<FileTree, WordIndex> _wordIndexes = new ConditionalWeakTable<FileTree, WordIndex>();

        static readonly ConditionalWeakTable<FileTree, RegexIndex> _regexIndexes = new ConditionalWeakTable<FileTree, RegexIndex>();

        // Sort, kind and Largest Files filter changes can reuse matches. Keep one byte per node for
        // the last expression on a large scope. Each caller still applies its own filters and sort.
        sealed class RegexIndex
        {
            internal int Version;
            internal string Pattern;
            internal byte[] Ranks;
            internal RegexResult LastResult;
        }

        readonly struct RegexResultKey : IEquatable<RegexResultKey>
        {
            readonly Kind _kind;
            readonly Order _order;
            readonly bool _descending;
            readonly SizeMetric _metric;
            readonly long _min, _max;

            public RegexResultKey(Query query, Kind kind, Order order, bool descending, SizeMetric metric)
            {
                _kind = kind;
                _order = order;
                _descending = descending;
                _metric = metric;
                _min = query.RegexMin;
                _max = query.RegexMax;
            }

            public bool Equals(RegexResultKey other) => _kind == other._kind && _order == other._order &&
                _descending == other._descending && _metric == other._metric && _min == other._min && _max == other._max;
        }

        sealed class RegexResult
        {
            internal RegexResultKey Key;
            internal int[] Nodes;
            internal int Total;
            internal WeakReference<NameText> Text;
        }

        // Reusing match ranks still visits every name and sorts its hits. Keep one bounded result for a
        // whole-scan query that can be repeated when the user returns to Search or changes the page size.
        const int MaxRegexResultNodes = 16 * 1024;

        static List<int> ReuseRegexResult(FileTree tree, int version, Query query, RegexResultKey key, int limit,
            out int total, out NameText text)
        {
            total = 0;
            text = null;
            if (!_regexIndexes.TryGetValue(tree, out var index)) return null;
            RegexResult cached;
            lock (index)
            {
                if (tree.Version != version || index.Version != version || index.Pattern != query.Regex.ToString()) return null;
                cached = index.LastResult;
            }
            if (cached == null || !cached.Key.Equals(key) || Math.Min(cached.Total, limit) > cached.Nodes.Length) return null;
            total = cached.Total;
            cached.Text.TryGetTarget(out text);
            return new List<int>(new ArraySegment<int>(cached.Nodes, 0, Math.Min(total, limit)));
        }

        static void RememberRegexResult(FileTree tree, int version, RegexResultKey key, byte[] ranks,
            NameText text, List<int> ids, int total)
        {
            if (ids.Count > MaxRegexResultNodes || !_regexIndexes.TryGetValue(tree, out var index)) return;
            lock (index)
            {
                if (tree.Version != version || index.Version != version || index.Ranks != ranks) return;
                if (index.LastResult?.Key.Equals(key) == true && index.LastResult.Nodes.Length >= ids.Count) return;
                index.LastResult = new RegexResult { Key = key, Nodes = ids.ToArray(), Total = total, Text = new WeakReference<NameText>(text) };
            }
        }

        internal static byte[] RegexRanks(FileTree tree, Query query, NameText text, int count, out bool fresh)
        {
            fresh = false;
            if (text == null || text.Version != tree.Version || tree.Count < 32768) return null;
            bool broad = count >= Math.Max(32768, tree.Count / 8);
            if (!_regexIndexes.TryGetValue(tree, out var index))
            {
                if (!broad) return null;
                index = _regexIndexes.GetOrCreateValue(tree);
            }
            lock (index)
            {
                string pattern = query.Regex.ToString();
                if (index.Version == text.Version && index.Pattern == pattern) return index.Ranks;
                if (!broad) return null;
                // Drop the previous expression before asking for another potentially large array.
                // In-flight readers keep their own references. Matching also works without a cache.
                index.Ranks = null;
                index.Pattern = null;
                index.LastResult = null;
                byte[] ranks;
                try { ranks = new byte[tree.Count]; }
                catch (OutOfMemoryException) { return null; }
                fresh = true;
                index.Version = text.Version;
                index.Pattern = pattern;
                return index.Ranks = ranks;
            }
        }

        // A required word that contains an earlier query can only match the nodes that query found.
        // Keep four complete, selective root searches. Each holds at most 512 KiB of node IDs.
        sealed class WordIndex
        {
            internal const int MaxNodes = 131072;
            readonly string[] _words = new string[4];
            readonly int[][] _nodes = new int[4][];
            int _version = -1, _next;

            void CheckVersion(int version)
            {
                if (_version == version) return;
                Array.Clear(_words, 0, _words.Length);
                Array.Clear(_nodes, 0, _nodes.Length);
                _version = version;
            }

            internal int[] Candidates(string[] words, int version)
            {
                lock (this)
                {
                    CheckVersion(version);
                    int[] best = null;
                    for (int i = 0; i < _nodes.Length; i++)
                    {
                        var nodes = _nodes[i];
                        if (nodes == null || (best != null && nodes.Length >= best.Length)) continue;
                        foreach (var word in words)
                        {
                            if (word.IndexOf(_words[i], StringComparison.Ordinal) < 0) continue;
                            best = nodes;
                            break;
                        }
                    }
                    return best;
                }
            }

            internal void Add(string word, int[] matches, bool ranked, FileTree tree, int version)
            {
                lock (this)
                {
                    if (tree.Version != version) return;
                    CheckVersion(version);
                    if (Array.IndexOf(_words, word) >= 0) return;
                    var nodes = new int[matches.Length];
                    int mask = ranked ? (1 << RankShift) - 1 : -1;
                    for (int i = 0; i < nodes.Length; i++) nodes[i] = matches[i] & mask;
                    _words[_next] = word;
                    _nodes[_next] = nodes;
                    _next = (_next + 1) % _words.Length;
                }
            }
        }
    }
}
