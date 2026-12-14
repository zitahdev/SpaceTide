using System;
using System.Collections.Generic;

namespace Spacetide.Core.Rename
{
    /// <summary>A stretch of a name: the same in the old and the new name, or only in this one.</summary>
    public struct NamePart
    {
        public string Text;
        public bool Changed;
        /// <summary>What a pattern found here: 0 nothing in particular, 1 the match (Search's words too), 2 and up a
        /// group of a regular expression - 2 its first ( ), 3 its second ...  Shown in the colour of that group, in
        /// the old name and in the new one alike.</summary>
        public int Mark;
    }

    /// <summary>
    /// What differs between a name and the name it becomes, letter by letter - so the preview can strike out in red
    /// what goes and mark in green what comes, and the eye finds the change in a long name at once.  Worked out only
    /// for the rows on screen.
    /// </summary>
    public static class NameDiff
    {
        /// <summary>Names longer than this in their differing middle are shown as all changed (the table would be large).</summary>
        const int MostCells = 40000;

        /// <summary>Letters in a row, between two changes, that count as unchanged.</summary>
        const int MinSame = 3;

        /// <summary>The old name in parts (changed: no longer there) and the new one (changed: newly there).</summary>
        public static void Compare(string before, string after, out NamePart[] gone, out NamePart[] added)
        {
            // what they share at the start and at the end needs no comparing
            int start = 0, most = Math.Min(before.Length, after.Length);
            while (start < most && before[start] == after[start]) start++;
            int end = 0;
            while (end < most - start && before[before.Length - 1 - end] == after[after.Length - 1 - end]) end++;
            int a = before.Length - start - end, b = after.Length - start - end;
            var keepA = new bool[a];
            var keepB = new bool[b];
            if (a > 0 && b > 0 && (long)a * b <= MostCells)
            {
                // the longest run of letters, in order, that both middles have (not necessarily side by side)
                var len = new ushort[a + 1, b + 1];
                for (int i = a - 1; i >= 0; i--)
                    for (int j = b - 1; j >= 0; j--)
                        len[i, j] = before[start + i] == after[start + j] ? (ushort)(len[i + 1, j + 1] + 1) : Math.Max(len[i + 1, j], len[i, j + 1]);
                // ... of which only stretches of three letters and more count as "the same": a lone 0 that two
                // otherwise different names happen to share would only break the marking into crumbs
                int run = 0;
                for (int i = 0, j = 0; ; )
                {
                    bool same = i < a && j < b && before[start + i] == after[start + j];
                    if (same)
                    {
                        keepA[i++] = true;
                        keepB[j++] = true;
                        run++;
                        continue;
                    }
                    if (run > 0 && run < MinSame)
                        for (int k = 1; k <= run; k++) keepA[i - k] = keepB[j - k] = false;
                    run = 0;
                    if (i >= a || j >= b) break;
                    if (len[i + 1, j] >= len[i, j + 1]) i++;
                    else j++;
                }
            }
            gone = Parts(before, start, keepA);
            added = Parts(after, start, keepB);
        }

        static NamePart[] Parts(string name, int start, bool[] keepMiddle)
        {
            var parts = new List<NamePart>();
            int from = 0;
            bool changed = false;
            for (int i = 0; i <= name.Length; i++)
            {
                bool c = i < name.Length && i >= start && i < start + keepMiddle.Length && !keepMiddle[i - start];
                if (i < name.Length && c == changed) continue;
                if (i > from) parts.Add(new NamePart { Text = name.Substring(from, i - from), Changed = changed });
                from = i;
                changed = c;
            }
            return parts.ToArray();
        }
    }
}
