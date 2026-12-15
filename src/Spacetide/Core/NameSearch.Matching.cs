using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Spacetide.Core.Rename;

namespace Spacetide.Core
{
    public static partial class NameSearch
    {
        /// <summary>Checks the parts of the query that the name alone can answer. Regex matching here allocates a
        /// string for this name. For a whole scan, <see cref="Find"/> reuses a string containing all names.</summary>
        internal static bool Matches(char[] s, int start, int len, Query q)
        {
            var entry = new Entry();
            return Matches(new ManagedCharLetters(s), start, len, q, ref entry);
        }

        /// <summary>The same for a file of a folder just listed, with what the listing said of it: its size, when it
        /// was last changed (a file time) and the folder it is in.</summary>
        internal static bool Matches(char[] s, int start, int len, Query q, long size, long modified, string folder)
        {
            var entry = new Entry { Known = true, Size = size, Modified = modified, In = folder };
            return Matches(new ManagedCharLetters(s), start, len, q, ref entry);
        }

        // A folder listing already owns the name. Match it in place and leave unmeasured
        // folder sizes unknown instead of treating a folder as an empty file.
        internal static bool Matches(string name, Query q, long size, long modified, string parent, bool folder)
        {
            var entry = new Entry { Known = true, Size = folder ? -1 : size, Modified = modified, In = parent, IsFolder = folder };
            return Matches(new StringLetters(name), 0, name.Length, q, ref entry);
        }

        static bool Matches<T>(T s, int start, int len, Query q, ref Entry entry) where T : struct, ILetters
        {
            if (q.IsRegex)
            {
                try { return q.Problem == null && (!q.HasRegexSize || !entry.Known || q.SizeMatches(entry.Size)) && q.Regex.IsMatch(s.Text(start, len)); }
                catch (RegexMatchTimeoutException) { return false; }
            }
            return q.Problem == null && (q.Extra == null || Passes(q.Extra, ref entry, s, start, len)) && NameHolds(s, start, len, q);
        }

        /// <summary>All plain words must occur somewhere in the name, and each wildcard must match the whole name.</summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        static bool NameHolds<T>(T s, int start, int len, Query q) where T : struct, ILetters
        {
            var words = q.Words;
            if (words.Length > 0)
            {
                if (q.Shifts != null)
                {
                    if (SkipIndexOf(s, start, len, words[0], q.Shifts) < 0) return false;
                }
                else if (IndexOf(s, start, len, words[0]) < 0) return false;
                for (int i = 1; i < words.Length; i++)
                    if (IndexOf(s, start, len, words[i]) < 0) return false;
            }
            var patterns = q.Patterns;
            for (int i = 0; i < patterns.Length; i++)
                if (!Glob(s, start, len, patterns[i])) return false;
            return true;
        }

        /// <summary>Whether an entry of a scan matches; <paramref name="text"/> is <see cref="TextOf"/> of the scan
        /// when the query is a regular expression (asked for once, before the entries are gone through).</summary>
        internal static bool Matches(FileTree t, int n, Query q, NameText text) => Matches(t, n, q, text, q.Regex);

        /// <summary>The same with a regular expression of the caller's own (<see cref="OwnRegex"/>): one for each thread
        /// that goes through a scan, as one shared by all is many times as slow (see <see cref="Find"/>).</summary>
        internal static bool Matches(FileTree t, int n, Query q, NameText text, Regex regex, byte[] ranks = null, int[] previousNames = null, RepeatedCapture repeated = null, FastRegex fastRegex = null)
        {
            if ((regex == null && fastRegex == null && repeated == null) || text == null)
            {
                if (q.IsRegex || q.Problem != null) return false;
                int start = t.NameStart[n], len = t.NameLen[n];
                return start >= 0 ? NameMatches(t, n, q, new ByteLetters(t.Names), start, len, null)
                    : NameMatches(t, n, q, new CharLetters(t.WideNames), ~start, len, null);
            }
            return (!q.HasRegexSize || q.SizeMatches(t.MetricOf(n))) && MatchRank(t, n, text.Text, q, false, ref regex, ranks, previousNames, repeated, fastRegex) >= 0;
        }

        /// <summary>Hot-loop overload with pre-fetched pools and path memo (used by LargestFilesView.Collect).</summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        internal static bool MatchesFast(FileTree t, int n, Query q, ByteLetters names, CharLetters wide, CompactLongs metric, PathMemo memo,
            NameText text, bool compile, ref Regex regex, byte[] ranks, int[] previousNames, RepeatedCapture repeated, FastRegex fastRegex)
        {
            if (text == null)
            {
                if (q.IsRegex || q.Problem != null) return false;
                int start = t.NameStart[n], len = t.NameLen[n];
                if (start >= 0)
                {
                    if (q.Extra != null)
                    {
                        var entry = new Entry { Tree = t, Node = n, Metric = metric, Memo = memo };
                        if (!Passes(q.Extra, ref entry, names, start, len)) return false;
                    }
                    return NameHolds(names, start, len, q);
                }
                else
                {
                    int wStart = ~start;
                    if (q.Extra != null)
                    {
                        var entry = new Entry { Tree = t, Node = n, Metric = metric, Memo = memo };
                        if (!Passes(q.Extra, ref entry, wide, wStart, len)) return false;
                    }
                    return NameHolds(wide, wStart, len, q);
                }
            }
            return (!q.HasRegexSize || q.SizeMatches(metric[n])) && MatchRank(t, n, text.Text, q, compile, ref regex, ranks, previousNames, repeated, fastRegex) >= 0;
        }

        static bool NameMatches<T>(FileTree t, int n, Query q, T names, int start, int len, PathMemo memo) where T : struct, ILetters
        {
            if (q.Extra != null)
            {
                var entry = new Entry { Tree = t, Node = n, Metric = t.MetricArray, Memo = memo ?? q.MemoFor(t) };
                if (!Passes(q.Extra, ref entry, names, start, len)) return false;
            }
            return NameHolds(names, start, len, q);
        }

        // Cross-folder name reuse only helps on an index with recurring names. A bounded sample
        // avoids paying to hash every name on a unique-name workload. It only selects a fast path.
        internal static int[] PreviousRegexNames(FileTree tree, NameText text, byte[] ranks, bool compile)
        {
            if (!compile || ranks == null) return null;
            try
            {
                var sample = new int[2048];
                int probes = Math.Min(tree.Count, sample.Length * 4);
                int stride = tree.Count / probes, repeats = 0;
                for (int i = 0; i < probes; i++)
                {
                    int node = i * stride;
                    int length = tree.NameLen[node], at = TextAt(tree, tree.NameStart[node]);
                    // Sampling includes unused record slots which the actual search never visits.
                    if (length == 0 || at < 0 || at > text.Text.Length - length) continue;
                    int slot = NameHash(text.Text, at, length) & (sample.Length - 1);
                    if (SameName(tree, text.Text, sample[slot] - 1, at, length) && ++repeats == 8)
                        return new int[1 << 18]; // One MiB shared by this scan's workers.
                    sample[slot] = node + 1;
                }
            }
            catch (OutOfMemoryException) { } // The ordinary matcher needs neither table.
            return null;
        }

        static int NameHash(string text, int start, int length)
        {
            int hash = 0;
            for (int i = 0; i < length; i++) hash = unchecked(hash * 31 + text[start + i]);
            return hash ^ (hash >> 12);
        }

        /// <summary>Where a name is in <see cref="NameText.Text"/>: the one-byte names first, then the others.</summary>
        static int TextAt(FileTree tree, int start) => start >= 0 ? start : tree.Names.Length + ~start;

        static bool SameName(FileTree tree, string text, int prior, int at, int length) =>
            prior >= 0 && tree.NameLen[prior] == length &&
            string.CompareOrdinal(text, at, text, TextAt(tree, tree.NameStart[prior]), length) == 0;

        // Zero in the optional per-node array is unchecked, one is a miss and two through five are
        // the four match ranks. Concurrent workers may compute the same byte. A timeout leaves it unchecked.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        static int MatchRank(FileTree tree, int node, string text, Query query, bool compile, ref Regex regex, byte[] ranks, int[] previousNames, RepeatedCapture repeated, FastRegex fastRegex)
        {
            int value = ranks == null ? 0 : ranks[node];
            return value != 0 ? value - 2 : MatchRankUncached(tree, node, text, query, compile, ref regex, ranks, previousNames, repeated, fastRegex);
        }

        static int MatchRankUncached(FileTree tree, int node, string text, Query query, bool compile, ref Regex regex, byte[] ranks, int[] previousNames, RepeatedCapture repeated, FastRegex fastRegex)
        {
            int start = tree.NameStart[node], length = tree.NameLen[node];
            int rank;
            int slot = 0;
            if (previousNames != null)
            {
                int at = TextAt(tree, start);
                slot = NameHash(text, at, length) & (previousNames.Length - 1);
                int prior = previousNames[slot] - 1;
                if (SameName(tree, text, prior, at, length))
                {
                    // Another worker may have published the node before its rank is visible. In that
                    // case compute it here. Collisions only cause a fresh match.
                    int value = ranks[prior];
                    if (value != 0)
                    {
                        ranks[node] = (byte)value;
                        return value - 2;
                    }
                }
            }
            // The bounds make anchors and lookarounds refer to this name inside the shared string.
            if (start < 0)
            {
                // a name beyond Latin-1: after the one-byte names in the shared string, or a string of its own
                var r = regex ?? (regex = OwnRegex(query, compile));
                var wide = new CharLetters(tree.WideNames);
                int from = ~start, at = tree.Names.Length + from;
                var match = text == null ? r.Match(wide.Text(from, length)) : r.Match(text, at, length);
                rank = match.Success ? RegexRank(wide, from, length, from + match.Index - (text == null ? 0 : at), match.Length) : -1;
            }
            else
            {
                var names = new ByteLetters(tree.Names);
                if (fastRegex != null && fastRegex.TryMatch(tree.Names, start, length, out int fastAt, out int fastLen))
                    rank = fastAt >= 0 ? RegexRank(names, start, length, fastAt, fastLen) : -1;
                else if (repeated != null && repeated.TryMatch(names, start, length, out int found, out int matched))
                    rank = found >= 0 ? RegexRank(names, start, length, found, matched) : -1;
                else
                {
                    var r = regex ?? (regex = OwnRegex(query, compile));
                    var match = text == null ? r.Match(names.Text(start, length)) : r.Match(text, start, length);
                    rank = match.Success ? RegexRank(names, start, length, text == null ? start + match.Index : match.Index, match.Length) : -1;
                }
            }
            if (ranks != null) ranks[node] = (byte)(rank + 2);
            if (previousNames != null) previousNames[slot] = node + 1;
            return rank;
        }

        /// <summary>A copy of the query's regular expression for one thread (null when it is none).</summary>
        internal static Regex OwnRegex(Query q, bool compile = false)
        {
            var regex = q.Regex;
            if (regex == null) return null;
            if (compile)
            {
                try
                {
                    var compiled = new Regex(regex.ToString(), regex.Options | RegexOptions.Compiled, regex.MatchTimeout);
                    // The framework creates the dynamic runner on its first match. Check it here so a
                    // runtime that forbids dynamic code can still search with the normal interpreter.
                    compiled.IsMatch(string.Empty);
                    return compiled;
                }
                catch (Exception ex) when (ex is System.Security.SecurityException || ex is NotSupportedException ||
                    ex is MemberAccessException || ex is InvalidProgramException || ex is RegexMatchTimeoutException) { }
            }
            return new Regex(regex.ToString(), regex.Options, regex.MatchTimeout);
        }

        // Compiling backreferences pays off when the same worker tries many names. Simple expressions
        // are cheaper to interpret. This only selects the engine; both use the same pattern and timeout.
        internal static bool CompileForScan(Query query, int count)
        {
            if (count < (1 << 20) || query.Regex == null) return false;
            string pattern = query.Regex.ToString();
            for (int i = 0; i + 1 < pattern.Length; i++)
            {
                if (pattern[i] != '\\') continue;
                char escaped = pattern[++i];
                if (escaped == 'k' || (escaped >= '1' && escaped <= '9')) return query.Regex.GetGroupNumbers().Length > 1;
            }
            return false;
        }

        /// <summary>How well a name matches the words: 0 it is the query; 1 it starts with the first word; 2 every word
        /// starts a word of it; 3 anything else (and every name a pattern alone found).</summary>
        internal static byte Rank(char[] s, int start, int len, Query q) => Rank(new ManagedCharLetters(s), start, len, q);

        internal static byte Rank<T>(T s, int start, int len, Query q) where T : struct, ILetters
        {
            if (q.Words.Length == 0) return 3;
            if (len == q.Whole.Length && IndexOf(s, start, len, q.Whole) == 0) return 0;
            if (IndexOf(s, start, Math.Min(len, q.Words[0].Length), q.Words[0]) == 0) return 1;
            foreach (var w in q.Words)
                if (!StartsAWord(s, start, len, w)) return 3;
            return 2;
        }

        /// <summary>The same for a regular expression's (first) match: 0 it is the whole name, 1 it is at the start,
        /// 2 at the start of a word, 3 anywhere else.</summary>
        internal static byte RegexRank(char[] s, int start, int len, int matchAt, int matchLength)
            => RegexRank(new ManagedCharLetters(s), start, len, matchAt, matchLength);

        internal static byte RegexRank<T>(T s, int start, int len, int matchAt, int matchLength) where T : struct, ILetters
        {
            if (matchAt == start) return (byte)(matchLength == len ? 0 : 1);
            return (byte)(matchAt < start + len && WordStart(s, start, matchAt) ? 2 : 3);
        }

        /// <summary>The upper-case word is found somewhere it starts a word.</summary>
        static bool StartsAWord<T>(T s, int start, int len, string upper, int from = 0) where T : struct, ILetters
        {
            while (from + upper.Length <= len)
            {
                int at = IndexOf(s, start + from, len - from, upper);
                if (at < 0) return false;
                if (WordStart(s, start, start + from + at)) return true;
                from += at + 1;
            }
            return false;
        }

        /// <summary>
        /// A word of a name starts at <paramref name="p"/>: at the name's start, after a space or any other character
        /// that is no letter or digit (My cat, my_cat, my.cat), where small letters turn capital (holidayPhotos), and
        /// where letters turn digits or back (IMG2024).
        /// </summary>
        static bool WordStart<T>(T s, int nameStart, int p) where T : struct, ILetters
        {
            if (p <= nameStart) return true;
            char before = s[p - 1], c = s[p];
            if (!char.IsLetterOrDigit(before) || !char.IsLetterOrDigit(c)) return true;
            if (char.IsDigit(before) != char.IsDigit(c)) return true;
            return char.IsLower(before) && char.IsUpper(c);
        }

        /// <summary>
        /// Returns the character ranges to highlight in one displayed name. Mark 1 identifies a word or pattern
        /// match. A regex capture group uses its group number plus one, so nested groups can have their own colour.
        /// For a wildcard such as *.mp4, only the .mp4 suffix is highlighted.
        /// </summary>
        public static List<(int Start, int Length, int Mark)> Marks(string name, Query q)
        {
            var spans = new List<(int Start, int Length, int Mark)>();
            if (string.IsNullOrEmpty(name) || q == null || q.IsEmpty || q.Problem != null) return spans;
            var mark = new int[name.Length];
            if (q.IsRegex)
            {
                var numbers = q.Regex.GetGroupNumbers().Where(n => n > 0).ToArray();
                try
                {
                    foreach (Match m in q.Regex.Matches(name))
                    {
                        for (int i = m.Index; i < m.Index + m.Length; i++) mark[i] = 1;
                        // the wider groups first, so that one inside another shows as itself
                        foreach (int n in numbers.OrderByDescending(n => m.Groups[n].Length))
                        {
                            var g = m.Groups[n];
                            if (g.Success)
                                for (int i = g.Index; i < g.Index + g.Length; i++) mark[i] = n + 1;
                        }
                    }
                }
                catch (RegexMatchTimeoutException) { return spans; }
            }
            else
            {
                var s = name.ToCharArray();
                if (!Matches(s, 0, s.Length, q)) return spans;
                foreach (var w in q.Words) WordMarks(s, w, mark);
                foreach (var p in q.Patterns) GlobMarks(s, p, mark, knownMatch: true);
                if (q.Extra != null) ExtraMarks(q.Extra, s, mark);
            }
            for (int i = 0; i < mark.Length; )
            {
                int from = i;
                while (i < mark.Length && mark[i] == mark[from]) i++;
                if (mark[from] != 0) spans.Add((from, i - from, mark[from]));
            }
            return spans;
        }

        /// <summary>Every place an upper-case word is found in a name.</summary>
        static void WordMarks(char[] s, string w, int[] mark)
        {
            for (int from = 0; from + w.Length <= s.Length; )
            {
                int at = IndexOf(new ManagedCharLetters(s), from, s.Length - from, w);
                if (at < 0) break;
                for (int i = 0; i < w.Length; i++) mark[from + at + i] = 1;
                from += at + Math.Max(1, w.Length);
            }
        }

        /// <summary>Mark the letters and ? positions of a whole-name pattern. Prefer an earlier match
        /// before the extension when the pattern does not specify one.</summary>
        static void GlobMarks(char[] name, string pattern, int[] mark, bool knownMatch = false)
        {
            int nameIndex = 0, patternIndex = 0;
            int lastStar = -1, starEnd = 0, marksBeforeStar = 0;
            var matchedPositions = new List<int>();
            while (nameIndex < name.Length)
            {
                if (patternIndex < pattern.Length && (pattern[patternIndex] == '?' || pattern[patternIndex] == NameComparer.Fold(name[nameIndex])))
                {
                    matchedPositions.Add(nameIndex++);
                    patternIndex++;
                    // Keep the first t in shot for sh*t, even if the final t in .txt qualified the name.
                    if (patternIndex == pattern.Length && nameIndex < name.Length && pattern[patternIndex - 1] != '?' &&
                        pattern.IndexOf('.') < 0 && nameIndex <= Array.LastIndexOf(name, '.'))
                    {
                        // A different alternative in a | group may have been the one that matched.
                        if (!knownMatch && !Glob(new ManagedCharLetters(name), 0, name.Length, pattern)) return;
                        break;
                    }
                }
                else if (patternIndex < pattern.Length && pattern[patternIndex] == '*')
                {
                    lastStar = patternIndex++;
                    starEnd = nameIndex;
                    marksBeforeStar = matchedPositions.Count;
                }
                else if (lastStar >= 0)
                {
                    // Let the last * consume one more character and retry the pattern after it.
                    patternIndex = lastStar + 1;
                    nameIndex = ++starEnd;
                    matchedPositions.RemoveRange(marksBeforeStar, matchedPositions.Count - marksBeforeStar);
                }
                else return;
            }
            while (patternIndex < pattern.Length && pattern[patternIndex] == '*') patternIndex++;
            if (patternIndex != pattern.Length) return;
            foreach (int position in matchedPositions) mark[position] = 1;
        }

        internal static int SkipIndexOf<T>(T names, int start, int length, string word, byte[] shifts) where T : struct, ILetters
        {
            if (word.Length > length) return -1;
            int last = word.Length - 1, end = start + length;
            char lastHi = word[last];
            char lastLo = (uint)(lastHi - 'A') <= 25 ? (char)(lastHi + 32) : lastHi;
            if (lastHi < 128)
            {
                for (int at = start + last; at < end;)
                {
                    char c = names[at];
                    if (c == lastHi || c == lastLo || (c >= 128 && NameComparer.Fold(c) == lastHi))
                    {
                        int first = at - last, i = 0;
                        while (i < last && NameComparer.Fold(names[first + i]) == word[i]) i++;
                        if (i == last) return first - start;
                    }
                    at += c < 256 ? shifts[c] : (byte)1;
                }
                return -1;
            }
            for (int at = start + last; at < end;)
            {
                char c = names[at];
                if (NameComparer.Fold(c) == lastHi)
                {
                    int first = at - last, i = 0;
                    while (i < last && NameComparer.Fold(names[first + i]) == word[i]) i++;
                    if (i == last) return first - start;
                }
                at += c < 256 ? shifts[c] : (byte)1;
            }
            return -1;
        }

        /// <summary>Where an upper-case word starts in a stretch of the names, in any case; -1 when it does not.</summary>
        static int IndexOf<T>(T s, int start, int len, string upper) where T : struct, ILetters
        {
            int m = upper.Length;
            if (m == 0) return 0;
            char first = upper[0];
            int end = start + len - m;
            if (first >= 128)
            {
                for (int p = start; p <= end; p++)
                {
                    char c = s[p];
                    if ((c == first || (c >= 128 && char.ToUpperInvariant(c) == first)) && Rest(s, p, upper)) return p - start;
                }
                return -1;
            }
            // Most positions fail on the first character. For ASCII, compare both cases directly.
            // Non-ASCII candidates still need Unicode case folding.
            char other = (uint)(first - 'A') <= 25 ? (char)(first + 32) : first;
            for (int p = start; p <= end; p++)
            {
                char c = s[p];
                if (c != first && c != other && (c < 128 || char.ToUpperInvariant(c) != first)) continue;
                if (Rest(s, p, upper)) return p - start;
            }
            return -1;
        }

        /// <summary>The word's letters after the first are at <paramref name="p"/>, in any case.</summary>
        static bool Rest<T>(T s, int p, string upper) where T : struct, ILetters
        {
            for (int j = 1; j < upper.Length; j++)
                if (NameComparer.Fold(s[p + j]) != upper[j]) return false;
            return true;
        }

        /// <summary>A whole name against a pattern of * (any run of characters) and ? (one character), in any case.</summary>
        static bool Glob<T>(T names, int start, int length, string pattern) where T : struct, ILetters
        {
            // A leading star followed by a fixed suffix (such as *.mp4) can be checked from the end.
            if (pattern.Length != 0 && pattern[0] == '*' && (length == 0 || names[start] != '*'))
            {
                int p = pattern.Length - 1, n = start + length;
                while (p > 0 && pattern[p] != '*')
                {
                    if (n == start) return false;
                    char c = names[--n];
                    if (pattern[p] != '?' && pattern[p] != c && pattern[p] != NameComparer.Fold(c)) return false;
                    p--;
                }
                if (p == 0) return true;
            }
            int nameIndex = 0, patternIndex = 0;
            int lastStar = -1, starEnd = 0;
            while (nameIndex < length)
            {
                if (patternIndex < pattern.Length && (pattern[patternIndex] == '?' || pattern[patternIndex] == NameComparer.Fold(names[start + nameIndex])))
                {
                    nameIndex++;
                    patternIndex++;
                }
                else if (patternIndex < pattern.Length && pattern[patternIndex] == '*')
                {
                    lastStar = patternIndex++;
                    starEnd = nameIndex;
                }
                else if (lastStar >= 0)
                {
                    // Let the last * consume one more character and retry the pattern after it.
                    patternIndex = lastStar + 1;
                    nameIndex = ++starEnd;
                }
                else return false;
            }
            while (patternIndex < pattern.Length && pattern[patternIndex] == '*') patternIndex++;
            return patternIndex == pattern.Length;
        }
    }
}
