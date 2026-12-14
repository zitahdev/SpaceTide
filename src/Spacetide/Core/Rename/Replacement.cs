using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Spacetide.Core.Rename
{
    /// <summary>
    /// What a regular expression's match becomes, as Replace writes it: .NET's own $1, ${name}, $&amp;, $`, $', $+, $_
    /// and $$ - and, as editors and many renamers have them, \U and \L (what follows in upper or lower case, until \E)
    /// and \u and \l (the next letter only): "\u\L$1" makes "JOHN" John.  A name cannot hold a \, so nothing else could
    /// be meant by one.  Read once per rule; it also says where each part of a new name came from, for the preview.
    /// </summary>
    sealed class Replacement
    {
        enum Kind { Text, Group, Other, Upper, Lower, End, UpperNext, LowerNext }

        struct Token
        {
            public Kind Kind;
            public string Text;   // Text: the letters; Other: which of $` $' $_
            public int Group;     // Group: its number (0: the whole match)
        }

        readonly Token[] _tokens;
        readonly string _with;
        /// <summary>\U \L \E \u or \l is used: .NET's Replace cannot do it alone.</summary>
        readonly bool _cases;
        readonly HashSet<int> _used;
        readonly long _literalLength, _references;
        // Leave room for later rules to shorten an intermediate result without allowing unbounded expansion.
        internal const int MaxResult = 64 * 1024;

        Replacement(Token[] tokens, string with, bool cases)
        {
            _tokens = tokens;
            _with = with;
            _cases = cases;
            _used = new HashSet<int>(tokens.Where(t => t.Kind == Kind.Group).Select(t => t.Group));
            foreach (var t in tokens)
            {
                if (t.Kind == Kind.Text) _literalLength += t.Text.Length;
                else if (t.Kind == Kind.Group || t.Kind == Kind.Other) _references++;
            }
        }

        /// <summary>
        /// The replacement read as .NET reads it.  <paramref name="problem"/> names a $3 or ${name} the pattern has no
        /// group for: .NET would put "$3" in the name as it is, which nobody means (a $ itself is written $$).
        /// </summary>
        public static Replacement Read(Regex regex, string with, out string problem)
        {
            problem = null;
            with = with ?? "";
            var numbers = regex.GetGroupNumbers();
            var groups = new HashSet<int>(numbers);
            int last = numbers.Max();
            var tokens = new List<Token>();
            var text = new StringBuilder();
            bool cases = false;
            void Flush()
            {
                if (text.Length == 0) return;
                tokens.Add(new Token { Kind = Kind.Text, Text = text.ToString() });
                text.Clear();
            }
            void Add(Kind kind, int group = 0, string other = null)
            {
                Flush();
                tokens.Add(new Token { Kind = kind, Group = group, Text = other });
            }
            string Missing(string what) => "The replacement's " + what + " stands for a group the pattern does not have (it has " +
                                           (numbers.Length <= 1 ? "none" : (numbers.Length - 1).ToString(CultureInfo.InvariantCulture)) + "). For a $ itself, write $$.";
            for (int i = 0; i < with.Length; i++)
            {
                char c = with[i];
                if (c == '\\' && i + 1 < with.Length && "ULEul".IndexOf(with[i + 1]) >= 0)
                {
                    char d = with[++i];
                    Add(d == 'U' ? Kind.Upper : d == 'L' ? Kind.Lower : d == 'E' ? Kind.End : d == 'u' ? Kind.UpperNext : Kind.LowerNext);
                    cases = true;
                    continue;
                }
                if (c != '$' || i + 1 >= with.Length)
                {
                    text.Append(c);
                    continue;
                }
                char next = with[i + 1];
                switch (next)
                {
                    case '$': text.Append('$'); i++; continue;
                    case '&': Add(Kind.Group, 0); i++; continue;
                    case '+': Add(Kind.Group, last); i++; continue;
                    case '`': case '\'': case '_': Add(Kind.Other, other: next.ToString()); i++; continue;
                }
                if (next >= '0' && next <= '9')
                {
                    // as .NET Framework reads it: all the digits are the group's number, and a number that is no group
                    // is no group at all - $10 with one group is "$10" (group 1 and a 0 is written ${1}0)
                    int j = i + 1;
                    while (j < with.Length && with[j] >= '0' && with[j] <= '9') j++;
                    string digits = with.Substring(i + 1, j - i - 1);
                    if (Number(digits, out int number) && groups.Contains(number))
                    {
                        Add(Kind.Group, number);
                        i = j - 1;
                        continue;
                    }
                    problem = problem ?? Missing("$" + digits);
                }
                else if (next == '{')
                {
                    int close = with.IndexOf('}', i + 2);
                    if (close > i + 2)
                    {
                        string name = with.Substring(i + 2, close - i - 2);
                        int number = name[0] >= '0' && name[0] <= '9'
                            ? Number(name, out int numeric) && groups.Contains(numeric) ? numeric : -1
                            : regex.GroupNumberFromName(name);
                        if (number >= 0)
                        {
                            Add(Kind.Group, number);
                            i = close;
                            continue;
                        }
                        problem = problem ?? Missing("${" + name + "}");
                    }
                    else problem = problem ?? "Close the replacement group with }. For a $ itself, write $$.";
                }
                text.Append('$');   // what follows is read on as it is
            }
            Flush();
            return new Replacement(tokens.ToArray(), with, cases);
        }

        static bool Number(string digits, out int value)
        {
            value = 0;
            foreach (char c in digits)
            {
                int digit = c - '0';
                if (digit < 0 || digit > 9 || value > (int.MaxValue - digit) / 10) return false;
                value = value * 10 + digit;
            }
            return true;
        }

        /// <summary>Every match in <paramref name="input"/> replaced.</summary>
        public string Apply(Regex regex, string input)
        {
            if (!_cases && input.Length + (input.Length + 1L) * (_literalLength + _references * input.Length) <= MaxResult)
                return regex.Replace(input, _with);
            Match match = regex.Match(input);
            if (!match.Success) return input;
            var made = new StringBuilder();
            int at = 0;
            for (; match.Success; match = match.NextMatch())
            {
                if (match.Index - at > MaxResult - made.Length) return null;
                made.Append(input, at, match.Index - at);
                if (!Append(match, input, made, null)) return null;
                at = match.Index + match.Length;
            }
            if (input.Length - at > MaxResult - made.Length) return null;
            return made.Append(input, at, input.Length - at).ToString();
        }

        /// <summary>What one match becomes; <paramref name="pieces"/>, if given, gets each piece and where it came
        /// from (the group's number, -1 for text of the replacement's own, -2 for text from elsewhere in the name).</summary>
        bool Append(Match m, string input, StringBuilder made, List<(string Text, int From)> pieces)
        {
            Kind mode = Kind.End, once = Kind.End;
            var letters = CultureInfo.CurrentCulture.TextInfo;   // as the Letter case rule changes them
            foreach (var t in _tokens)
            {
                string s;
                int from;
                switch (t.Kind)
                {
                    case Kind.Upper: case Kind.Lower: mode = t.Kind; continue;
                    case Kind.End: mode = once = Kind.End; continue;
                    case Kind.UpperNext: case Kind.LowerNext: once = t.Kind; continue;
                    case Kind.Text: s = t.Text; from = -1; break;
                    case Kind.Group: s = m.Groups[t.Group].Value; from = t.Group; break;
                    default:
                        s = t.Text == "`" ? input.Substring(0, m.Index) : t.Text == "'" ? input.Substring(m.Index + m.Length) : input;
                        from = -2;
                        break;
                }
                if (mode == Kind.Upper) s = letters.ToUpper(s);
                else if (mode == Kind.Lower) s = letters.ToLower(s);
                if (once != Kind.End && s.Length > 0)
                {
                    s = (once == Kind.UpperNext ? letters.ToUpper(s[0]) : letters.ToLower(s[0])) + s.Substring(1);
                    once = Kind.End;
                }
                if (s.Length > MaxResult - made.Length) return false;
                made.Append(s);
                pieces?.Add((s, from));
            }
            return true;
        }

        /// <summary>
        /// The replacement on <paramref name="input"/>, told part by part for the preview.  <paramref name="before"/>:
        /// the name as it is - what each match's groups found (marked by group: <see cref="NamePart.Mark"/> 2 for the
        /// first), what a match takes out (changed), the rest as it was.  <paramref name="after"/>: the new name - the
        /// groups again where the replacement puts them, in the same marks, and its own text (changed).  A group the
        /// replacement does not use is marked and taken out.  Returns the new name, as <see cref="Apply"/> makes it.
        /// </summary>
        public string Explain(Regex regex, string input, List<NamePart> before, List<NamePart> after)
        {
            var made = new StringBuilder();
            var numbers = regex.GetGroupNumbers().Where(n => n > 0).ToArray();
            int at = 0;
            foreach (Match m in regex.Matches(input))
            {
                if (m.Index > at) Same(input.Substring(at, m.Index - at));
                // the match letter by letter: the innermost group the replacement keeps it by, else the innermost group
                // it is in (taken out all the same), else the match itself (kept by $&, or taken out)
                int length = m.Length;
                var mark = new int[length];
                var kept = new bool[length];
                for (int k = 0; k < length; k++)
                {
                    int p = m.Index + k, inner = -1, innerKept = _used.Contains(0) ? 0 : -1, innerSize = int.MaxValue, keptSize = int.MaxValue;
                    foreach (int n in numbers)
                    {
                        var g = m.Groups[n];
                        if (!g.Success || p < g.Index || p >= g.Index + g.Length) continue;
                        if (g.Length < innerSize)
                        {
                            inner = n;
                            innerSize = g.Length;
                        }
                        if (_used.Contains(n) && g.Length < keptSize)
                        {
                            innerKept = n;
                            keptSize = g.Length;
                        }
                    }
                    kept[k] = innerKept >= 0;
                    int shown = innerKept > 0 ? innerKept : inner >= 0 ? inner : innerKept;
                    mark[k] = Mark(shown);
                }
                for (int k = 0; k < length; )
                {
                    int from = k;
                    while (k < length && mark[k] == mark[from] && kept[k] == kept[from]) k++;
                    before.Add(new NamePart { Text = input.Substring(m.Index + from, k - from), Mark = mark[from], Changed = !kept[from] });
                }
                var pieces = new List<(string Text, int From)>();
                if (!Append(m, input, made, pieces)) return null;
                foreach (var (text, from) in pieces)
                    if (text.Length > 0) after.Add(from >= 0 ? new NamePart { Text = text, Mark = Mark(from) } : new NamePart { Text = text, Changed = true });
                at = m.Index + m.Length;
            }
            if (at < input.Length) Same(input.Substring(at));
            return made.ToString();

            void Same(string text)
            {
                before.Add(new NamePart { Text = text });
                after.Add(new NamePart { Text = text });
                made.Append(text);
            }
        }

        static int Mark(int group) => group == int.MaxValue ? int.MaxValue : group + 1;
    }
}
