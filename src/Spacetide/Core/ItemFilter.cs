using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Spacetide.Core
{
    /// <summary>
    /// What Explore leaves out of its view of a scan: folders by name or path, files by name, size or age, and hidden or
    /// system items.  The scan itself keeps everything, so a change shows at once, without scanning again, and every
    /// other page still sees every file.  Patterns are separated by semicolons or new lines; with wildcards (* and ?)
    /// unless <see cref="Regex"/> is set.
    /// </summary>
    public sealed class ItemFilter
    {
        /// <summary>Folder names (node_modules, .git) or whole paths (C:\Windows\WinSxS): each hides the folder and
        /// everything in it.</summary>
        public string HideFolders = "";
        /// <summary>File names to hide (*.tmp; Thumbs.db).</summary>
        public string HideFiles = "";
        /// <summary>When set, only files with these names are shown.</summary>
        public string OnlyFiles = "";
        public bool Regex;
        /// <summary>Hide files smaller than the size (or larger, when <see cref="SizeLarger"/>); 0 hides nothing.</summary>
        public double SizeValue;
        public int SizeUnit;             // 0 bytes, 1 KB, 2 MB, 3 GB
        public bool SizeLarger;
        /// <summary>Hide files last changed more than this many days ago (or less, when <see cref="AgeNewer"/>); 0 hides nothing.</summary>
        public int AgeDays;
        public bool AgeNewer;
        public bool HideHidden, HideSystem;
        /// <summary>Explore shows everything again for now; the rules are kept for later.</summary>
        public bool Paused;

        public static readonly string[] SizeUnits = { "bytes", "KB", "MB", "GB" };

        public long SizeBytes => SizeValue <= 0 ? 0 : (long)Math.Min(long.MaxValue / 2, SizeValue * Math.Pow(Format.DecimalUnits ? 1000 : 1024, SizeUnit));

        /// <summary>How many rules are set (whether or not they are paused).</summary>
        public int RuleCount =>
            (Has(HideFolders) ? 1 : 0) + (Has(HideFiles) ? 1 : 0) + (Has(OnlyFiles) ? 1 : 0) + (SizeBytes > 0 ? 1 : 0) +
            (AgeDays > 0 ? 1 : 0) + (HideHidden ? 1 : 0) + (HideSystem ? 1 : 0);

        public bool Active => !Paused && RuleCount > 0;

        static bool Has(string text) => !string.IsNullOrWhiteSpace(text);

        /// <summary>Everything that decides what is hidden, as one string: the view is made again when it changes.</summary>
        public string Key => string.Join("\u0001", HideFolders, HideFiles, OnlyFiles, Regex, SizeBytes, SizeLarger, AgeDays, AgeNewer,
            HideHidden, HideSystem, Paused);

        public void Clear()
        {
            HideFolders = HideFiles = OnlyFiles = "";
            Regex = SizeLarger = AgeNewer = HideHidden = HideSystem = Paused = false;
            SizeValue = 0;
            SizeUnit = 2;
            AgeDays = 0;
        }

        public ItemFilter() => SizeUnit = 2;

        public static IEnumerable<string> Split(string text) =>
            (text ?? "").Split(new[] { ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).Where(p => p.Length > 0);

        /// <summary>Why a rule cannot be used (a regular expression that does not parse), or null.</summary>
        public string Problem()
        {
            if (!Regex) return null;
            foreach (var (text, what) in new[] { (HideFolders, "Hidden folders"), (HideFiles, "Hidden files"), (OnlyFiles, "Only files named") })
                foreach (string pattern in Split(text))
                    if (Patterns.Make(pattern, false, Patterns.MatchMilliseconds, out string problem) == null) return what + ": " + problem;
            return null;
        }

        /// <summary>What a view leaves out of a scan, with the entries it hides itself (their contents go with them).</summary>
        public sealed class Result
        {
            public bool[] Hide;
            public int Files;
            public long Bytes;
            public string Problem;
        }

        /// <summary>
        /// Decides for every entry of the scan whether it is hidden by a rule of its own (a folder's contents go with it
        /// later, in <see cref="FileTree.WithHidden"/>).  Every core takes a stretch of the entries; names are compared
        /// where they lie in the scan's own name store, without making a string of each.
        /// </summary>
        public Result Evaluate(FileTree t)
        {
            var result = new Result { Problem = Problem() };
            int n = t.Count;
            var hide = result.Hide = new bool[n];
            if (result.Problem != null) return result;
            var folderNames = new List<string>();
            var folderPaths = new List<string>();
            foreach (string entry in Split(HideFolders))
            {
                if (!Regex && (entry.IndexOf('\\') >= 0 || entry.IndexOf(':') >= 0))
                {
                    string path = entry.Length > 3 ? entry.TrimEnd('\\') : entry;
                    if (path.IndexOf('*') < 0 && path.IndexOf('?') < 0)
                    {
                        int node = t.FindByPath(path);
                        if (node >= 0 && node != t.Root && t.IsDir(node)) hide[node] = true;
                    }
                    else folderPaths.Add(path);
                }
                else folderNames.Add(entry);
            }
            long sizeLimit = SizeBytes;
            long ageLimit = AgeDays > 0 ? DateTime.UtcNow.AddDays(-AgeDays).ToFileTimeUtc() : 0;
            var flagsHidden = (HideHidden ? NodeFlags.Hidden : 0) | (HideSystem ? NodeFlags.System : 0);
            bool fileRules = Has(HideFiles) || Has(OnlyFiles) || sizeLimit > 0 || ageLimit != 0 || flagsHidden != 0;
            bool folderRules = folderNames.Count > 0 || folderPaths.Count > 0 || flagsHidden != 0;
            if (!fileRules && !folderRules) return result;
            // Folders that hold the parts of a set are what was asked for: none of them is hidden.
            int root = t.Root;
            // stretches small enough for every core to have a few
            int stretch = Math.Max(4096, n / (Environment.ProcessorCount * 4) + 1);
            Parallel.ForEach(Partitioner.Create(0, n, stretch), range =>
            {
                // A pattern object for each stretch: one shared by every core makes them wait for each other.
                var hideFiles = Matcher.For(HideFiles, Regex);
                var onlyFiles = Matcher.For(OnlyFiles, Regex);
                var folders = Matcher.For(string.Join(";", folderNames), Regex);
                var paths = folderPaths.Count == 0 ? null : Matcher.For(string.Join(";", folderPaths), false);
                var flags = t.Flags;
                for (int i = range.Item1; i < range.Item2; i++)
                {
                    var f = flags[i];
                    if ((f & NodeFlags.Exists) == 0 || i == root || (f & NodeFlags.Virtual) != 0) continue;
                    if ((f & NodeFlags.Directory) != 0)
                    {
                        if (!folderRules || (t.IsSet && t.Parent[i] == root)) continue;
                        if ((f & flagsHidden) != 0 ||
                            (folders != null && (Regex ? folders.Matches(t.GetPath(i)) : folders.Matches(t, i))) ||
                            (paths != null && paths.Matches(t.GetPath(i))))
                            hide[i] = true;
                        continue;
                    }
                    if (!fileRules) continue;
                    if ((f & flagsHidden) != 0) { hide[i] = true; continue; }
                    if (sizeLimit > 0)
                    {
                        long bytes = t.MetricOf(i);
                        if (SizeLarger ? bytes > sizeLimit : bytes < sizeLimit) { hide[i] = true; continue; }
                    }
                    if (ageLimit != 0 && (AgeNewer ? t.Modified[i] > ageLimit : t.Modified[i] < ageLimit)) { hide[i] = true; continue; }
                    if (hideFiles != null && hideFiles.Matches(t, i)) { hide[i] = true; continue; }
                    if (onlyFiles != null && !onlyFiles.Matches(t, i)) hide[i] = true;
                }
            });
            return result;
        }

        /// <summary>
        /// Names against a list of patterns, capitals or not.  Wildcard patterns are compared where the name lies in the
        /// scan's name store; regular expressions need the name as a string.
        /// </summary>
        internal sealed class Matcher
        {
            // How a wildcard pattern is compared: most are a name, an extension (*.tmp), a start (IMG*) or a part
            // (*cache*), each a plain comparison of its letters; the others go through Glob.
            const byte General = 0, Exact = 1, Ending = 2, Starting = 3, Within = 4;
            readonly char[][] _globs;    // in capitals
            readonly char[][] _letters;  // what a plain comparison compares, in capitals
            readonly byte[] _kinds;
            readonly Regex[] _regexes;

            Matcher(char[][] globs, Regex[] regexes)
            {
                _regexes = regexes;
                if (globs == null) return;
                _globs = globs;
                _letters = new char[globs.Length][];
                _kinds = new byte[globs.Length];
                for (int i = 0; i < globs.Length; i++)
                {
                    var g = globs[i];
                    int stars = 0, marks = 0;
                    foreach (char c in g) { if (c == '*') stars++; else if (c == '?') marks++; }
                    int n = g.Length;
                    if (marks == 0 && stars == 0) { _kinds[i] = Exact; _letters[i] = g; }
                    else if (marks == 0 && stars == 1 && g[0] == '*') { _kinds[i] = Ending; _letters[i] = Slice(g, 1, n - 1); }
                    else if (marks == 0 && stars == 1 && g[n - 1] == '*') { _kinds[i] = Starting; _letters[i] = Slice(g, 0, n - 1); }
                    else if (marks == 0 && stars == 2 && n > 2 && g[0] == '*' && g[n - 1] == '*') { _kinds[i] = Within; _letters[i] = Slice(g, 1, n - 2); }
                }
            }

            static char[] Slice(char[] g, int from, int count)
            {
                var part = new char[count];
                Array.Copy(g, from, part, 0, count);
                return part;
            }

            /// <summary>Null when there is nothing to match.</summary>
            public static Matcher For(string text, bool regex)
            {
                var parts = Split(text).ToArray();
                if (parts.Length == 0) return null;
                if (regex)
                    return new Matcher(null, parts.Select(p => Patterns.Make(p, false, Patterns.MatchMilliseconds, out _)).Where(r => r != null).ToArray());
                return new Matcher(parts.Select(p => p.ToUpperInvariant().ToCharArray()).ToArray(), null);
            }

            /// <summary>An entry of a scan by its name.</summary>
            public bool Matches(FileTree t, int id)
            {
                int start = t.NameStart[id], length = t.NameLen[id];
                return start >= 0 ? Matches(new ByteLetters(t.Names), start, length) : Matches(new CharLetters(t.WideNames), ~start, length);
            }

            public bool Matches(char[] names, int start, int length) => Matches(new ManagedCharLetters(names), start, length);

            bool Matches<T>(T names, int start, int length) where T : struct, ILetters
            {
                if (_regexes != null) return Matches(names.Text(start, length));
                for (int i = 0; i < _globs.Length; i++)
                {
                    var letters = _letters[i];
                    switch (_kinds[i])
                    {
                        case Exact:
                            if (length == letters.Length && Same(letters, names, start)) return true;
                            break;
                        case Ending:
                            if (length >= letters.Length && Same(letters, names, start + length - letters.Length)) return true;
                            break;
                        case Starting:
                            if (length >= letters.Length && Same(letters, names, start)) return true;
                            break;
                        case Within:
                            for (int at = start, last = start + length - letters.Length; at <= last; at++)
                                if (Same(letters, names, at)) return true;
                            break;
                        default:
                            if (Glob(_globs[i], names, start, length)) return true;
                            break;
                    }
                }
                return false;
            }

            /// <summary>The letters (in capitals) at that place of the text, capitals or not.</summary>
            static bool Same<T>(char[] letters, T text, int at) where T : struct, ILetters
            {
                for (int k = 0; k < letters.Length; k++)
                {
                    char c = text[at + k], l = letters[k];
                    if (c != l && char.ToUpperInvariant(c) != l) return false;
                }
                return true;
            }

            public bool Matches(string text)
            {
                if (_regexes != null)
                {
                    foreach (var regex in _regexes)
                    {
                        try { if (regex.IsMatch(text)) return true; }
                        catch (RegexMatchTimeoutException) { }
                    }
                    return false;
                }
                return Matches(text.ToCharArray(), 0, text.Length);
            }

            /// <summary>The whole name against a pattern of * (any run of characters) and ? (any one character).</summary>
            internal static bool Glob(char[] pattern, char[] text, int start, int length) => Glob(pattern, new ManagedCharLetters(text), start, length);

            internal static bool Glob<T>(char[] pattern, T text, int start, int length) where T : struct, ILetters
            {
                int p = 0, s = 0, star = -1, mark = 0;
                while (s < length)
                {
                    if (p < pattern.Length)
                    {
                        char q = pattern[p];
                        if (q == '*')
                        {
                            star = p++;
                            mark = s;
                            continue;
                        }
                        char c = text[start + s];
                        if (q == '?' || q == c || q == char.ToUpperInvariant(c))
                        {
                            p++;
                            s++;
                            continue;
                        }
                    }
                    if (star < 0) return false;
                    p = star + 1;
                    s = ++mark;
                }
                while (p < pattern.Length && pattern[p] == '*') p++;
                return p == pattern.Length;
            }
        }

        // ---- settings.ini: only what is set

        internal void Write(Action<string, object> w)
        {
            if (Has(HideFolders)) w("ExploreHideFolders", Escape(HideFolders));
            if (Has(HideFiles)) w("ExploreHideFiles", Escape(HideFiles));
            if (Has(OnlyFiles)) w("ExploreOnlyFiles", Escape(OnlyFiles));
            if (Regex) w("ExploreFilterRegex", true);
            if (SizeValue > 0)
            {
                w("ExploreHideSize", SizeValue.ToString("0.###", CultureInfo.InvariantCulture));
                w("ExploreHideSizeUnit", SizeUnit);
                w("ExploreHideSizeLarger", SizeLarger);
            }
            if (AgeDays > 0)
            {
                w("ExploreHideAgeDays", AgeDays);
                w("ExploreHideAgeNewer", AgeNewer);
            }
            if (HideHidden) w("ExploreHideHidden", true);
            if (HideSystem) w("ExploreHideSystem", true);
            if (Paused) w("ExploreFilterPaused", true);
        }

        internal void Read(Func<string, string> get)
        {
            Clear();
            HideFolders = Unescape(get("ExploreHideFolders"));
            HideFiles = Unescape(get("ExploreHideFiles"));
            OnlyFiles = Unescape(get("ExploreOnlyFiles"));
            Regex = Flag(get("ExploreFilterRegex"));
            if (double.TryParse(get("ExploreHideSize"), NumberStyles.Float, CultureInfo.InvariantCulture, out double size) && size > 0 && size < 1e15)
                SizeValue = size;
            if (int.TryParse(get("ExploreHideSizeUnit"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int unit) && unit >= 0 && unit < SizeUnits.Length)
                SizeUnit = unit;
            SizeLarger = Flag(get("ExploreHideSizeLarger"));
            if (int.TryParse(get("ExploreHideAgeDays"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int days) && days > 0 && days <= 36500)
                AgeDays = days;
            AgeNewer = Flag(get("ExploreHideAgeNewer"));
            HideHidden = Flag(get("ExploreHideHidden"));
            HideSystem = Flag(get("ExploreHideSystem"));
            Paused = Flag(get("ExploreFilterPaused"));
        }

        static bool Flag(string text) => bool.TryParse(text, out bool b) && b;

        // One line per setting in settings.ini: lines typed in a box are kept as semicolons.
        static string Escape(string text) => string.Join("; ", Split(text));
        static string Unescape(string text) => text ?? "";
    }
}
