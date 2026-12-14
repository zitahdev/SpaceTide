using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Spacetide.Core;
using Spacetide.UI.Views;

namespace Spacetide.Cli
{
    /// <summary>
    /// --bench-search: Search on a made-up scan held in memory - words, patterns with * and ?, and regular
    /// expressions, on all cores.  Each regular expression is timed once more the way that looks right and is
    /// many times as slow: one pattern object shared by all threads (see <see cref="NameSearch.Find"/>).
    /// </summary>
    static class SearchBench
    {
        public static bool Run(StringBuilder sb, int names)
        {
            var clock = Stopwatch.StartNew();
            var t = Make(Math.Max(1000, names));
            sb.AppendLine($"Searching {t.Count - 1:N0} made-up names ({t.Dirs[t.Root]:N0} folders, {t.Files[t.Root]:N0} files; made in {clock.ElapsedMilliseconds:N0} ms). The best of 5 each time.");
            bool ok = true;

            sb.AppendLine();
            sb.AppendLine("Words, and patterns with * and ?:");
            int mp4 = 0;
            foreach (string text in new[] { "setup", "report final", "*.mp4", "IMG_20??05*", "e", "zzzz" })
            {
                var q = new NameSearch.Query(text);
                double ms = Best(5, () => { NameSearch.Find(t, q, NameSearch.Kind.All, 1000, out int n); return n; }, out int found);
                if (text == "*.mp4") mp4 = found;
                sb.AppendLine($"  {text,-34}{ms,8:N1} ms   {found,10:N0} found");
            }
            foreach (var (what, text, order) in new[] { ("e, the newest first", "e", NameSearch.Order.Changed), ("e, in the order of the names", "e", NameSearch.Order.Name),
                                                        ("report, in the order of the names", "report", NameSearch.Order.Name),
                                                        ("e, in the order of the folders", "e", NameSearch.Order.Folder),
                                                        ("report, in the order of the folders", "report", NameSearch.Order.Folder) })
            {
                var q = new NameSearch.Query(text);
                bool descending = order == NameSearch.Order.Changed;
                double ms = Best(5, () => { NameSearch.Find(t, q, NameSearch.Kind.All, 1000, out int n, default(CancellationToken), order, descending); return n; }, out int found);
                sb.AppendLine($"  {what,-34}{ms,8:N1} ms   {found,10:N0} found");
            }

            // First query in a chosen folder, including the cost of gathering its scope.
            int small = t.Files.FindIndex(n => n >= 800 && n <= 1200);
            if (small >= 0)
            {
                var q = new NameSearch.Query("e");
                double ms = Best(5, () =>
                {
                    var scope = NameSearch.FolderScope.Below(t, small);
                    NameSearch.FindIn(t, scope, q, NameSearch.Kind.Files, 1000, out int n);
                    return n;
                }, out int found);
                sb.AppendLine($"  First search in {t.Files[small]:N0} files: {ms:N3} ms, {found:N0} found.");
            }
            ok &= TimePathLookup(sb);
            ok &= TimeScopes(t, sb);

            // what a search can ask beyond words (NameSearch.Filters.cs); each is a new query, as each letter typed is
            sb.AppendLine();
            sb.AppendLine("Sizes, dates, kinds, folders, not, either:");
            string below = t.GetName(t.ChildList[t.ChildStart[t.Root]]);
            foreach (string text in new[] { "size:>3mb", "setup size:>2mb", "date:7days", "video:", "ext:mp4;heic", "setup !*.dll", "setup|report", "report date:thisyear !draft",
                                            "path:holiday", "\"" + below + "\\\"", "\"" + below + "\\*.mp4\"", "e !path:holiday" })
            {
                double ms = Best(5, () => { NameSearch.Find(t, new NameSearch.Query(text), NameSearch.Kind.All, 1000, out int n); return n; }, out int found);
                sb.AppendLine($"  {text,-34}{ms,8:N1} ms   {found,10:N0} found");
            }

            sb.AppendLine();
            clock.Restart();
            string all = NameSearch.TextOf(t).Text;
            sb.AppendLine($"Regular expressions (the names as one string, made once: {clock.Elapsed.TotalMilliseconds:N0} ms, {all.Length:N0} characters):");
            sb.AppendLine($"  {"",-34}{"first query",14}{"repeat",14}{"one shared by all",22}");
            foreach (string pattern in new[] { @"\.mp4$", @"^img_\d+_\d+\.(jpe?g|heic)$", @"^[a-z]+_\d+\.(dll|exe)$", @"\d{4}-\d{2}", @"(.)\1\1" })
            {
                var q = new NameSearch.Query(pattern, regex: true);
                int Search() { NameSearch.Find(t, q, NameSearch.Kind.All, 1000, out int n); return n; }
                double first = Best(1, Search, out int firstFound);
                double ms = Best(5, Search, out int found);
                // (compiled, as a pattern for a whole drive first was: shared, that is slower still than not compiled)
                var one = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
                double shared = Best(2, () => Shared(t, all, one), out int sharedFound);
                bool same = firstFound == found && found == sharedFound && (pattern != @"\.mp4$" || found == mp4);
                ok &= same;
                sb.AppendLine($"  {pattern,-34}{first,11:N1} ms{ms,11:N1} ms{shared,19:N1} ms   {found,10:N0} found" + (same ? "" : "   WRONG: not the same number found each way"));
            }

            // the Largest files page goes through the same names at each change of the folder or a filter
            sb.AppendLine();
            sb.AppendLine($"The Largest files list (the {LargestFilesView.MaxRows:N0} largest that pass the filters):");
            int folder = t.ChildList[t.ChildStart[t.Root]];
            long month = DateTime.UtcNow.AddDays(-30).ToFileTimeUtc();
            int video = LargestFilesView.KindBit(FileCategory.Video), images = LargestFilesView.KindBit(FileCategory.Images);
            var anyDate = (0L, long.MaxValue);
            foreach (var (what, scope, kinds, dates, text) in new[]
            {
                ("the whole scan", t.Root, 0, anyDate, ""),
                ("the whole scan, videos", t.Root, video, anyDate, ""),
                ("the whole scan, the last month", t.Root, 0, (0L, month), ""),
                ("the whole scan, \"report\"", t.Root, 0, anyDate, "report"),
                ("the whole scan, /\\d{4}-\\d{2}/", t.Root, 0, anyDate, @"/\d{4}-\d{2}/"),
                ("its largest folder", folder, 0, anyDate, ""),
                ("recent videos and images", t.Root, video | images, (month, DateTime.UtcNow.ToFileTimeUtc()), ""),
            })
            {
                var q = new NameSearch.Query(text);
                double ms = Best(5, () => { LargestFilesView.Collect(t, scope, kinds, dates, q, CancellationToken.None, out _, out int n); return n; }, out int found);
                sb.AppendLine($"  {what,-34}{ms,8:N1} ms   {found,10:N0} found");
            }
            sb.AppendLine();
            sb.AppendLine(ok ? "RESULT: PASS - each regular expression found the same names either way, and \\.mp4$ the same as *.mp4"
                             : "RESULT: FAIL - the ways of searching do not agree");
            return ok;
        }

        static double Best(int rounds, Func<int> search, out int found)
        {
            double best = double.MaxValue;
            found = 0;
            for (int i = 0; i < rounds; i++)
            {
                var sw = Stopwatch.StartNew();
                found = search();
                best = Math.Min(best, sw.Elapsed.TotalMilliseconds);
            }
            return best;
        }

        // Include building the folder selection. The same roots also exercise the file picker's multi-folder path.
        static bool TimeScopes(FileTree t, StringBuilder sb)
        {
            int start = t.ChildStart[t.Root], count = t.ChildCount[t.Root];
            var q = new NameSearch.Query("e");
            int all = 0;
            foreach (int take in new[] { 1, count })
            {
                var roots = new int[take];
                for (int i = 0; i < take; i++) roots[i] = t.ChildList[start + i];
                long storage = 0;
                double ms = Best(5, () =>
                {
                    var scope = NameSearch.FolderScope.Below(t, roots);
                    storage = (scope.Nodes?.LongLength ?? 0) * sizeof(int) + (scope.Mask?.LongLength ?? 0) +
                              (scope.Bits?.LongLength ?? 0) * sizeof(uint);
                    NameSearch.FindIn(t, scope, q, NameSearch.Kind.Files, 1000, out int n);
                    return n;
                }, out all);
                sb.AppendLine($"  First search below {take:N0} top-level folder{(take == 1 ? "" : "s")}: {ms:N2} ms, {all:N0} found, {storage:N0} bytes of selection arrays.");
            }
            NameSearch.Find(t, q, NameSearch.Kind.Files, 1000, out int whole);
            return all == whole;
        }

        static bool TimePathLookup(StringBuilder sb)
        {
            const int entries = 50_000, queries = 500;
            var b = new TreeBuilder(entries + 1, entries * 16, false);
            int root = b.AddNode(-1, @"X:\", NodeFlags.Directory);
            for (int i = 0; i < entries; i++) b.AddNode(root, "Report " + i + ".txt", NodeFlags.None);
            var tree = FileTree.Build(b, root, @"X:\");
            var rnd = new Random(19);
            var paths = new string[queries];
            var ids = new int[queries];
            for (int i = 0; i < queries; i++)
            {
                ids[i] = 1 + rnd.Next(entries);
                paths[i] = tree.GetPath(ids[i]).ToUpperInvariant();
            }
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < queries; i++)
                if (tree.FindByPath(paths[i]) != ids[i])
                {
                    sb.AppendLine($"  WRONG: lookup {i + 1} did not resolve to the expected node.");
                    return false;
                }
            sb.AppendLine($"  Resolve {queries} paths in a folder of {entries:N0}, including the first lookup: {clock.Elapsed.TotalMilliseconds:N2} ms.");
            return true;
        }

        /// <summary>Every name against one pattern object used by all threads at once.</summary>
        static int Shared(FileTree t, string all, Regex one)
        {
            int total = 0;
            Parallel.ForEach(Partitioner.Create(0, t.Count, 1 << 15), range =>
            {
                int mine = 0;
                for (int n = range.Item1; n < range.Item2; n++)
                    if (n != t.Root && one.Match(all, t.NameStart[n], t.NameLen[n]).Success) mine++;
                Interlocked.Add(ref total, mine);
            });
            return total;
        }

        /// <summary>A scan of made-up names: a hundred files a folder - photos and films, programs, documents, source
        /// code.  The same every time.</summary>
        static unsafe FileTree Make(int names)
        {
            string[] words = { "setup", "report", "holiday", "budget", "invoice", "driver", "network", "audio", "video", "system", "update", "install", "library", "helper",
                               "render", "engine", "client", "server", "config", "module", "kernel", "shell", "theme", "store", "cache", "index", "notes", "draft", "final",
                               "photo", "music", "track", "album", "movie", "backup", "archive", "project", "design", "summary", "letter" };
            var rnd = new Random(20240715);
            int folders = Math.Max(1, names / 100), count = 1 + names;
            var name = new string[count];
            const string root = @"X:\";
            name[0] = root;
            long chars = root.Length;
            for (int i = 1; i < count; i++)
            {
                int r = rnd.Next();
                string w = words[r % words.Length], v = words[(r >> 8) % words.Length];
                string made;
                if (i <= folders) made = char.ToUpperInvariant(w[0]) + w.Substring(1) + " " + i;
                else
                    switch ((i - folders) % folders % 4)   // by the folder it goes into
                    {
                        case 0:
                            made = r % 11 == 0 ? $"VID_{2015 + r % 10}{1 + r % 12:00}{1 + r % 28:00}_{r % 1000000:000000}.mp4"
                                               : $"IMG_{2015 + r % 10}{1 + r % 12:00}{1 + r % 28:00}_{r % 1000000:000000}.{(r % 9 == 0 ? "heic" : r % 7 == 0 ? "JPG" : "jpg")}";
                            break;
                        case 1:
                            made = w + (r % 3 == 0 ? "_" + r % 128 : r % 5 == 0 ? v : "") + (r % 4 == 0 ? ".exe" : r % 13 == 0 ? ".sys" : ".dll");
                            break;
                        case 2:
                            made = $"{char.ToUpperInvariant(w[0])}{w.Substring(1)} {v} {2019 + r % 7}-{1 + r % 12:00} v{r % 9}.{(r % 3 == 0 ? "xlsx" : r % 5 == 0 ? "pdf" : "docx")}";
                            break;
                        default:
                            made = r % 6 == 0 ? $"component_{r % 5000}.designer.cs" : w + char.ToUpperInvariant(v[0]) + v.Substring(1) + (r % 5 == 0 ? ".html" : ".cs");
                            break;
                    }
                name[i] = made;
                chars += made.Length;
            }
            // as the scanners fill a tree: room for everything first, then the arrays written directly
            var b = new TreeBuilder(count, (int)chars, trackFileIds: false);
            int first = b.ReserveNodes(count), at = b.ReserveNames((int)chars);
            b.BeginWrite();
            try
            {
                byte* namesPtr = b.Names.Ptr;
                for (int i = 0; i < count; i++)
                {
                    int id = first + i;
                    Letters.CopyNarrow(name[i], 0, namesPtr + at, name[i].Length);   // English words: one byte a letter
                    b.NameStart[id] = at;
                    b.NameLen[id] = (ushort)name[i].Length;
                    at += name[i].Length;
                    bool folder = i <= folders;
                    // a folder in the top one or in an earlier folder; a file in the folder its place gives it
                    b.Parent[id] = i == 0 ? -1 : folder ? first + (i <= 50 ? 0 : 1 + rnd.Next(i - 1)) : first + 1 + (i - folders) % folders;
                    b.Flags[id] = folder ? NodeFlags.Exists | NodeFlags.Directory : NodeFlags.Exists;
                    b.Size[id] = b.Alloc[id] = folder ? 0 : 4096L * (1 + i % 977);
                    b.Modified[id] = DateTime.UtcNow.AddMinutes(-(i % 500000)).ToFileTimeUtc();
                }
            }
            finally { b.EndWrite(); }
            return FileTree.Build(b, first, root, SizeMetric.OnDisk, 30);
        }
    }
}
