using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Spacetide.Core
{
    /// <summary>
    /// Sorts large lists on all cores: pieces sorted side by side, then merged two by two, each merge itself split
    /// between threads.  For orders whose every comparison is a call into Windows - File Explorer's order of names
    /// (StrCmpLogicalW, about 0.15 microseconds a comparison) and the user's language - where one thread takes a
    /// second and more for half a million names.  Small lists are sorted as before, on the calling thread.
    /// </summary>
    /// <remarks>The merges are stable, so with a comparison that never calls two different items equal (ties broken by
    /// position, as the callers do) the result is exactly what one <see cref="Array.Sort{T}(T[], Comparison{T})"/> gives.</remarks>
    internal static class ParallelSort
    {
        /// <summary>Below this many items a list is sorted on the calling thread: starting threads would cost more.</summary>
        internal const int Min = 16384;
        /// <summary>The least a thread is given to sort on its own.</summary>
        const int PerPiece = 2048;

        // Only the last retained entry has to be in its final position to reject later hits.
        // Partition equal keys together and bound the work even on unfortunate input orders.
        internal static void KeepFirst(List<int> hits, int limit, Comparison<int> by)
        {
            if (limit >= hits.Count) return;
            if (limit == 0) { hits.Clear(); return; }
            int lo = 0, hi = hits.Count - 1, target = limit - 1;
            long budget = 4L * hits.Count;
            while (lo < hi)
            {
                budget -= hi - lo + 1;
                if (budget < 0)
                {
                    hits.Sort(by);
                    break;
                }
                int pivot = hits[lo + ((hi - lo) >> 1)];
                int left = lo, right = hi, at = lo;
                while (at <= right)
                {
                    int id = hits[at], cmp = by(id, pivot);
                    if (cmp < 0)
                    {
                        hits[at++] = hits[left];
                        hits[left++] = id;
                    }
                    else if (cmp > 0)
                    {
                        hits[at] = hits[right];
                        hits[right--] = id;
                    }
                    else at++;
                }
                if (target < left) hi = left - 1;
                else if (target > right) lo = right + 1;
                else break;
            }
            hits.RemoveRange(limit, hits.Count - limit);
        }

        /// <summary>Sorts <paramref name="items"/> by <paramref name="compare"/>, on all cores when it is long.</summary>
        public static void Sort(int[] items, Comparison<int> compare) => Sort(items, compare, Environment.ProcessorCount);

        /// <summary>As <see cref="Sort(int[], Comparison{int})"/> with at most <paramref name="threads"/> threads (the
        /// fixtures try several).</summary>
        internal static void Sort(int[] items, Comparison<int> compare, int threads)
        {
            int n = items.Length;
            int pieces = 1;
            if (n >= Min)
                while (pieces * 2 <= threads && n / (pieces * 2) >= PerPiece) pieces *= 2;
            if (pieces < 2)
            {
                Array.Sort(items, compare);
                return;
            }
            var bounds = new int[pieces + 1];
            for (int i = 0; i <= pieces; i++) bounds[i] = (int)((long)n * i / pieces);
            var comparer = Comparer<int>.Create(compare);
            Parallel.For(0, pieces, i => Array.Sort(items, bounds[i], bounds[i + 1] - bounds[i], comparer));

            // merge neighbouring pieces two by two until one is left; each merge is split into as many parts as it has
            // pieces, so every round keeps all the threads busy
            int[] from = items, to = new int[n];
            for (int width = 1; width < pieces; width *= 2)
            {
                int parts = 2 * width;   // per merge
                var src = from;
                var dst = to;
                Parallel.For(0, pieces, k =>
                {
                    int m = k / parts, part = k % parts;   // merge m, the part of it this task does
                    int lo = bounds[m * parts], mid = bounds[m * parts + width], hi = bounds[(m + 1) * parts];
                    int d0 = (int)((long)(hi - lo) * part / parts), d1 = (int)((long)(hi - lo) * (part + 1) / parts);
                    int a0 = TakenFromFirst(src, lo, mid, hi, d0, compare), a1 = TakenFromFirst(src, lo, mid, hi, d1, compare);
                    Merge(src, lo + a0, lo + a1, mid + d0 - a0, mid + d1 - a1, dst, lo + d0, compare);
                });
                from = dst;
                to = src;
            }
            if (!ReferenceEquals(from, items)) Array.Copy(from, items, n);
        }

        /// <summary>Sorts <paramref name="keys"/> and <paramref name="items"/> together by the keys, as
        /// <see cref="Array.Sort{TKey, TValue}(TKey[], TValue[], IComparer{TKey})"/> does; keys that compare equal keep
        /// the order they were in (as with LINQ's OrderBy), whatever the length.</summary>
        public static void Sort<T>(T[] keys, int[] items, IComparer<T> comparer)
        {
            int n = keys.Length;
            var order = new int[n];
            for (int i = 0; i < n; i++) order[i] = i;
            Sort(order, (a, b) =>
            {
                int c = comparer.Compare(keys[a], keys[b]);
                return c != 0 ? c : a.CompareTo(b);
            });
            var k2 = new T[n];
            var i2 = new int[n];
            for (int i = 0; i < n; i++)
            {
                k2[i] = keys[order[i]];
                i2[i] = items[order[i]];
            }
            Array.Copy(k2, keys, n);
            Array.Copy(i2, items, n);
        }

        /// <summary>How many of the first <paramref name="k"/> items of the merge of s[lo..mid) and s[mid..hi) come from
        /// the first run (on a tie the first run's item goes first).</summary>
        static int TakenFromFirst(int[] s, int lo, int mid, int hi, int k, Comparison<int> compare)
        {
            int first = mid - lo, second = hi - mid;
            int low = Math.Max(0, k - second), high = Math.Min(k, first);
            while (low < high)
            {
                int i = (low + high) >> 1, j = k - i;   // i < first and j >= 1 here
                if (compare(s[mid + j - 1], s[lo + i]) < 0) high = i;
                else low = i + 1;
            }
            return low;
        }

        static void Merge(int[] s, int a, int aEnd, int b, int bEnd, int[] d, int at, Comparison<int> compare)
        {
            while (a < aEnd && b < bEnd) d[at++] = compare(s[b], s[a]) < 0 ? s[b++] : s[a++];
            while (a < aEnd) d[at++] = s[a++];
            while (b < bEnd) d[at++] = s[b++];
        }
    }
}
