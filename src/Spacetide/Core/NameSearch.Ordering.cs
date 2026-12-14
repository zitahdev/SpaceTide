using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Spacetide.Core
{
    public static partial class NameSearch
    {
        // Smaller keys sort first. In best-match order the rank takes precedence over the size.
        const int NodeMask = (1 << RankShift) - 1;
        static long SortKey(FileTree tree, CompactLongs sizes, Order order, bool descending, int node)
        {
            if (order == Order.Size) return descending ? long.MaxValue - Math.Max(0, sizes[node]) : sizes[node];
            if (order == Order.Changed) return descending ? long.MaxValue - Math.Max(0, tree.Modified[node]) : tree.Modified[node];

            const int sizeBits = 56;
            const long maxSize = (1L << sizeBits) - 1;
            long size = Math.Min(maxSize, Math.Max(0, sizes[node & NodeMask]));
            return ((long)(node >> RankShift) << sizeBits) | (maxSize - size);
        }

        static List<int> OrderMatches(FileTree tree, int[] ids, CompactLongs sizes, Order order, bool descending,
                                      int limit, CancellationToken ct, bool keepRanks = false)
        {
            if (limit == 0) return new List<int>();
            if (order == Order.Name || order == Order.Folder)
            {
                if (limit >= ids.Length && ids.Length >= ParallelSort.Min)
                {
                    if (order == Order.Folder) return AllByFolder(tree, ids, descending, ct);
                    Comparison<int> by = descending
                        ? (Comparison<int>)((a, b) => CompareNames(tree, b, a))
                        : (a, b) => CompareNames(tree, a, b);
                    ParallelSort.Sort(ids, by);
                    ct.ThrowIfCancellationRequested();
                    return new List<int>(ids);
                }
                if (order == Order.Name) return FirstByName(tree, ids, limit, descending, ct);
                return FirstByFolder(tree, ids, limit, descending, ct);
            }

            List<int> Result(int[] sorted, int count)
            {
                var result = new List<int>(new ArraySegment<int>(sorted, 0, Math.Min(sorted.Length, count)));
                if (order == Order.Best && !keepRanks)
                    for (int i = 0; i < result.Count; i++) result[i] &= NodeMask;
                return result;
            }
            if (limit == int.MaxValue && ids.Length >= ParallelSort.Min)
            {
                ParallelSort.Sort(ids, (a, b) => SortKey(tree, sizes, order, descending, a)
                    .CompareTo(SortKey(tree, sizes, order, descending, b)));
                ct.ThrowIfCancellationRequested();
                return Result(ids, ids.Length);
            }
            if (ids.Length <= (long)limit * 4)
            {
                var keys = new long[ids.Length];
                for (int i = 0; i < ids.Length; i++) keys[i] = SortKey(tree, sizes, order, descending, ids[i]);
                Array.Sort(keys, ids);
                return Result(ids, limit);
            }
            // A common query may match millions of names. A bounded max-heap keeps the worst retained key
            // at the root, so one comparison can discard a match that would fall outside the limit.
            var heapIds = new int[limit];
            var heapKeys = new long[limit];
            SelectBest(tree, sizes, order, descending, ids, 0, ids.Length, heapIds, heapKeys);
            Array.Sort(heapKeys, heapIds);
            return Result(heapIds, limit);
        }

        // The heap can occupy the front of the input. Only slots already visited are overwritten,
        // so the next batch can be appended after the retained IDs without rebuilding their keys.
        static void SelectBest(FileTree tree, CompactLongs sizes, Order order, bool descending, int[] ids,
            int start, int end, int[] heapIds, long[] heapKeys)
        {
            int limit = heapKeys.Length, heapCount = start;
            for (int matchIndex = start; matchIndex < end; matchIndex++)
            {
                int node = ids[matchIndex];
                long key = SortKey(tree, sizes, order, descending, node);
                int slot;
                if (heapCount < limit)
                {
                    // Insert at the end and sift up.
                    for (slot = heapCount++; slot > 0; slot = (slot - 1) / 2)
                    {
                        int parent = (slot - 1) / 2;
                        if (heapKeys[parent] >= key) break;
                        heapKeys[slot] = heapKeys[parent];
                        heapIds[slot] = heapIds[parent];
                    }
                }
                else if (key < heapKeys[0])
                {
                    // Replace the root and sift down.
                    for (slot = 0; ; )
                    {
                        int child = 2 * slot + 1;
                        if (child >= limit) break;
                        if (child + 1 < limit && heapKeys[child + 1] > heapKeys[child]) child++;
                        if (heapKeys[child] <= key) break;
                        heapKeys[slot] = heapKeys[child];
                        heapIds[slot] = heapIds[child];
                        slot = child;
                    }
                }
                else continue;
                heapKeys[slot] = key;
                heapIds[slot] = node;
            }
        }

        /// <summary>Keeps the first matches by name with single-byte first-character rejection against the current cutoff.</summary>
        static List<int> FirstByName(FileTree t, int[] ids, int limit, bool descending, CancellationToken ct, SearchWorker worker = null)
        {
            Comparison<int> by = descending
                ? (Comparison<int>)((a, b) => CompareNames(t, b, a))
                : (a, b) => CompareNames(t, a, b);
            if (ids != null && ids.Length <= (long)limit * 4)
            {
                Array.Sort(ids, by);
                return ids.Take(limit).ToList();
            }
            var best = new List<int>(limit * 4);
            var starts = t.NameStart;
            var lens = t.NameLen;
            var bytes = t.Names;
            int worst = -1;
            int worstFirst = -1; // folded ASCII first char of worst; -1 for empty or non-ASCII
            bool worstDigit = false;
            void UpdateWorst(int w)
            {
                worst = w;
                worstFirst = -1;
                worstDigit = false;
                int s = starts[w];
                if (s >= 0 && lens[w] > 0)
                {
                    byte b = bytes[s];
                    if (b < 128)
                    {
                        worstFirst = (uint)(b - 'a') <= 25 ? b - 32 : b;
                        worstDigit = b >= '0' && b <= '9';
                    }
                }
            }
            var chunks = worker == null ? new[] { new ArraySegment<int>(ids) } : worker.Blocks();
            foreach (var chunk in chunks)
            for (int i = 0; i < chunk.Count; i++)
            {
                int id = chunk.Array[i];
                if (worst >= 0)
                {
                    if (worstFirst >= 0)
                    {
                        int s = starts[id];
                        if (s >= 0 && lens[id] > 0)
                        {
                            byte b = bytes[s];
                            if (b < 128 && !(worstDigit && b >= '0' && b <= '9'))
                            {
                                int f = (uint)(b - 'a') <= 25 ? b - 32 : b;
                                if (descending ? f < worstFirst : f > worstFirst) continue;
                            }
                        }
                    }
                    int cmp = descending ? CompareNames(t, worst, id) : CompareNames(t, id, worst);
                    if (cmp >= 0) continue;
                }
                best.Add(id);
                if (best.Count < limit * 4) continue;
                ct.ThrowIfCancellationRequested();
                ParallelSort.KeepFirst(best, limit, by);
                UpdateWorst(best[limit - 1]);
            }
            if (best.Count > limit) ParallelSort.KeepFirst(best, limit, by);
            if (worker == null) best.Sort(by);
            return best;
        }

        // A later page needs the full order. Rank each distinct path once so workers can compare
        // numbers instead of walking the same path prefixes for every pair of files.
        static List<int> AllByFolder(FileTree tree, int[] ids, bool descending, CancellationToken ct)
        {
            var parents = tree.Parent;
            var ranks = new Dictionary<int, int>();
            for (int i = 0; i < ids.Length; i++)
            {
                if ((i & 32767) == 0) ct.ThrowIfCancellationRequested();
                ranks[parents[ids[i]]] = 0;
            }
            var folders = ranks.Keys.ToArray();
            var paths = new string[folders.Length];
            for (int i = 0; i < folders.Length; i++)
            {
                if ((i & 1023) == 0) ct.ThrowIfCancellationRequested();
                paths[i] = folders[i] >= 0 ? tree.GetPath(folders[i]) : "";
            }
            var comparer = StringComparer.OrdinalIgnoreCase;
            ParallelSort.Sort(paths, folders, comparer);
            int rank = 0;
            for (int i = 0; i < folders.Length; i++)
            {
                // Case-only path differences still sort together by file name.
                if (i > 0 && !comparer.Equals(paths[i - 1], paths[i])) rank++;
                ranks[folders[i]] = rank;
            }
            ct.ThrowIfCancellationRequested();
            ParallelSort.Sort(ids, (a, b) =>
            {
                int pa = parents[a], pb = parents[b];
                int c = pa == pb ? 0 : ranks[pa] - ranks[pb];
                if (c == 0) c = CompareNames(tree, a, b);
                return descending ? -c : c;
            });
            ct.ThrowIfCancellationRequested();
            return new List<int>(ids);
        }

        /// <summary>Keeps the first matches by folder, then name, with one cached path per compared folder.</summary>
        static List<int> FirstByFolder(FileTree t, int[] ids, int limit, bool descending, CancellationToken ct,
            SearchWorker[] workers = null, int count = 0)
        {
            var parents = t.Parent;
            var paths = new Dictionary<int, string>();
            int folder1 = int.MinValue, folder2 = int.MinValue;
            string path1 = null, path2 = null;
            string PathOf(int folder)
            {
                if (folder == folder1) return path1;
                if (folder == folder2) return path2;
                if (!paths.TryGetValue(folder, out string p)) paths[folder] = p = folder >= 0 ? t.GetPath(folder) : "";
                folder2 = folder1;
                path2 = path1;
                folder1 = folder;
                path1 = p;
                return p;
            }
            // Most folders miss the cutoff on their first comparison. Use the path scratch buffer
            // for that comparison and keep a string only for folders that can still contribute.
            int CompareFolder(int folder, string cutoff)
            {
                if (paths.TryGetValue(folder, out var path))
                    return string.Compare(path, cutoff, StringComparison.OrdinalIgnoreCase);
                if (folder < 0) return -cutoff.Length;
                t.CopyPathToScratch(folder, out var buffer, out int start, out int length);
                int n = Math.Min(length, cutoff.Length);
                for (int i = 0; i < n; i++)
                {
                    char a = buffer[start + i], b = cutoff[i];
                    if ((a | b) >= 128)
                        return string.Compare(new string(buffer, start, length), cutoff, StringComparison.OrdinalIgnoreCase);
                    if (a == b) continue;
                    int diff = Rename.NameComparer.Fold(a) - Rename.NameComparer.Fold(b);
                    if (diff != 0) return diff;
                }
                return length - cutoff.Length;
            }
            int Compare(int a, int b)
            {
                int pa = parents[a], pb = parents[b];
                int c = pa == pb ? 0 : string.Compare(PathOf(pa), PathOf(pb), StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : CompareNames(t, a, b);
            }
            Comparison<int> by = descending ? (Comparison<int>)((a, b) => Compare(b, a)) : Compare;
            if (ids != null && ids.Length <= (long)limit * 4)
            {
                Array.Sort(ids, by);
                return ids.Take(limit).ToList();
            }
            var best = new List<int>(limit * 4);
            // Once a folder sorts past the cutoff, every later hit in that folder is discarded without
            // formatting or comparing its path again.
            var bits = (ids?.Length ?? count) >= (parents.Length + 7L) / 8
                ? new uint[(parents.Length + 31) >> 5] : null;
            var excluded = bits == null ? new HashSet<int>() : null;
            int worst = -1, worstParent = -1;
            string worstPath = null;
            int lastExcluded = int.MinValue;
            var chunks = workers == null ? new[] { new ArraySegment<int>(ids) } : workers.SelectMany(worker => worker.Blocks());
            foreach (var chunk in chunks)
            for (int i = 0; i < chunk.Count; i++)
            {
                int id = chunk.Array[i];
                if (worst >= 0)
                {
                    int parent = parents[id];
                    if (parent == lastExcluded) continue;
                    int folderOrder = 0;
                    if (parent != worstParent)
                    {
                        if (parent >= 0 && (bits != null ? (bits[parent >> 5] & (1u << (parent & 31))) != 0 : excluded.Contains(parent)))
                        {
                            lastExcluded = parent;
                            continue;
                        }
                        folderOrder = CompareFolder(parent, worstPath);
                        if (descending) folderOrder = -folderOrder;
                        if (folderOrder > 0)
                        {
                            if (parent >= 0)
                            {
                                if (bits != null) bits[parent >> 5] |= 1u << (parent & 31);
                                else excluded.Add(parent);
                                lastExcluded = parent;
                            }
                            continue;
                        }
                    }
                    if (folderOrder == 0)
                    {
                        int nc = descending ? CompareNames(t, worst, id) : CompareNames(t, id, worst);
                        if (nc >= 0) continue;
                    }
                }
                best.Add(id);
                if (best.Count < limit * 4) continue;
                ct.ThrowIfCancellationRequested();
                ParallelSort.KeepFirst(best, limit, by);
                worst = best[limit - 1];
                worstParent = parents[worst];
                worstPath = PathOf(worstParent);
            }
            if (best.Count > limit) ParallelSort.KeepFirst(best, limit, by);
            best.Sort(by);
            return best;
        }

        /// <summary>
        /// Two names in the order people expect: in any case of the letters, and a run of digits by its value (IMG2
        /// before IMG10).  On the names where they lie: no string is made.
        /// </summary>
        internal static int CompareNames(char[] a, int startA, int lenA, char[] b, int startB, int lenB)
            => CompareNames(new ManagedCharLetters(a), startA, lenA, new ManagedCharLetters(b), startB, lenB);

        /// <summary>Two entries of a scan by name, wherever their letters are kept.</summary>
        internal static int CompareNames(FileTree t, int a, int b)
        {
            int sa = t.NameStart[a], sb = t.NameStart[b], la = t.NameLen[a], lb = t.NameLen[b];
            var bytes = new ByteLetters(t.Names);
            if ((sa | sb) >= 0) return CompareNames(bytes, sa, la, bytes, sb, lb);
            var wide = new CharLetters(t.WideNames);
            if (sa >= 0) return CompareNames(bytes, sa, la, wide, ~sb, lb);
            if (sb >= 0) return CompareNames(wide, ~sa, la, bytes, sb, lb);
            return CompareNames(wide, ~sa, la, wide, ~sb, lb);
        }

        static int CompareNames<A, B>(A a, int startA, int lenA, B b, int startB, int lenB)
            where A : struct, ILetters where B : struct, ILetters
        {
            int i = 0, j = 0;
            while (i < lenA && j < lenB)
            {
                char x = a[startA + i], y = b[startB + j];
                if (x >= '0' && x <= '9' && y >= '0' && y <= '9')
                {
                    // two numbers: without their leading zeros, the longer is the larger; equally long, digit by digit
                    int i0 = i, j0 = j;
                    while (i < lenA && a[startA + i] == '0') i++;
                    while (j < lenB && b[startB + j] == '0') j++;
                    int di = i, dj = j;
                    while (i < lenA && a[startA + i] >= '0' && a[startA + i] <= '9') i++;
                    while (j < lenB && b[startB + j] >= '0' && b[startB + j] <= '9') j++;
                    if (i - di != j - dj) return (i - di).CompareTo(j - dj);
                    for (int k = 0; k < i - di; k++)
                        if (a[startA + di + k] != b[startB + dj + k]) return a[startA + di + k].CompareTo(b[startB + dj + k]);
                    if (di - i0 != dj - j0) return (dj - j0).CompareTo(di - i0);   // the same value: more zeros first (007 before 7)
                    continue;
                }
                if (x != y)
                {
                    char ux = Rename.NameComparer.Fold(x), uy = Rename.NameComparer.Fold(y);
                    if (ux != uy) return ux.CompareTo(uy);
                }
                i++;
                j++;
            }
            return (lenA - i).CompareTo(lenB - j);
        }
    }
}
