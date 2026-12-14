using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Spacetide.UI
{
    /// <summary>
    /// How the Settings page reads its search box: plain words, never a pattern.  A setting is found when every word is
    /// in what it says - its name, its sentence, its choices, its card and section, and the other words people use for
    /// it - with capitals and accents ignored and the start of a word enough ("them" finds Theme).  Only when no
    /// setting has every word are words a letter or two off taken too ("thme", "shedule"), and the page says so.
    /// </summary>
    static class SettingsSearch
    {
        /// <summary>The words of a search as they are compared: folded, British spellings as the app writes them,
        /// each once.</summary>
        internal static string[] Words(string query)
        {
            var words = new List<string>();
            foreach (string part in (query ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
            {
                string word = Spelling(Fold(part, null));
                if (word.Length > 0 && !words.Contains(word)) words.Add(word);
            }
            return words.ToArray();
        }

        static string Spelling(string word)
        {
            foreach (var (british, used) in Spellings)
                if (word.Contains(british)) word = word.Replace(british, used);
            return word;
        }

        static readonly (string, string)[] Spellings =
        {
            ("colour", "color"), ("grey", "gray"), ("centre", "center"), ("behaviour", "behavior"), ("organis", "organiz"),
            ("minimis", "minimiz"), ("customis", "customiz"), ("favourite", "favorite"), ("licence", "license"),
        };

        /// <summary>
        /// The text in lower case without accents, as the search compares it.  <paramref name="map"/>, when given, gets
        /// for each character of the result the place in <paramref name="text"/> it came from (for marking what was
        /// found).
        /// </summary>
        internal static string Fold(string text, List<int> map)
        {
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c < 128)
                {
                    sb.Append(c >= 'A' && c <= 'Z' ? (char)(c + 32) : c);
                    map?.Add(i);
                    continue;
                }
                // .NET Framework rejects isolated surrogate halves and reserved noncharacters in Normalize.
                // Keep their UTF-16 units verbatim so pasted emoji and their highlight offsets stay intact.
                if (char.IsSurrogate(c) || char.GetUnicodeCategory(c) == UnicodeCategory.OtherNotAssigned)
                {
                    sb.Append(c);
                    map?.Add(i);
                    continue;
                }
                foreach (char part in c.ToString().Normalize(NormalizationForm.FormD))
                {
                    if (CharUnicodeInfo.GetUnicodeCategory(part) == UnicodeCategory.NonSpacingMark) continue;
                    sb.Append(char.ToLowerInvariant(part));
                    map?.Add(i);
                }
            }
            return sb.ToString();
        }

        /// <summary>The words of a folded text, for the search with a letter or two off.</summary>
        internal static string[] Split(string folded)
        {
            var words = new List<string>();
            int start = -1;
            for (int i = 0; i <= folded.Length; i++)
            {
                bool letter = i < folded.Length && char.IsLetterOrDigit(folded[i]);
                if (letter && start < 0) start = i;
                else if (!letter && start >= 0)
                {
                    words.Add(folded.Substring(start, i - start));
                    start = -1;
                }
            }
            return words.ToArray();
        }

        /// <summary>Every word is in the text; with <paramref name="near"/>, a word may also be a letter or two off one
        /// of its words (<paramref name="textWords"/>).</summary>
        internal static bool Matches(string folded, string[] textWords, string[] words, bool near)
        {
            foreach (string word in words)
                if (folded.IndexOf(word, StringComparison.Ordinal) < 0 && !(near && NearAny(word, textWords))) return false;
            return true;
        }

        static bool NearAny(string word, string[] textWords)
        {
            foreach (string w in textWords)
                if (Near(word, w)) return true;
            return false;
        }

        /// <summary>How many letters may be off: none in a short word, where one changes it into another word.</summary>
        static int Allowed(string word) => word.Length >= 8 ? 2 : word.Length >= 4 ? 1 : 0;

        /// <summary>The word is a letter or two off <paramref name="textWord"/>, or off its start ("shedul" for
        /// "schedule"): a letter missing, added, changed or two swapped.</summary>
        internal static bool Near(string word, string textWord)
        {
            int allowed = Allowed(word);
            if (allowed == 0 || textWord.Length < 3) return false;
            if (Distance(word, textWord, allowed) <= allowed) return true;
            // the start of a longer word, a letter more or less than the search
            for (int length = word.Length - allowed; length <= word.Length + allowed; length++)
                if (length >= 3 && length < textWord.Length && Distance(word, textWord.Substring(0, length), allowed) <= allowed) return true;
            return false;
        }

        /// <summary>The edits between two words (one letter missing, added or changed, or two side by side swapped
        /// each count one), worked out only as far as <paramref name="most"/>: past it, the answer is more.</summary>
        internal static int Distance(string a, string b, int most)
        {
            if (Math.Abs(a.Length - b.Length) > most) return most + 1;
            var before = new int[b.Length + 1];
            var previous = new int[b.Length + 1];
            var row = new int[b.Length + 1];
            for (int j = 0; j <= b.Length; j++) previous[j] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                row[0] = i;
                int best = row[0];
                for (int j = 1; j <= b.Length; j++)
                {
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    int value = Math.Min(Math.Min(previous[j] + 1, row[j - 1] + 1), previous[j - 1] + cost);
                    if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) value = Math.Min(value, before[j - 2] + 1);
                    row[j] = value;
                    if (value < best) best = value;
                }
                if (best > most) return most + 1;
                var spare = before;
                before = previous;
                previous = row;
                row = spare;
            }
            return previous[b.Length];
        }

        /// <summary>
        /// Where the words are in a text, to be marked: each place a word begins a word of the text, and with
        /// <paramref name="near"/> each word of the text a word is near.  A word inside another still finds the
        /// setting but is not marked, nor is a single letter: either would mark half the page, and each mark costs
        /// the page time as you type.  In order, none overlapping (places that overlap or touch are joined).
        /// </summary>
        internal static List<(int Start, int Length)> Marks(string text, string[] words, bool near)
        {
            var map = new List<int>(text.Length);
            string folded = Fold(text, map);
            var found = new List<(int Start, int End)>();   // in the folded text, End not included
            foreach (string word in words)
            {
                if (word.Length < 2) continue;
                for (int at = folded.IndexOf(word, StringComparison.Ordinal); at >= 0; at = folded.IndexOf(word, at + word.Length, StringComparison.Ordinal))
                    if (at == 0 || !char.IsLetterOrDigit(folded[at - 1])) found.Add((at, at + word.Length));
                if (!near) continue;
                int start = -1;
                for (int i = 0; i <= folded.Length; i++)
                {
                    bool letter = i < folded.Length && char.IsLetterOrDigit(folded[i]);
                    if (letter && start < 0) start = i;
                    else if (!letter && start >= 0)
                    {
                        if (Near(word, folded.Substring(start, i - start))) found.Add((start, i));
                        start = -1;
                    }
                }
            }
            found.Sort((x, y) => x.Start != y.Start ? x.Start.CompareTo(y.Start) : y.End.CompareTo(x.End));
            var marks = new List<(int Start, int Length)>();
            int markStart = -1, markEnd = -1;
            foreach (var (start, end) in found)
            {
                if (start <= markEnd) { markEnd = Math.Max(markEnd, end); continue; }
                if (markStart >= 0) marks.Add(Original(map, text, markStart, markEnd));
                markStart = start;
                markEnd = end;
            }
            if (markStart >= 0) marks.Add(Original(map, text, markStart, markEnd));
            return marks;
        }

        // the folded characters [start, end) as a stretch of the text they came from
        static (int Start, int Length) Original(List<int> map, string text, int start, int end)
        {
            int from = map[start];
            int to = end < map.Count ? map[end] : text.Length;
            return (from, Math.Max(1, to - from));
        }
    }
}
