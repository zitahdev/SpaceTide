using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Spacetide.Core
{
    // Two bounded filename matchers for backreferences. Both report the first .NET match and its span.
    // On other syntax or names the normal regular expression engine supplies the match.
    internal sealed class RepeatedCapture
    {
        const string Atom = @"\[(?:\\.|[^\\\[\]])+\]|\\[dDsSwW]";
        static readonly Regex Syntax = new Regex(
            @"\A\((?:\?<(?<name>[A-Za-z_][A-Za-z_0-9]*)>)?(?<run>" + Atom + @")" +
            @"(?<quant>\+|\{(?<min>[1-9][0-9]{0,2})(?:(?<comma>,)(?<max>[0-9]{0,3}))?\})\??\)" +
            @"(?<separator>" + Atom + @"|[-_ ]|\\[.\-_ ])\.\*(?<lazy>\?)?(?:\\1|\\k<(?<ref>[A-Za-z_][A-Za-z_0-9]*)>)\z",
            RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, TimeSpan.FromMilliseconds(100));
        // One character followed immediately by one or more fixed-count references to it.
        static readonly Regex AdjacentSyntax = new Regex(
            @"\A\((?:\?<(?<name>[A-Za-z_][A-Za-z_0-9]*)>)?(?<run>" + Atom + @"|[.A-Za-z0-9 _-])\)" +
            @"(?:(?:\\1|\\k<(?<ref>[A-Za-z_][A-Za-z_0-9]*)>)(?<count>\{[1-9][0-9]{0,2}\}|))+\z",
            RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, TimeSpan.FromMilliseconds(100));

        readonly int _adjacent;
        RepeatedCapture(int adjacent) { _adjacent = adjacent; }

        readonly byte[] _kind = new byte[128];
        readonly char[] _fold = new char[128];
        readonly int _min, _max;
        readonly bool _lazy;

        RepeatedCapture(int min, int max, bool lazy) { _min = min; _max = max; _lazy = lazy; }

        internal static RepeatedCapture Create(Regex regex)
        {
            if (regex == null || (regex.Options & ~(RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled)) != 0)
                return null;
            bool ignoreCase = (regex.Options & RegexOptions.IgnoreCase) != 0;
            if (ignoreCase && (regex.Options & RegexOptions.CultureInvariant) == 0) return null;
            string pattern = regex.ToString();
            if (pattern.Length > 512 || !pattern.StartsWith("(", StringComparison.Ordinal)) return null;
            try
            {
                var parts = Syntax.Match(pattern);
                RepeatedCapture plan;
                if (parts.Success)
                {
                    if (parts.Groups["ref"].Success && parts.Groups["ref"].Value != parts.Groups["name"].Value) return null;
                    int min = parts.Groups["min"].Success ? int.Parse(parts.Groups["min"].Value, CultureInfo.InvariantCulture) : 1;
                    string maxText = parts.Groups["max"].Value;
                    int max = maxText.Length != 0 ? int.Parse(maxText, CultureInfo.InvariantCulture) :
                        parts.Groups["comma"].Success || parts.Groups["quant"].Value == "+" ? int.MaxValue : min;
                    plan = new RepeatedCapture(min, max, parts.Groups["lazy"].Success);
                }
                else
                {
                    parts = AdjacentSyntax.Match(pattern);
                    if (!parts.Success) return null;
                    foreach (Capture reference in parts.Groups["ref"].Captures)
                        if (reference.Value != parts.Groups["name"].Value) return null;
                    int total = 1;
                    foreach (Capture count in parts.Groups["count"].Captures)
                    {
                        string value = count.Value;
                        total += value.Length == 0 ? 1 : int.Parse(value.Substring(1, value.Length - 2), CultureInfo.InvariantCulture);
                    }
                    plan = new RepeatedCapture(total);
                }
                var options = regex.Options & ~RegexOptions.Compiled;
                var run = new Regex(parts.Groups["run"].Value, options, regex.MatchTimeout);
                var sep = plan._adjacent == 0 ? new Regex(parts.Groups["separator"].Value, options, regex.MatchTimeout) : null;
                for (int i = 0; i < plan._kind.Length; i++)
                {
                    char c = (char)i;
                    string one = c.ToString();
                    bool capture = run.IsMatch(one), separator = sep != null && sep.IsMatch(one);
                    if (capture && separator) return null;
                    plan._kind[i] = (byte)(capture ? 1 : separator ? 2 : 0);
                    plan._fold[i] = ignoreCase ? char.ToLowerInvariant(c) : c;
                }
                return plan;
            }
            catch (RegexMatchTimeoutException) { return null; }
            catch (ArgumentException) { return null; }
        }

        internal static bool CanRead(char[] text, int start, int length) => text != null && CanRead(new ManagedCharLetters(text), start, length);

        internal static bool CanRead<T>(T text, int start, int length) where T : struct, ILetters
        {
            if (length > 255) return false;
            int end = start + length;
            for (int p = start; p < end; p++)
                if (text[p] >= 128 || text[p] == '\n') return false;
            return true;
        }

        // On an ASCII name each separator uniquely determines the end of a possible capture.
        // The earliest start is the longest suffix of its preceding run that occurs after the separator.
        internal bool TryMatch(char[] text, int start, int length, out int at, out int matchLength)
            => TryMatch(new ManagedCharLetters(text), start, length, out at, out matchLength);

        internal bool TryMatch<T>(T text, int start, int length, out int at, out int matchLength) where T : struct, ILetters
        {
            at = -1;
            matchLength = 0;
            if (!CanRead(text, start, length)) return false;
            int end = start + length;
            if (_adjacent != 0)
            {
                int equal = 0;
                char previous = (char)0;
                for (int i = start; i < end; i++)
                {
                    char c = text[i], folded = _fold[c];
                    equal = _kind[c] == 0 ? 0 : folded == previous ? equal + 1 : 1;
                    if (equal == _adjacent)
                    {
                        at = i - equal + 1;
                        matchLength = equal;
                        break;
                    }
                    previous = folded;
                }
                return true;
            }
            if (length < 2 * _min + 1) return true;
            // The disjoint runs account for at most length characters in total. With the filename
            // length bound, following the suffixes takes at most 255 squared character comparisons.
            int run = 0;
            for (int separator = start; separator < end - _min; separator++)
            {
                int kind = _kind[text[separator]];
                if (kind == 1) { run++; continue; }
                if (kind == 2 && run >= _min)
                {
                    int cap = Math.Min(run, _max), best = 0, bestEnd = -1;
                    char last = _fold[text[separator - 1]];
                    for (int tail = separator + _min; tail < end; tail++)
                    {
                        if (_fold[text[tail]] != last) continue;
                        int possible = Math.Min(cap, tail - separator), size = 1;
                        while (size < possible && _fold[text[tail - size]] == _fold[text[separator - 1 - size]]) size++;
                        if (size >= _min && (size > best || (size == best && !_lazy)))
                        {
                            best = size;
                            bestEnd = tail + 1;
                        }
                    }
                    if (best > 0)
                    {
                        at = separator - best;
                        matchLength = bestEnd - at;
                        return true;
                    }
                }
                run = 0;
            }
            return true;
        }
    }
}
