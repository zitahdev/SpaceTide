using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Spacetide.Core
{
    /// <summary>
    /// What a search can ask beyond words in a name, written the way the well-known search tools write it:
    /// <para><c>size:&gt;1gb</c>, <c>size:10mb..50mb</c>, <c>size:empty</c> - by size;
    /// <c>date:today</c>, <c>date:7days</c>, <c>date:2024</c>, <c>date:&gt;2024-06-01</c>, <c>date:2023..2024</c> - by
    /// last change (<c>dm:</c> is the same); <c>ext:mp4;mkv</c> - by extension; <c>video:</c>, <c>audio:</c>,
    /// <c>pic:</c>, <c>doc:</c>, <c>zip:</c>, <c>exe:</c>, <c>code:</c> - by kind; <c>file:</c> and <c>folder:</c>;
    /// <c>path:word</c>, or any word with a backslash in it (<c>downloads\</c>, <c>projects\*.zip</c>) - by the folders
    /// above; <c>!word</c> - not; <c>a|b</c> - either; <c>"two words"</c> - with the space, and as written.</para>
    /// <para>None of ! | " : \ can be in a file's name, except the !: a name that starts with one is found by
    /// writing it in quotes.</para>
    /// <para>Words and patterns that stand alone stay where they were (<see cref="Query.Words"/>,
    /// <see cref="Query.Patterns"/>), so a search without any of this is gone through exactly as before; everything
    /// else is a list of groups, of each of which one part must hold (<see cref="Query.Extra"/>).  They are asked
    /// before the name is looked at, the cheapest first: a size or a date is one number compared, and passes over
    /// most of a drive before a single letter is read.</para>
    /// </summary>
    public static partial class NameSearch
    {
        /// <summary>The kinds of part, in the order they are asked: what costs least first.</summary>
        internal enum TermKind : byte { Size, Date, Files, Folders, Ext, Category, Word, Pattern, Path }

        internal sealed class Term
        {
            public TermKind Kind;
            public bool Not;
            /// <summary>Word, Pattern, Path: the text, upper case.  Files, Folders, Category: a word the name must hold as well, or null.</summary>
            public string Text;
            /// <summary>Path with a backslash: what the folder's path must end with (with the backslash), and what the name must start with or match.</summary>
            public string Before, After;
            public bool AfterIsPattern;
            /// <summary>Size (bytes) and Date (file times): from Min to Max, both included.</summary>
            public long Min, Max;
            /// <summary>Ext: the extensions, upper case, without their dots.</summary>
            public string[] Exts;
            public FileCategory Category;
            /// <summary>Path: which of the memo's lists is this part's.</summary>
            public int Memo;
            /// <summary>The name alone cannot say whether this holds.</summary>
            public bool NeedsEntry => Kind <= TermKind.Folders || Kind == TermKind.Path;
        }

        /// <summary>
        /// What is known of each folder for the parts that ask about the path: whether its own path holds the text (then
        /// everything in it is found), and whether it ends with what stands before the text's last backslash (then what
        /// is in it is found by its name).  Worked out the first time a folder is asked about - a path is put together
        /// once per folder, not once per file - and by whichever thread comes first: two that come at once write the
        /// same answer.  It knows the scan only by its size and holds on to nothing of it.
        /// </summary>
        internal sealed class PathMemo
        {
            readonly WeakReference<FileTree> _tree;
            readonly WeakReference<NativeArray<byte>> _names;
            readonly int _count;
            public readonly byte[][] Of;
            public const byte Known = 1, Inside = 2, Ends = 4;

            public PathMemo(FileTree t, int terms)
            {
                _tree = new WeakReference<FileTree>(t);
                _names = new WeakReference<NativeArray<byte>>(t.Names);
                _count = t.Count;
                Of = new byte[terms][];
                int cap = Math.Max(1, t.DirCount);
                for (int i = 0; i < terms; i++) Of[i] = new byte[cap];
            }

            public bool IsFor(FileTree t) =>
                _count == t.Count && _tree.TryGetTarget(out var tree) && ReferenceEquals(tree, t) && _names.TryGetTarget(out var names) && ReferenceEquals(names, t.Names);
        }

        /// <summary>One entry as the parts see it: of a scan (<see cref="Tree"/> and <see cref="Node"/>), or - a
        /// folder just listed - by what its listing said.</summary>
        internal struct Entry
        {
            public FileTree Tree;
            public int Node;
            public CompactLongs Metric;
            public PathMemo Memo;
            /// <summary>Without a scan: a file, and what its listing said of it is given here.</summary>
            public bool Known, IsFolder;
            public long Size, Modified;
            public string In;
        }

        // ------------------------------------------------------------------ reading a query

        /// <summary>
        /// Takes a query apart.  <paramref name="words"/> and <paramref name="patterns"/>: what stands alone, upper
        /// case; <paramref name="extra"/>: the groups, or null when there are none; <paramref name="problem"/>: a filter
        /// that cannot be read, in words.
        /// </summary>
        internal static void Read(string text, out string[] words, out string[] patterns, out string whole, out Term[][] extra, out int pathTerms, out string problem)
        {
            problem = null;
            pathTerms = 0;
            var plainWords = new List<string>();
            var plainPatterns = new List<string>();
            var groups = new List<Term[]>();
            bool onlyPlain = true;
            foreach (var alternatives in Split(text))
            {
                var terms = new List<Term>();
                foreach (var a in alternatives)
                {
                    var term = ReadTerm(a.Text, a.QuoteAt, ref problem);
                    if (term != null) terms.Add(term);
                }
                if (terms.Count == 0) continue;
                if (terms.Count == 1 && !terms[0].Not && terms[0].Kind == TermKind.Word) plainWords.Add(terms[0].Text);
                else if (terms.Count == 1 && !terms[0].Not && terms[0].Kind == TermKind.Pattern) plainPatterns.Add(terms[0].Text);
                else
                {
                    onlyPlain = false;
                    foreach (var term in terms)
                        if (term.Kind == TermKind.Path) term.Memo = pathTerms++;
                    groups.Add(terms.ToArray());
                }
            }
            words = plainWords.ToArray();
            patterns = plainPatterns.ToArray();
            // a name that is the query itself comes first: only words and patterns can be a name
            whole = onlyPlain ? string.Join(" ", text.Replace("\"", "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant() : "";
            // the cheapest group first (a group costs what its dearest part does); as written among equals
            extra = groups.Count == 0 ? null : groups.OrderBy(g => g.Max(x => (int)x.Kind)).ToArray();
        }

        struct Piece
        {
            public string Text;
            /// <summary>Where the first quote stood (what comes after it is taken as written); -1 when there is none.</summary>
            public int QuoteAt;
        }

        /// <summary>The query in groups: split at spaces, and a | joins what stands on either side of it into one
        /// group.  A space or a | inside quotes is part of the text.</summary>
        static List<List<Piece>> Split(string text)
        {
            var groups = new List<List<Piece>>();
            var now = new StringBuilder();
            int quoteAt = -1;
            bool quoted = false, either = false;
            void End()
            {
                if (now.Length > 0)
                {
                    var piece = new Piece { Text = now.ToString(), QuoteAt = quoteAt };
                    if (either && groups.Count > 0) groups[groups.Count - 1].Add(piece);
                    else groups.Add(new List<Piece> { piece });
                    either = false;
                }
                now.Clear();
                quoteAt = -1;
            }
            foreach (char c in text)
            {
                if (c == '"')
                {
                    quoted = !quoted;
                    if (quoteAt < 0) quoteAt = now.Length;
                }
                else if (!quoted && c == ' ') End();
                else if (!quoted && c == '|')
                {
                    End();
                    either = true;
                }
                else now.Append(c);
            }
            End();
            return groups;
        }

        static readonly Dictionary<string, FileCategory> KindWords = new Dictionary<string, FileCategory>(StringComparer.OrdinalIgnoreCase)
        {
            ["video"] = FileCategory.Video, ["videos"] = FileCategory.Video,
            ["audio"] = FileCategory.Audio, ["music"] = FileCategory.Audio,
            ["pic"] = FileCategory.Images, ["pics"] = FileCategory.Images, ["picture"] = FileCategory.Images, ["pictures"] = FileCategory.Images,
            ["image"] = FileCategory.Images, ["images"] = FileCategory.Images, ["photo"] = FileCategory.Images, ["photos"] = FileCategory.Images,
            ["doc"] = FileCategory.Documents, ["docs"] = FileCategory.Documents, ["document"] = FileCategory.Documents, ["documents"] = FileCategory.Documents,
            ["zip"] = FileCategory.Archives, ["archive"] = FileCategory.Archives, ["archives"] = FileCategory.Archives,
            ["exe"] = FileCategory.Apps, ["app"] = FileCategory.Apps, ["apps"] = FileCategory.Apps, ["program"] = FileCategory.Apps, ["programs"] = FileCategory.Apps,
            ["code"] = FileCategory.Code,
        };

        /// <summary>The filters by name, for a message about one that is not known.</summary>
        internal const string Known = "size:, date:, ext:, path:, file:, folder:, video:, audio:, pic:, doc:, zip:, exe: and code:";

        static Term ReadTerm(string x, int quoteAt, ref string problem)
        {
            bool not = false;
            if (x.Length > 0 && x[0] == '!' && quoteAt != 0)
            {
                if (x.Length == 1) return null;
                not = true;
                x = x.Substring(1);
                if (quoteAt > 0) quoteAt--;
            }
            int colon = x.IndexOf(':');
            // (a letter and a colon is a drive, C: or C:\Users - part of a path, not a filter)
            bool drive = colon == 1 && char.IsLetter(x[0]) && (x.Length == 2 || x[2] == '\\');
            if (colon > 0 && !drive && (quoteAt < 0 || colon < quoteAt))
            {
                string name = x.Substring(0, colon).ToLowerInvariant(), value = x.Substring(colon + 1);
                Term term = null;
                switch (name)
                {
                    case "size":
                        if (SizeRange(value, out long least, out long most)) term = new Term { Kind = TermKind.Size, Min = least, Max = most };
                        else problem = problem ?? "size: needs a size, such as size:>1gb, size:<500kb or size:10mb..50mb.";
                        break;
                    case "date": case "dm": case "modified": case "datemodified":
                        if (DateRange(value, DateTime.Now, out long from, out long to)) term = new Term { Kind = TermKind.Date, Min = from, Max = to };
                        else problem = problem ?? name + ": needs a day or a time, such as " + name + ":today, " + name + ":7days, " + name + ":2024, " + name + ":>2024-06-01 or " + name + ":2023..2024.";
                        break;
                    case "ext":
                        var exts = value.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(e => e.Trim().TrimStart('*').TrimStart('.').ToUpperInvariant()).Where(e => e.Length > 0).ToArray();
                        if (exts.Length > 0) term = new Term { Kind = TermKind.Ext, Exts = exts };
                        else problem = problem ?? "ext: needs one or more extensions, such as ext:mp4 or ext:jpg;png.";
                        break;
                    case "path":
                        if (value.Length > 0) term = PathTerm(value);
                        else problem = problem ?? "path: needs part of a folder's name or path, such as path:downloads.";
                        break;
                    case "file": case "files":
                        term = new Term { Kind = TermKind.Files, Text = value.Length > 0 ? value.ToUpperInvariant() : null };
                        break;
                    case "folder": case "folders": case "dir":
                        term = new Term { Kind = TermKind.Folders, Text = value.Length > 0 ? value.ToUpperInvariant() : null };
                        break;
                    default:
                        if (KindWords.TryGetValue(name, out var category)) term = new Term { Kind = TermKind.Category, Category = category, Text = value.Length > 0 ? value.ToUpperInvariant() : null };
                        else problem = problem ?? "\"" + name + ":\" is not a filter Search knows. It knows " + Known + ".";
                        break;
                }
                if (term != null) term.Not = not;
                return term;
            }
            if (x.Length == 0) return null;
            Term plain = x.IndexOf('\\') >= 0 ? PathTerm(x)
                       : new Term { Kind = x.IndexOfAny(new[] { '*', '?' }) >= 0 ? TermKind.Pattern : TermKind.Word, Text = x.ToUpperInvariant() };
            plain.Not = not;
            return plain;
        }

        static Term PathTerm(string value)
        {
            string upper = value.ToUpperInvariant();
            var term = new Term { Kind = TermKind.Path, Text = upper };
            int slash = upper.LastIndexOf('\\');
            if (slash >= 0)
            {
                term.Before = upper.Substring(0, slash + 1);
                term.After = upper.Substring(slash + 1);
                term.AfterIsPattern = term.After.IndexOfAny(new[] { '*', '?' }) >= 0;
            }
            return term;
        }

        /// <summary>A size as written: 1gb, 500 kb, 1.5m, 2048 (bytes); 1 KB is 1,024 bytes, as the lists show sizes.</summary>
        static bool Size(string v, out long bytes, bool roundUp = false, bool exact = false)
        {
            bytes = 0;
            v = v.Trim().ToLowerInvariant().Replace(',', '.');
            int digits = 0;
            while (digits < v.Length && (char.IsDigit(v[digits]) || v[digits] == '.')) digits++;
            if (digits == 0 || !decimal.TryParse(v.Substring(0, digits), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal n)) return false;
            int shift;
            switch (v.Substring(digits).Trim())
            {
                case "": case "b": case "bytes": shift = 0; break;
                case "k": case "kb": shift = 10; break;
                case "m": case "mb": shift = 20; break;
                case "g": case "gb": shift = 30; break;
                case "t": case "tb": shift = 40; break;
                default: return false;
            }
            long unit = 1L << shift;
            if (n > long.MaxValue / (decimal)unit) return false;
            // File sizes are whole bytes. A lower bound rounds up, as does the first
            // excluded byte of a strict upper bound. Exact matches must be representable.
            decimal value = n * unit;
            if (value > long.MaxValue) return false;
            bytes = (long)(roundUp ? decimal.Ceiling(value) : value);
            if (exact && bytes != value) return false;
            return true;
        }

        /// <summary>From how many bytes to how many: &gt;1gb, &gt;=1gb, &lt;500kb, &lt;=500kb, 10mb..50mb, empty; a size alone is that much or more.</summary>
        internal static bool SizeRange(string v, out long min, out long max)
        {
            min = 0;
            max = long.MaxValue;
            v = v.Trim();
            if (v.Equals("empty", StringComparison.OrdinalIgnoreCase))
            {
                max = 0;
                return true;
            }
            int dots = v.IndexOf("..", StringComparison.Ordinal);
            if (dots >= 0) return Size(v.Substring(0, dots), out min, roundUp: true) && Size(v.Substring(dots + 2), out max) && min <= max;
            long n;
            if (v.StartsWith("="))
            {
                if (!Size(v.Substring(1), out min, exact: true)) return false;
                max = min;
                return true;
            }
            if (v.StartsWith(">=")) return Size(v.Substring(2), out min, roundUp: true);
            if (v.StartsWith("<=")) return Size(v.Substring(2), out max);
            if (v.StartsWith(">"))
            {
                if (!Size(v.Substring(1), out n) || n == long.MaxValue) return false;
                min = n + 1;
                return true;
            }
            if (v.StartsWith("<"))
            {
                if (!Size(v.Substring(1), out n, roundUp: true) || n == 0) return false;
                max = n - 1;
                return true;
            }
            return Size(v, out min, roundUp: true);
        }

        /// <summary>
        /// A stretch of time as written, by this PC's clock: today, yesterday, thisweek, lastmonth, thisyear...; 7days,
        /// 2weeks, 6months, 1year (that long back from now, "last7days" too); a year, a month or a day (2024, 2024-06,
        /// 2024-06-01).  From <paramref name="from"/> up to, not including, <paramref name="to"/>.
        /// </summary>
        static bool Period(string v, DateTime now, out DateTime from, out DateTime to)
        {
            from = to = DateTime.MaxValue;
            v = v.Trim().ToLowerInvariant();
            var today = now.Date;
            switch (v)
            {
                case "today": from = today; to = today.AddDays(1); return true;
                case "yesterday": from = today.AddDays(-1); to = today; return true;
                case "thisweek": case "lastweek":
                    int back = ((int)today.DayOfWeek - (int)CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek + 7) % 7;
                    from = today.AddDays(-back - (v == "lastweek" ? 7 : 0));
                    to = from.AddDays(7);
                    return true;
                case "thismonth": from = new DateTime(today.Year, today.Month, 1); to = from.AddMonths(1); return true;
                case "lastmonth": to = new DateTime(today.Year, today.Month, 1); from = to.AddMonths(-1); return true;
                case "thisyear": from = new DateTime(today.Year, 1, 1); to = from.AddYears(1); return true;
                case "lastyear": to = new DateTime(today.Year, 1, 1); from = to.AddYears(-1); return true;
            }
            string back2 = v.StartsWith("last") ? v.Substring(4) : v;
            int digits = 0;
            while (digits < back2.Length && char.IsDigit(back2[digits])) digits++;
            if (digits > 0 && digits < back2.Length && digits <= 5 && int.TryParse(back2.Substring(0, digits), out int n))
            {
                try
                {
                    switch (back2.Substring(digits))
                    {
                        case "hour": case "hours": from = now.AddHours(-n); return true;
                        case "day": case "days": from = now.AddDays(-n); return true;
                        case "week": case "weeks": from = now.AddDays(-7.0 * n); return true;
                        case "month": case "months": from = now.AddMonths(-n); return true;
                        case "year": case "years": from = now.AddYears(-n); return true;
                    }
                }
                catch (ArgumentOutOfRangeException) { return false; }    // (more years back than there are)
            }
            var parts = v.Split('-', '/', '.');
            if (parts.Length < 1 || parts.Length > 3 || parts[0].Length != 4) return false;
            var numbers = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++)
                if (parts[i].Length == 0 || parts[i].Length > 4 || !parts[i].All(char.IsDigit) || !int.TryParse(parts[i], out numbers[i])) return false;
            try
            {
                from = new DateTime(numbers[0], parts.Length > 1 ? numbers[1] : 1, parts.Length > 2 ? numbers[2] : 1);
                to = parts.Length == 1 ? from.AddYears(1) : parts.Length == 2 ? from.AddMonths(1) : from.AddDays(1);
                return true;
            }
            catch (ArgumentOutOfRangeException) { return false; }
        }

        /// <summary>From which moment to which, as file times: a stretch of time, one after or before it (&gt; &gt;= &lt; &lt;=), or from one to another (2023..2024-06).</summary>
        internal static bool DateRange(string v, DateTime now, out long min, out long max)
        {
            min = 1;    // (0 is "not known", which is in no stretch of time)
            max = long.MaxValue;
            v = v.Trim();
            // Parsed calendar boundaries have no Kind. Like the dates shown in results, they are local.
            long Time(DateTime d) => d == DateTime.MaxValue ? long.MaxValue : d.ToFileTime();
            try
            {
                DateTime from, to;
                int dots = v.IndexOf("..", StringComparison.Ordinal);
                if (dots >= 0)
                {
                    if (!Period(v.Substring(0, dots), now, out from, out _) || !Period(v.Substring(dots + 2), now, out _, out to)) return false;
                    min = Time(from);
                    max = to == DateTime.MaxValue ? long.MaxValue : Time(to) - 1;
                    return min <= max;
                }
                string op = v.StartsWith(">=") || v.StartsWith("<=") ? v.Substring(0, 2) : v.StartsWith(">") || v.StartsWith("<") ? v.Substring(0, 1) : "";
                if (!Period(v.Substring(op.Length), now, out from, out to)) return false;
                bool open = to == DateTime.MaxValue;    // "7days": from then until now, with no end of its own
                switch (op)
                {
                    case ">": if (open) return false; min = Time(to); break;
                    case ">=": min = Time(from); break;
                    case "<": max = Time(from) - 1; break;
                    case "<=": max = open ? long.MaxValue : Time(to) - 1; break;
                    default: min = Time(from); max = open ? long.MaxValue : Time(to) - 1; break;
                }
                return true;
            }
            catch (ArgumentOutOfRangeException) { return false; }    // (a date before file times begin)
        }

        // ------------------------------------------------------------------ asking

        /// <summary>Every group has a part that holds.  Without a scan and without what a listing said
        /// (<see cref="Entry.Known"/>), a part that needs more than the name is taken to hold: only the name is asked.</summary>
        internal static bool Passes<T>(Term[][] extra, ref Entry e, T s, int start, int len) where T : struct, ILetters
        {
            foreach (var group in extra)
            {
                bool any = false;
                foreach (var term in group)
                {
                    if (e.Tree == null && !e.Known && term.NeedsEntry || Holds(term, ref e, s, start, len) != term.Not)
                    {
                        any = true;
                        break;
                    }
                }
                if (!any) return false;
            }
            return true;
        }

        static bool Holds<T>(Term term, ref Entry e, T s, int start, int len) where T : struct, ILetters
        {
            var t = e.Tree;
            switch (term.Kind)
            {
                case TermKind.Size:
                    long size = t != null ? e.Metric[e.Node] : e.Size;
                    return size >= term.Min && size <= term.Max;
                case TermKind.Date:
                    long when = t != null ? t.Modified[e.Node] : e.Modified;
                    return when >= term.Min && when <= term.Max;
                case TermKind.Files:
                case TermKind.Folders:
                    bool folder = t != null ? t.IsDir(e.Node) : e.IsFolder;
                    return folder == (term.Kind == TermKind.Folders) && (term.Text == null || IndexOf(s, start, len, term.Text) >= 0);
                case TermKind.Ext:
                    int dot = len - 1;
                    while (dot > 0 && s[start + dot] != '.') dot--;
                    if (dot <= 0) return false;
                    int extLen = len - dot - 1;
                    foreach (string ext in term.Exts)
                        if (ext.Length == extLen && IndexOf(s, start + dot + 1, extLen, ext) == 0) return true;
                    return false;
                case TermKind.Category:
                    var category = t != null ? FileTypes.Of(t, e.Node) : e.IsFolder ? FileCategory.Folder : FileTypes.OfName(s.Text(start, len));
                    return category == term.Category && (term.Text == null || IndexOf(s, start, len, term.Text) >= 0);
                case TermKind.Word:
                    return IndexOf(s, start, len, term.Text) >= 0;
                case TermKind.Pattern:
                    return Glob(s, start, len, term.Text);
                default:
                    return InPath(term, ref e, s, start, len);
            }
        }

        /// <summary>The entry's path holds the text: its folder's does (so the entry is somewhere below what was asked
        /// for), or the text ends in the entry's own name.</summary>
        static bool InPath<T>(Term term, ref Entry e, T s, int start, int len) where T : struct, ILetters
        {
            byte folder;
            var t = e.Tree;
            if (t != null)
            {
                int parent = e.Node == t.Root ? -1 : t.Parent[e.Node];
                if (parent < 0) folder = PathMemo.Known;
                else
                {
                    int slot = t._dirIndex.SlotOf(parent);
                    if (slot < 0) folder = PathMemo.Known;
                    else
                    {
                        var known = e.Memo.Of[term.Memo];
                        folder = known[slot];
                        if (folder == 0) folder = EvalFolder(t, term, parent, slot, known);
                    }
                }
            }
            else folder = OfFolder(term, e.In ?? "");
            if ((folder & PathMemo.Inside) != 0) return true;
            if (term.Before == null) return IndexOf(s, start, len, term.Text) >= 0;
            if ((folder & PathMemo.Ends) == 0) return false;
            if (term.AfterIsPattern) return Glob(s, start, len, term.After);
            return term.After.Length <= len && IndexOf(s, start, term.After.Length, term.After) == 0;
        }

        /// <summary>Computes and memoizes <paramref name="term"/> for folder <paramref name="folder"/> without allocating
        /// path strings. A term without a backslash cannot span a separator, so checking parent ancestry plus the folder's
        /// own name in-place gives the exact answer.</summary>
        static byte EvalFolder(FileTree t, Term term, int folder, int folderSlot, byte[] known)
        {
            var dirIndex = t._dirIndex;
            if (term.Before == null)
            {
                // Walk up to the nearest memoized ancestor (or Root), then propagate down.
                int cur = folder;
                int depth = 0;
                byte anc = 0;
                // Small stack of unmemoized ancestors on the way up.
                int[] chain = null;
                int c0 = -1, c1 = -1, c2 = -1, c3 = -1;
                while (cur >= 0)
                {
                    // A combined tree's label is the root path only for the root itself.
                    if (cur == t.Root && t.Parts != null && cur != folder) break;
                    int cs = dirIndex.SlotOf(cur);
                    byte k = cs >= 0 ? known[cs] : (byte)0;
                    if (k != 0) { anc = k; break; }
                    if (depth == 0) c0 = cur;
                    else if (depth == 1) c1 = cur;
                    else if (depth == 2) c2 = cur;
                    else if (depth == 3) c3 = cur;
                    else
                    {
                        if (chain == null) chain = new int[32];
                        int idx = depth - 4;
                        if (idx == chain.Length) Array.Resize(ref chain, chain.Length * 2);
                        chain[idx] = cur;
                    }
                    depth++;
                    if (cur == t.Root) break;
                    cur = t.Parent[cur];
                }
                bool inside = (anc & PathMemo.Inside) != 0;
                var bytePool = new ByteLetters(t.Names);
                var widePool = new CharLetters(t.WideNames);
                for (int d = depth - 1; d >= 0; d--)
                {
                    int node = d == 0 ? c0 : d == 1 ? c1 : d == 2 ? c2 : d == 3 ? c3 : chain[d - 4];
                    if (!inside)
                    {
                        if (node == t.Root)
                        {
                            string rp = t.RootPath;
                            if (rp.Length > 0 && rp.ToUpperInvariant().IndexOf(term.Text, StringComparison.Ordinal) >= 0) inside = true;
                        }
                        else
                        {
                            int ns = t.NameStart[node], nl = t.NameLen[node];
                            bool hit = ns >= 0 ? IndexOf(bytePool, ns, nl, term.Text) >= 0 : IndexOf(widePool, ~ns, nl, term.Text) >= 0;
                            if (hit) inside = true;
                        }
                    }
                    int nsSlot = dirIndex.SlotOf(node);
                    if (nsSlot >= 0) known[nsSlot] = (byte)(inside ? PathMemo.Known | PathMemo.Inside : PathMemo.Known);
                }
                return known[folderSlot];
            }
            // Path with a backslash: if parent is already Inside (and no trailing pattern), this folder is Inside too.
            if (!term.AfterIsPattern && folder != t.Root)
            {
                int up = t.Parent[folder];
                if (up >= 0 && (up != t.Root || t.Parts == null))
                {
                    int upSlot = dirIndex.SlotOf(up);
                    if (upSlot >= 0 && (known[upSlot] & PathMemo.Inside) != 0)
                        return known[folderSlot] = PathMemo.Known | PathMemo.Inside;
                }
            }
            t.CopyPathToScratch(folder, out var buf, out int at, out int len);
            if (len == 0) return known[folderSlot] = PathMemo.Known;
            // Ensure a trailing backslash in the scratch view without allocating a string.
            bool addSlash = buf[at + len - 1] != '\\';
            if (addSlash)
            {
                if (at > 0)
                {
                    // Shift left by 1 only if needed; cheaper to copy into scratch when at == 0.
                    Array.Copy(buf, at, buf, at - 1, len);
                    at--;
                    buf[at + len] = '\\';
                    len++;
                }
                else
                {
                    var grown = new char[len + 1];
                    Array.Copy(buf, 0, grown, 0, len);
                    grown[len] = '\\';
                    buf = grown;
                    len++;
                }
            }
            var chars = new ManagedCharLetters(buf);
            byte res = PathMemo.Known;
            if (!term.AfterIsPattern && IndexOf(chars, at, len, term.Text) >= 0) res |= PathMemo.Inside;
            string before = term.Before;
            if (before.Length <= len && IndexOf(chars, at + len - before.Length, before.Length, before) == 0) res |= PathMemo.Ends;
            return known[folderSlot] = res;
        }

        static byte OfFolder(Term term, string path)
        {
            if (path.Length == 0) return PathMemo.Known;
            string full = (path[path.Length - 1] == '\\' ? path : path + "\\").ToUpperInvariant();
            byte known = PathMemo.Known;
            // (a pattern after the last backslash is for the name alone: nothing below is found by the folder's path)
            if (!term.AfterIsPattern && full.IndexOf(term.Text, StringComparison.Ordinal) >= 0) known |= PathMemo.Inside;
            if (term.Before != null && full.EndsWith(term.Before, StringComparison.Ordinal)) known |= PathMemo.Ends;
            return known;
        }

        /// <summary>Where the parts beyond the plain words are found in a name, for the list to mark: the words and
        /// patterns that hold and are not turned round by a !.</summary>
        static void ExtraMarks(Term[][] extra, char[] s, int[] mark)
        {
            foreach (var group in extra)
                foreach (var term in group)
                {
                    if (term.Not || term.Text == null || term.Kind == TermKind.Path) continue;
                    if (term.Kind == TermKind.Pattern) GlobMarks(s, term.Text, mark);
                    else WordMarks(s, term.Text, mark);
                }
        }
    }
}
