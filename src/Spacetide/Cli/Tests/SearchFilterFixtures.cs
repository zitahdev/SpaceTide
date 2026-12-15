using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Spacetide.Core;
using Spacetide.UI.Views;

namespace Spacetide.Cli
{
    /// <summary>
    /// What Search finds when it is asked more than words - a size, a date, a kind, a folder, not this, either of these
    /// (<c>NameSearch.Filters.cs</c>): each against the same question asked of every entry of the made-up drive one at
    /// a time, in the plainest way there is.
    /// </summary>
    static class SearchFilterFixtures
    {
        /// <summary>--find and --export on a folder of a few files made here: what is listed, and what the files hold.</summary>
        static void CommandLine(string dir, Action<bool, string> check)
        {
            string inner = System.IO.Path.Combine(dir, "Trip", "Day 1");
            System.IO.Directory.CreateDirectory(inner);
            void Make(string path, int bytes) => System.IO.File.WriteAllBytes(path, new byte[bytes]);
            Make(System.IO.Path.Combine(dir, "notes.txt"), 10);
            Make(System.IO.Path.Combine(dir, "Trip", "plan, final.txt"), 3000);
            Make(System.IO.Path.Combine(inner, "IMG_0001.jpg"), 200000);
            Make(System.IO.Path.Combine(inner, "IMG_0002.jpg"), 300000);
            Make(System.IO.Path.Combine(inner, "clip.mp4"), 500000);
            System.IO.File.SetLastWriteTime(System.IO.Path.Combine(inner, "clip.mp4"), new DateTime(2018, 3, 5));
            bool Listed(string folder, string query, params string[] names) =>
                FindFilesDialog.ListedNames(folder, query).SequenceEqual(names);
            check(Listed(dir, "folder:", "Trip") && Listed(dir, "file:", "notes.txt") && Listed(dir, "size:empty") &&
                Listed(inner, "date:2018", "clip.mp4") && Listed(inner, @"path:Trip\DayX") &&
                Listed(inner, "size:>250kb /^IMG/", "IMG_0002.jpg"),
                "the Add picker checks kind, size, modified date and path before a scan, including size with a pattern");
            check(Listed(dir, "/^Trip$/", "Trip") && Listed(dir, "size:>=0 /^Trip$/") && Listed(dir, "size:>=0 /^notes/", "notes.txt"),
                "a folder of unknown size matches its name alone, but cannot satisfy a size test");
            string[] Lines(string file) => System.IO.File.ReadAllLines(file);

            var said = new StringBuilder();
            bool found = FindFiles.Find(said, "*.jpg|*.mp4 size:>250kb", dir, 0, null, NameSearch.Kind.All, Spacetide.Core.Scanning.ScanMethod.Enumerate);
            string table = said.ToString();
            check(found && table.Contains("IMG_0002.jpg") && table.Contains("clip.mp4") && !table.Contains("IMG_0001.jpg") && !table.Contains("notes.txt") && table.Contains("2 found") &&
                  table.IndexOf("clip.mp4", StringComparison.Ordinal) < table.IndexOf("IMG_0002.jpg", StringComparison.Ordinal),
                "--find lists what Search would find below a folder, the largest of equal matches first (*.jpg|*.mp4 size:>250kb: the two over 250 KB)");
            string csv = System.IO.Path.Combine(dir, "found.csv");
            said.Clear();
            bool written = FindFiles.Find(said, "trip\\ file:", dir, 0, csv, NameSearch.Kind.All, Spacetide.Core.Scanning.ScanMethod.Enumerate);
            var rows = written ? Lines(csv) : new string[0];
            check(written && rows.Length == 5 && rows[0].StartsWith("Path,Size (bytes)") && rows.Any(r => r.StartsWith("\"" + System.IO.Path.Combine(dir, "Trip", "plan, final.txt") + "\",3000,")) &&
                  rows.Count(r => r.Contains(".jpg,")) == 2 && said.ToString().Contains("4 found"),
                "--find --csv writes every match to a file, a name with a comma in quotes (the four files below Trip)");
            said.Clear();
            check(!FindFiles.Find(said, "size:huge", dir, 0, null, NameSearch.Kind.All, Spacetide.Core.Scanning.ScanMethod.Enumerate) && said.ToString().Contains("size:>1gb") &&
                  !FindFiles.Find(said, "", dir, 0, null, NameSearch.Kind.All, Spacetide.Core.Scanning.ScanMethod.Enumerate) && said.ToString().Contains("--find needs"),
                "--find says what a filter needs, and what to write when nothing is asked");
            string folders = System.IO.Path.Combine(dir, "folders.csv"), files = System.IO.Path.Combine(dir, "files.csv");
            said.Clear();
            bool exported = FindFiles.Export(said, folders, dir, false, Spacetide.Core.Scanning.ScanMethod.Enumerate) && FindFiles.Export(said, files, dir, true, Spacetide.Core.Scanning.ScanMethod.Enumerate);
            var folderRows = exported ? Lines(folders) : new string[0];
            var fileRows = exported ? Lines(files) : new string[0];
            // (the two files written just before are in the folder too by the time it is listed again)
            check(exported && folderRows.Length == 4 && folderRows[1].StartsWith(dir + ",") && folderRows.Any(r => r.StartsWith(inner + ",1000000,")) &&
                  fileRows.Length >= 6 && fileRows.Count(r => r.Contains("\\Trip\\")) == 4 && !FindFiles.Export(said, null, dir, false, Spacetide.Core.Scanning.ScanMethod.Enumerate) &&
                  !FindFiles.Export(said, dir, null, false, Spacetide.Core.Scanning.ScanMethod.Enumerate) && !FindFiles.Export(said, @"C:\", null, false, Spacetide.Core.Scanning.ScanMethod.Enumerate),
                $"--export writes every folder with its sizes, or with --files every file ({folderRows.Length - 1} folders, {fileRows.Length - 1} files); a folder given as the file is refused");
        }

        public static void Run(StringBuilder sb, string dir, Action<bool, string> check)
        {
            var sizes = new UI.Controls.SizePicker();
            var duplicates = new UI.Controls.SizePicker(minimumOnly: true);
            sizes.SetPresetForTest(UI.Controls.SizePicker.Megabyte);
            check(sizes.TryRange(out long min, out long max) && duplicates.TryRange(out long threshold, out _) &&
                min == threshold && min == 1048576 && max == long.MaxValue,
                "size picker: Delete's 1 MB preset and Duplicate files share the same threshold");
            sizes.SetCustomForTest(UI.Controls.SizePicker.Comparison.Between, "170", "172");
            check(sizes.TryRange(out min, out max) && min == 170 && max == 172, "size picker: custom ranges include both bounds");
            sizes.SetCustomForTest(UI.Controls.SizePicker.Comparison.Exactly, "171");
            check(sizes.TryRange(out min, out max) && min == 171 && max == 171, "size picker: Exactly matches one byte count");
            sizes.SetCustomForTest(UI.Controls.SizePicker.Comparison.Between, "172", "170");
            check(!sizes.TryRange(out _, out _), "size picker: a reversed range is rejected");
            check(UI.Controls.SizePicker.TryBounds(UI.Controls.SizePicker.Comparison.AtLeast, "1,5", 1024, "", 1, out min, out _) &&
                min == 1536, "size picker: a decimal amount is converted using the selected unit");
            CommandLine(dir, check);
            ScopedSearchAndLookup(check);
            var paths = new[] { @"X:\one file.txt", null, @"x:\two.txt", @"Y:\nested\more\", @"Y:\", @"\\host\share\" };
            string Lines(params string[] items) => string.Join(Environment.NewLine, items);
            check(PathCopy.Format(paths, PathCopy.Form.Full) == Lines(paths[0], paths[2], paths[3], paths[4], paths[5]) &&
                  PathCopy.Format(paths.Take(3), PathCopy.Form.Quoted) == Lines("\"X:\\one file.txt\"", "\"x:\\two.txt\"") &&
                  PathCopy.Format(paths, PathCopy.Form.Name) == Lines("one file.txt", "two.txt", "more", paths[4], paths[5]) &&
                  PathCopy.Format(paths, PathCopy.Form.Parent) == Lines(@"X:\", @"Y:\nested", paths[4], paths[5]),
                  "copy paths preserves order and drive and share roots, quotes each selection and deduplicates parents");
            RefinedRootSearch(check);
            RepeatedCaptureSpans(check);
            RegexEdits(check);
            FastRegexSpans(check);
            UnicodeRegexScopes(check);
            LimitedFolderOrder(check);
            BroadSearch(check);
            CombinedPaths(check);
            sb.AppendLine("-- search: sizes, dates, kinds, folders, not, either --");
            var t = DemoTree.Make(DateTime.Now);
            var reach = t.Reachable();
            var metric = t.MetricArray;
            // every entry a search goes through, asked one at a time
            List<int> Plain(Func<int, bool> ok) => Enumerable.Range(0, t.Count)
                .Where(n => reach[n] && n != t.Root && (t.Flags[n] & (NodeFlags.Virtual | NodeFlags.LinkDuplicate)) == 0 && ok(n)).ToList();
            string Name(int n) => t.GetName(n);
            bool Has(string text, string word) => text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;
            // an entry's path the long way: its folder's path, a backslash, its name
            string Whole(int n)
            {
                string folder = t.GetPath(t.Parent[n]);
                return (folder.EndsWith("\\") ? folder : folder + "\\") + Name(n);
            }
            void Same(string query, Func<int, bool> ok, string what, bool some = true)
            {
                var q = new NameSearch.Query(query);
                var found = NameSearch.Find(t, q, NameSearch.Kind.All, int.MaxValue, out int total);
                var plain = Plain(ok);
                check(q.Problem == null && total == plain.Count && (total > 0 || !some) && new HashSet<int>(found).SetEquals(plain),
                    $"{query}  finds {what} ({total:N0} found, {plain.Count:N0} asked one at a time)" + (q.Problem != null ? " - " + q.Problem : ""));
            }

            const long KB = 1L << 10, MB = 1L << 20, GB = 1L << 30;
            Same("size:>1gb", n => metric[n] > GB, "what is larger than 1 GB");
            Same("size:10mb..50mb", n => metric[n] >= 10 * MB && metric[n] <= 50 * MB, "what is 10 to 50 MB");
            Same("size:<=4kb file:", n => metric[n] <= 4 * KB && !t.IsDir(n), "files of 4 KB or less");
            Same("size:1.5gb", n => metric[n] >= 3 * GB / 2, "what is 1.5 GB or more");
            Same("ext:mp4;mkv", n => Name(n).EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || Name(n).EndsWith(".mkv", StringComparison.OrdinalIgnoreCase), "names that end in .mp4 or .mkv");
            Same("video:", n => FileTypes.Of(t, n) == FileCategory.Video, "every video");
            Same("video: !*.mp4", n => FileTypes.Of(t, n) == FileCategory.Video && !Name(n).EndsWith(".mp4", StringComparison.OrdinalIgnoreCase), "videos that are not MP4");
            Same("pic: size:>1mb", n => FileTypes.Of(t, n) == FileCategory.Images && metric[n] > MB, "pictures over 1 MB", some: false);
            Same("steam|ubuntu", n => Has(Name(n), "steam") || Has(Name(n), "ubuntu"), "names with either word");
            Same("steam | ubuntu disk", n => (Has(Name(n), "steam") || Has(Name(n), "ubuntu")) && Has(Name(n), "disk"), "either word, and another", some: false);
            Same("a !e", n => Has(Name(n), "a") && !Has(Name(n), "e"), "names with a and without e");
            Same("folder:a", n => t.IsDir(n) && Has(Name(n), "a"), "folders with a in the name");
            Same("path:steam", n => Has(Whole(n), "steam"), "everything with steam anywhere in its path");
            var dated = new NameSearch.Query("date:7days path:steam");
            var initial = dated.MemoFor(t);
            var later = dated.WithoutPathCache();
            check(later.Extra[0][0].Min == dated.Extra[0][0].Min && later.Extra[0][0].Min > 0 &&
                  !ReferenceEquals(initial, later.MemoFor(t)),
                "later pages retain the original relative date cutoff and use a separate path cache");
            Same("steam\\", n => Has(Whole(n), "steam\\"), "everything below a folder whose name ends in steam");
            Same("!path:steam *.dll", n => !Has(Whole(n), "steam") && Name(n).EndsWith(".dll", StringComparison.OrdinalIgnoreCase), "DLLs that are not below steam", some: false);
            Same("steam\\ size:>100mb", n => Has(Whole(n), "steam\\") && metric[n] > 100 * MB, "what is over 100 MB below steam", some: false);
            // a folder and the start of a name in it, and a pattern for the names in a folder: taken from the drive itself
            int deep = Plain(n => !t.IsDir(n) && t.Parent[n] != t.Root && Name(n).Length > 3 && Name(n).IndexOf('.') > 0).First();
            string folderName = Name(t.Parent[deep]), start = Name(deep).Substring(0, 3), ext = Name(deep).Substring(Name(deep).LastIndexOf('.'));
            string quoted = folderName.IndexOf(' ') >= 0 ? "\"" + folderName + "\\" + start + "\"" : folderName + "\\" + start;
            Same(quoted, n => Has(Whole(n), folderName + "\\" + start), "what is in that folder and starts so, or lies below a folder that does");
            string pattern = (folderName.IndexOf(' ') >= 0 ? "\"" + folderName + "\\*" + ext + "\"" : folderName + "\\*" + ext);
            Same(pattern, n => t.Parent[n] != t.Root && Has(t.GetPath(t.Parent[n]) + "\\", folderName + "\\") && t.GetPath(t.Parent[n]).EndsWith(folderName, StringComparison.OrdinalIgnoreCase) &&
                               Name(n).EndsWith(ext, StringComparison.OrdinalIgnoreCase), "the names in that folder that end so");
            long year = new DateTime(DateTime.Now.Year, 1, 1, 0, 0, 0, DateTimeKind.Local).ToFileTimeUtc();
            Same("date:thisyear", n => t.Modified[n] >= year, "what was changed this year", some: false);
            Same("date:<" + DateTime.Now.Year, n => t.Modified[n] > 0 && t.Modified[n] < year, "what was last changed before this year", some: false);
            long week = DateTime.Now.AddDays(-7).ToFileTimeUtc();
            var recent = NameSearch.Find(t, new NameSearch.Query("date:7days"), NameSearch.Kind.All, int.MaxValue, out int recentTotal);
            // (the clock moved between the two: an entry changed in that moment may be on either side)
            check(recent.All(n => t.Modified[n] >= week) && Math.Abs(recentTotal - Plain(n => t.Modified[n] >= week).Count) <= 1, $"date:7days  finds what was changed in the last seven days ({recentTotal:N0})");

            // the stretches of time, by a clock that stands still
            var now = new DateTime(2026, 3, 18, 15, 30, 0, DateTimeKind.Local);
            long At(int y, int m, int d, int h = 0, int min = 0) => new DateTime(y, m, d, h, min, 0, DateTimeKind.Local).ToFileTimeUtc();
            bool Time(string v, long from, long to) => NameSearch.DateRange(v, now, out long a, out long b) && a == from && b == to;
            check(Time("2024-03-10", At(2024, 3, 10), At(2024, 3, 11) - 1) &&
                  Time("2024-11-03", At(2024, 11, 3), At(2024, 11, 4) - 1),
                "calendar searches run from one local midnight to the next, including days with a daylight saving change");
            check(Time("today", At(2026, 3, 18), At(2026, 3, 19) - 1) && Time("yesterday", At(2026, 3, 17), At(2026, 3, 18) - 1) &&
                  Time("thismonth", At(2026, 3, 1), At(2026, 4, 1) - 1) && Time("lastmonth", At(2026, 2, 1), At(2026, 3, 1) - 1) &&
                  Time("thisyear", At(2026, 1, 1), At(2027, 1, 1) - 1) && Time("lastyear", At(2025, 1, 1), At(2026, 1, 1) - 1),
                "today, yesterday, thismonth, lastmonth, thisyear and lastyear are whole days, months and years of this PC's clock");
            check(Time("2024", At(2024, 1, 1), At(2025, 1, 1) - 1) && Time("2024-06", At(2024, 6, 1), At(2024, 7, 1) - 1) && Time("2024-06-30", At(2024, 6, 30), At(2024, 7, 1) - 1) &&
                  Time("2024/02", At(2024, 2, 1), At(2024, 3, 1) - 1) && Time("2023..2024-06", At(2023, 1, 1), At(2024, 7, 1) - 1),
                "a year, a month or a day as written (2024, 2024-06, 2024-06-30), and from one to another (2023..2024-06)");
            check(Time(">2024", At(2025, 1, 1), long.MaxValue) && Time(">=2024", At(2024, 1, 1), long.MaxValue) && Time("<2024-06", 1, At(2024, 6, 1) - 1) && Time("<=2024-06", 1, At(2024, 7, 1) - 1),
                "after, from, before and up to a stretch of time (> >= < <=)");
            check(Time("7days", At(2026, 3, 11, 15, 30), long.MaxValue) && Time("last2weeks", At(2026, 3, 4, 15, 30), long.MaxValue) && Time("6months", At(2025, 9, 18, 15, 30), long.MaxValue) &&
                  Time("1year", At(2025, 3, 18, 15, 30), long.MaxValue) && Time("3hours", At(2026, 3, 18, 12, 30), long.MaxValue) && Time("<1year", 1, At(2025, 3, 18, 15, 30) - 1),
                "7days, last2weeks, 6months, 1year, 3hours reach back from now; <1year is what is older than that");
            bool NoTime(string v) => !NameSearch.DateRange(v, now, out _, out _);
            check(NoTime("") && NoTime("soon") && NoTime("2024-13") && NoTime("2024-02-30") && NoTime("24") && NoTime(">7days") && NoTime("2025..2024") && NoTime("99999years"),
                "what is no time is not read as one (soon, 2024-13, 2024-02-30, 24, >7days, 2025..2024)");

            bool Bytes(string v, long from, long to) => NameSearch.SizeRange(v, out long a, out long b) && a == from && b == to;
            check(Bytes(">1gb", GB + 1, long.MaxValue) && Bytes(">=1gb", GB, long.MaxValue) && Bytes("<500kb", 0, 500 * KB - 1) && Bytes("<=500 KB", 0, 500 * KB) &&
                  Bytes("10mb..50mb", 10 * MB, 50 * MB) && Bytes("1,5g", 3 * GB / 2, long.MaxValue) && Bytes("2048", 2048, long.MaxValue) && Bytes("empty", 0, 0) && Bytes("2t", 2L << 40, long.MaxValue),
                "sizes as written: >1gb, >=1gb, <500kb, <=500 KB, 10mb..50mb, 1,5g, 2048 (bytes), empty, 2t - 1 KB is 1,024 bytes");
            bool NoSize(string v) => !NameSearch.SizeRange(v, out _, out _);
            check(Bytes("1.1kb", 1127, long.MaxValue) && Bytes(">=1.1kb", 1127, long.MaxValue) &&
                Bytes("<1.1kb", 0, 1126) && Bytes("<0.1", 0, 0) && Bytes("1.1kb..1.2kb", 1127, 1228) &&
                NoSize("=1.1kb") && NoSize("1.1..1.9") && NoSize(">9223372036854775807"),
                "fractional byte limits agree with the custom size picker and exclude impossible ranges");
            check(NoSize("") && NoSize("big") && NoSize("10xb") && NoSize("50mb..10mb") && NoSize(">") && NoSize("<0") && NoSize("99999999999tb"),
                "what is no size is not read as one (big, 10xb, 50mb..10mb, <0)");

            // a filter that cannot be read says so, in words, and finds nothing; a drive letter is no filter
            string Said(string query)
            {
                var q = new NameSearch.Query(query);
                NameSearch.Find(t, q, NameSearch.Kind.All, 10, out int n);
                return n == 0 && !q.IsEmpty && !q.HasFilters ? q.Problem ?? "" : "found " + n;
            }
            check(Said("colour:red").Contains("not a filter") && Said("colour:red").Contains("size:") && Said("size:big").Contains("size:>1gb") && Said("date:soon a").Contains("date:today") &&
                  Said("dm:soon").Contains("dm:today") && Said("ext:").Contains("ext:mp4") && Said("path:").Contains("path:"),
                "a filter that cannot be read says what it needs: " + Said("colour:red") + " / " + Said("size:big") + " / " + Said("dm:soon"));
            check(new NameSearch.Query("c:\\").Problem == null && new NameSearch.Query("C:").Problem == null && new NameSearch.Query("\"a:b\"").Problem == null &&
                  new NameSearch.Query("!").IsEmpty && new NameSearch.Query("|").IsEmpty && new NameSearch.Query(" | ! \"\" ").IsEmpty && !new NameSearch.Query("size:>1").IsEmpty,
                "a drive letter (C:, c:\\) and what stands in quotes are no filters; a lone ! or | asks nothing");

            // on names alone: quotes, not, either - and what cannot be known from a name is taken to hold
            bool In(string name, string query) => NameSearch.Matches(name.ToCharArray(), 0, name.Length, new NameSearch.Query(query));
            check(In("My cat.jpg", "\"my cat\"") && !In("cat my.jpg", "\"my cat\"") && In("cat my.jpg", "my cat") && In("My cat.jpg", "\"my cat\" jpg") && !In("My cat.jpg", "\"my cat\" png"),
                "\"two words\" are found together, in that order, with the space");
            check(In("dog.jpg", "!cat") && !In("cat.jpg", "!cat") && In("!cat.jpg", "\"!cat\"") && !In("cat.jpg", "\"!cat\"") && In("a.txt", "!*.jpg") && !In("a.jpg", "!*.jpg") && !In("a b.txt", "!\"a b\""),
                "!word leaves out what has it; a name that starts with ! is found in quotes");
            check(In("cat.jpg", "cat|dog") && In("dog.jpg", "cat|dog") && !In("cow.jpg", "cat|dog") && In("dog.png", "cat|dog *.png|*.gif") && !In("dog.jpg", "cat|dog *.png|*.gif") && In("a.gif", "*.png | *.gif") &&
                  In("x.mkv", "ext:mp4|ext:mkv") && In("x.MP4", "ext:.mp4,mkv") && !In("x.mp4x", "ext:mp4") && !In("mp4", "ext:mp4") && In("clip.mkv", "video:") && In("clip.mkv", "video:cl") && !In("clip.mkv", "video:x") && !In("clip.txt", "video:"),
                "a|b is either, with or without spaces around the |; ext: and video: are told from the name");
            check(In("a.mp4", "size:>1gb a") && In("a.mp4", "!size:>1gb a") && !In("b.mp4", "size:>1gb a") && In("a.mp4", "date:today") && In("a.mp4", "path:nowhere") && In("a.mp4", "folder:"),
                "asked of a name alone, a size, a date or a folder is taken to hold (the list marks what the name shows)");

            // a file of a folder just listed, with what the listing said (the filter of Move and sort)
            long when = At(2026, 3, 10);
            bool Listed(string query, string name = "holiday.mp4", long size = 2 * MB, string folder = @"C:\Users\Kim\Downloads") =>
                NameSearch.Matches(name.ToCharArray(), 0, name.Length, new NameSearch.Query(query), size, when, folder);
            check(Listed("size:=2mb") && !Listed("size:=2mb", size: 2 * MB + 1) &&
                Listed(@"size:1mb..3mb /^holiday\.(mp4|mkv)$/") && !Listed(@"size:<1mb /^holiday\.mp4$/") &&
                !Listed(@"size:=2mb /^other/"), "exact sizes and inclusive ranges combine with full name expressions");
            check(Listed("size:>1mb") && !Listed("size:>1gb") && Listed("!size:>1gb") && Listed("date:2026-03") && !Listed("date:2025") && Listed("file:") && !Listed("folder:") &&
                  Listed("downloads\\") && Listed("downloads\\hol") && !Listed("downloads\\day") && Listed("downloads\\*.mp4") && !Listed("downloads\\*.mkv") && Listed("kim\\") && !Listed("documents\\") &&
                  Listed("path:users") && Listed("path:holiday") && !Listed("path:windows") && Listed("c:\\users") && !Listed("d:\\"),
                "a file of a folder just listed is asked the same, by what the listing says: its size, its date and its folder");

            // what the list marks: the words that are there, of either side of a |; nothing of what a ! leaves out
            string Marked(string name, string query) => string.Join(" ", NameSearch.Marks(name, new NameSearch.Query(query)).Select(m => name.Substring(m.Start, m.Length)));
            check(Marked("My cat.jpg", "cat|dog") == "cat" && Marked("dog and cat.jpg", "cat|dog") == "dog cat" && Marked("My cat.jpg", "!dog cat") == "cat" && Marked("My cat.jpg", "!cat") == "" &&
                  Marked("My cat.jpg", "size:>1 cat") == "cat" && Marked("clip one.mkv", "video:clip") == "clip" && Marked("My cat.jpg", "\"my cat\"") == "My cat" && Marked("a.jpg", "*.jpg|*.png") == ".jpg",
                "the list marks the words that are in the name: " + Marked("dog and cat.jpg", "cat|dog") + " / " + Marked("My cat.jpg", "\"my cat\""));

            // the order of what was found is the order it had: the best match first, then the largest
            var best = NameSearch.Find(t, new NameSearch.Query("steam size:>0"), NameSearch.Kind.All, 5, out _);
            var bestPlain = NameSearch.Find(t, new NameSearch.Query("steam"), NameSearch.Kind.All, int.MaxValue, out _).Where(n => metric[n] > 0).Take(5).ToList();
            check(best.Count > 0 && best.SequenceEqual(bestPlain), "with a filter, the best match still comes first");
        }

        static void BroadSearch(Action<bool, string> check)
        {
            const int count = 100_003;
            var b = new TreeBuilder(count + 3, count * 15, false);
            int root = b.AddNode(-1, @"X:\", NodeFlags.Directory);
            int a = b.AddNode(root, "first", NodeFlags.Directory);
            int z = b.AddNode(root, "last", NodeFlags.Directory);
            for (int i = 0; i < count; i++)
            {
                int id = b.AddNode(i % 2 == 0 ? a : z, (i % 3 == 0 ? "日本" : "") + "item" + i, NodeFlags.None);
                b.Size[id] = b.Alloc[id] = 1 + i * 71 % count;
                b.Modified[id] = 1 + i * 23 % count;
            }
            // A preview owns these columns after the builder has released its other buffers.
            var t = FileTree.Build(b, root, @"X:\", preferFileBacked: false);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            check(t.GetName(3) == "日本item0" && t.GetName(4) == "item1" && t.Parent[4] == z && t.Modified[4] == 24 &&
                t.Files[root] == count, "large live previews retain both name buffers, parents and timestamps");

            var query = new NameSearch.Query("item");
            foreach (NameSearch.Order order in Enum.GetValues(typeof(NameSearch.Order)))
            foreach (bool descending in new[] { false, true })
            {
                List<int> Find(int limit, out int total) =>
                    NameSearch.Find(t, query, NameSearch.Kind.Files, limit, out total, order: order, descending: descending);
                var all = Find(int.MaxValue, out int found);
                bool same = found == count && all.Count == count;
                foreach (int limit in new[] { 0, 1, 333, 2048, 4097 })
                {
                    var page = Find(limit, out int total);
                    same &= total == count && page.SequenceEqual(all.Take(limit));
                }
                check(same, $"broad search counts and pages agree with full {order} ordering, descending={descending}");
            }

            // Equal sizes keep scan order across workers, even at a page boundary.
            for (int id = 3; id < t.Count; id++) t.Alloc[id] = id % 7;
            var expected = Enumerable.Range(3, count).OrderByDescending(id => t.Alloc[id]).ToList();
            foreach (int limit in new[] { 0, 1, 1000, int.MaxValue })
            {
                var top = UI.Views.LargestFilesView.Collect(t, root, 0, (0, long.MaxValue), query,
                    default, out long bytes, out int matched, limit);
                check(top.SequenceEqual(expected.Take(limit)) && matched == count && bytes == expected.Sum(id => t.Alloc[id]),
                    $"Largest files preserves ties, counts and bytes with a limit of {limit}");
            }
        }

        static void LimitedFolderOrder(Action<bool, string> check)
        {
            const int count = ParallelSort.Min + 1;
            var builder = new TreeBuilder(count + 3, count * 16, false);
            int root = builder.AddNode(-1, @"X:\", NodeFlags.Directory);
            int first = builder.AddNode(root, "Photos", NodeFlags.Directory);
            int second = builder.AddNode(root, "photos", NodeFlags.Directory);
            for (int i = 0; i < count; i++) builder.AddNode((i & 1) == 0 ? first : second, "image" + i + ".jpg", NodeFlags.None);
            var tree = FileTree.Build(builder, root, @"X:\");
            var query = new NameSearch.Query("image");
            foreach (bool descending in new[] { false, true })
            {
                var all = NameSearch.Find(tree, query, NameSearch.Kind.Files, int.MaxValue, out _, order: NameSearch.Order.Folder, descending: descending);
                var firstPage = NameSearch.Find(tree, query, NameSearch.Kind.Files, 7, out int total, order: NameSearch.Order.Folder, descending: descending);
                var expected = Enumerable.Range(3, count);
                check(total == count && all.SequenceEqual(descending ? expected.Reverse() : expected) && firstPage.SequenceEqual(all.Take(7)),
                    "the first folder-sorted page equals the full sort when two folder paths compare equal, " + (descending ? "descending" : "ascending"));
            }
        }

        static void CombinedPaths(Action<bool, string> check)
        {
            var builder = new TreeBuilder(8, 128, false);
            int root = builder.AddNode(-1, @"X:\", NodeFlags.Directory);
            int office = builder.AddNode(root, "Office", NodeFlags.Directory);
            int photos = builder.AddNode(root, "Photos", NodeFlags.Directory);
            builder.AddNode(office, "notes.txt", NodeFlags.None);
            builder.AddNode(photos, "portrait.jpg", NodeFlags.None);
            var tree = FileTree.Build(builder, root, @"X:\");
            var combined = FileTree.Combine(new[] { (tree, office, @"X:\Office"), (tree, photos, @"X:\Photos") },
                @"X:\Office|X:\Photos", SizeMetric.Logical, 30);
            var found = NameSearch.Find(combined, new NameSearch.Query("path:office"), NameSearch.Kind.Files, 10, out int total);
            check(total == 1 && found.Count == 1 && combined.GetName(found[0]) == "notes.txt",
                "searching a combined scan's paths uses the file's own location");
        }

        static void RegexEdits(Action<bool, string> check)
        {
            var box = new UI.Controls.SearchBox { RegexEnabled = true };
            foreach (string input in new[] { "(", "[", "*.jpg", @"\q", "[z-a]", "x**", @"a\", "/(/" })
            {
                box.Text = input;
                var filter = box.ReadFilter(allWords: true, wildcards: true);
                check(box.InvalidQuery && box.PatternProblem != null && filter.Problem != null && !filter.Matches(input),
                    "an invalid regex never falls back to a word or wildcard search for " + input);
            }
            box.Text = "missing|";
            var broad = box.ReadFilter();
            check(broad.Matches("report.txt") && box.PatternProblem == null && box.PatternNotice != null,
                "a valid empty alternative explains why unrelated names can match");
            box.Text = "report";
            var word = box.ReadFilter();
            check(box.PatternNotice == null && box.PatternProblem == null && word.Matches("New REPORT.txt") && !word.Matches("other.txt"),
                "a literal regex matches only names containing the text and clears the warning");
            box.Text = "*.jpg";
            box.RegexEnabled = false;
            check(box.ReadFilter(wildcards: true).Matches("a.jpg") && box.PatternProblem == null && box.PatternNotice == null,
                "a wildcard is valid again when regex mode is off");
            box.Text = "/[/";
            check(box.InvalidQuery && box.ReadFilter().Problem != null, "slash-delimited patterns are checked with the switch off");
            box.Text = "size:>1kb /[/";
            check(box.InvalidQuery, "a size filter cannot mask an invalid regular expression");
            box.Text = "size:>1kb /^a/";
            check(!box.InvalidQuery && box.PatternProblem == null, "a corrected size and expression clear the error");
            var list = new UI.Controls.SearchBox { Input = UI.Controls.SearchBox.PatternInput.List, ShowSearchTools = false, RegexEnabled = true, Text = "a*;[" };
            check(list.PatternProblem != null, "Explore checks each pattern and gives a syntax error priority over a warning");
            var find = new UI.Controls.SearchBox { Input = UI.Controls.SearchBox.PatternInput.Replacement, ShowSearchTools = false, Text = "/(/" };
            check(find.PatternProblem != null, "Rename checks a slashed expression before files are added");
        }

        static void FastRegexSpans(Action<bool, string> check)
        {
            foreach (string pattern in new[] { "[A-[B]]", "[0-[0-9]]", "((((ab){8}){8}){8}){8}" })
                check(FastRegex.Create(new NameSearch.Query(pattern, true).Regex) == null,
                    "character subtraction and large nested repeats use the framework matcher for " + pattern);
            string[] names = { "", "IMG_42_8.jpg", "img_4_12.heic", "Scan_12.EXE", "capture 2026-12", "ababcd", "aaccc",
                               "Aé.mp4", "name.mp4\n", "1234-56-78", "line\nline.mp4", "x abc abbc", "ABC.txt", "'", "\u007f" };
            foreach (string pattern in new[] { @"\.mp4$", @"^img_\d+_\d+\.(jpe?g|heic)$", @"^[a-z]+_\d+\.(dll|exe)$", @"\d{4}-\d{2}",
                @"^(?:ab|a)*?c", @"a{1,3}?c*", @"[^a-z]+", @"\b[a-z]+\b", @"^a?$", @"[A-z]+", @"abc|ab+", @"(?<a>a)(?<b-a>b)" })
            {
                var regex = new NameSearch.Query(pattern, true).Regex;
                var fast = FastRegex.Create(regex);
                bool equivalent = pattern == @"(?<a>a)(?<b-a>b)" ? fast == null : fast != null;
                foreach (string name in names)
                {
                    var input = Encoding.GetEncoding(28591).GetBytes("abc" + name + "abc");
                    if (fast == null || !fast.TryMatch(input, 3, name.Length, out int at, out int length)) continue;
                    var expected = regex.Match("abc" + name + "abc", 3, name.Length);
                    equivalent &= expected.Success ? at == expected.Index && length == expected.Length : at == -1;
                }
                check(equivalent, "the ASCII matcher agrees with .NET on the match span of " + pattern);
            }
        }

        static void UnicodeRegexScopes(Action<bool, string> check)
        {
            const int files = 32768;
            var b = new TreeBuilder(3 * files + 4, 32 * files, false);
            int root = b.AddNode(-1, @"X:\", NodeFlags.Directory);
            int local = b.AddNode(root, "Local", NodeFlags.Directory);
            // letters beyond ASCII of Latin-1, one byte each, which the plan for ASCII names cannot read; and beyond
            // Latin-1, kept apart, after the others in the shared string
            int other = b.AddNode(root, "Other", NodeFlags.Directory);
            int wide = b.AddNode(root, "Wide", NodeFlags.Directory);
            for (int i = 0; i < files; i++)
            {
                b.AddNode(local, "abc-abc", NodeFlags.None);
                b.AddNode(other, (i & 1) == 0 ? "été abc-abc" : "été café", NodeFlags.None);
                b.AddNode(wide, (i & 1) == 0 ? "日本語 abc-abc" : "日本語 日報", NodeFlags.None);
            }
            var tree = FileTree.Build(b, root, @"X:\");
            var q = new NameSearch.Query(@"(?<word>[a-z]{3,})[- ].*\k<word>", true);
            var localNodes = tree.Descendants(local).ToArray();
            var mask = new bool[tree.Count];
            foreach (int n in tree.Descendants(other)) mask[n] = true;
            var wideMask = new bool[tree.Count];
            foreach (int n in tree.Descendants(wide)) wideMask[n] = true;
            var ascii = NameSearch.InputForRegex(tree, q, localNodes.Length, out var localPlan, localNodes, null);
            var unicode = NameSearch.InputForRegex(tree, q, tree.Count, out var mixedPlan, null, mask);
            var beyond = NameSearch.InputForRegex(tree, q, tree.Count, out var widePlan, null, wideMask);
            NameSearch.Find(tree, q, NameSearch.Kind.Files, 1, out int found, within: mask);
            var firstWide = NameSearch.Find(tree, q, NameSearch.Kind.Files, 1, out int foundWide, within: wideMask);
            // anchors hold to the name, wherever it is in the shared string
            var anchored = NameSearch.Find(tree, new NameSearch.Query(@"^日本語 日報$", true), NameSearch.Kind.Files, 1, out int foundAnchored);
            check(localPlan != null && ascii.Text == null && mixedPlan != null && unicode.Text != null && found == files / 2 &&
                  widePlan != null && beyond.Text != null && foundWide == files / 2 && firstWide.Count == 1 && tree.GetName(firstWide[0]) == "日本語 abc-abc" &&
                  foundAnchored == files / 2 && anchored.Count == 1 && tree.GetName(anchored[0]) == "日本語 日報",
                "ASCII folder node lists use the name array; Latin-1 folder masks and names beyond Latin-1 share the fallback string, with exact counts");
        }

        static void RepeatedCaptureSpans(Action<bool, string> check)
        {
            string[] names = { "", "abc-abc", "abc-ABC", "ab_ab_AB_ab", "abcd-cd-abcd", "abc-abcabc", "aaa-aaaa-aaa",
                               "ab-xyz-xyz", "book-book.book", "12a12x12", "abc-def", "a1a", "xaAB-aaaB__aab", "aAAa", "aaaAaa", "###", "[[{", "111a", "111122" };
            bool same = true;
            foreach (var pattern in new[] { @"(?<word>[a-z]{3,})[._ -].*\k<word>", @"([ab]{2,3})[-_].*?\1",
                                           @"(\d+)[a-z].*\1", @"([a-z]{2})[-].*\1", @"([ab]+?)_.*?\1", @"(.)\1\1", @"(?<c>[a-z])\k<c>{2}", @"(\d)\1{2}\1" })
            {
                var regex = new NameSearch.Query(pattern, true).Regex;
                var plan = RepeatedCapture.Create(regex);
                foreach (var name in names)
                {
                    string text = "abc" + name + "abc";
                    var expected = regex.Match(text, 3, name.Length);
                    same &= plan != null && plan.TryMatch(text.ToCharArray(), 3, name.Length, out int at, out int length) &&
                        expected.Success == (at >= 0) && (!expected.Success || (at == expected.Index && length == expected.Length));
                }
            }
            var simple = RepeatedCapture.Create(new NameSearch.Query(@"([a-z]+)-.*\1", true).Regex);
            bool fallback = simple != null && new[] { "répété-répété", "abc\n-abc", new string('a', 256) }
                .All(s => !simple.TryMatch(s.ToCharArray(), 0, s.Length, out _, out _)) &&
                RepeatedCapture.Create(new NameSearch.Query(@"([ab]+)[bc].*\1", true).Regex) == null;
            check(same && fallback, "repeated captures agree with the regex engine on first position, length and name boundaries, including adjacent and greedy or lazy references");
        }

        static void RefinedRootSearch(Action<bool, string> check)
        {
            const int entries = 40000;
            var b = new TreeBuilder(entries + 1, entries * 14, false);
            int root = b.AddNode(-1, @"X:\", NodeFlags.Directory);
            for (int i = 0; i < entries; i++)
            {
                string name = i == 0 ? "matchneedle" : i < 4500 ? "match" + i
                    : i < 4550 ? "réSUMé-file" : i == 4550 ? "A" : i == 4551 ? "B]" : "unchanged";
                int id = b.AddNode(root, name, NodeFlags.None);
                b.Size[id] = b.Alloc[id] = i + 1;
            }
            var tree = FileTree.Build(b, root, @"X:\");
            List<int> Find(string word, int limit, out int total, bool[] within = null) =>
                NameSearch.Find(tree, new NameSearch.Query(word), NameSearch.Kind.All, limit, out total, within: within);

            Find("match", 1, out int many);
            var rare = Find("MATCHneedle", 1, out int one);
            check(many == 4500 && one == 1 && rare[0] == 1,
                "a refined root search finds matches below an earlier display or worker cutoff");

            var subtraction = Find("/^[A-[B]]$/", 10, out int subtracted);
            check(subtracted == 1 && tree.GetName(subtraction.Single()) == "A",
                "character class subtraction finds A and rejects B] on a large scan");

            Find("résum", 1, out _);
            var accented = Find("RÉSUMÉ-fi", entries, out int fifty);
            var mask = new bool[tree.Count];
            mask[4501] = true;
            var a = Find("résumé", 5, out _, mask);
            mask[4501] = false;
            mask[4502] = true;
            var c = Find("résumé", 5, out _, mask);
            check(fifty == 50 && accented.Count == fifty && a.SequenceEqual(new[] {4501}) && c.SequenceEqual(new[] {4502}),
                "a complete folded-word index preserves every match and respects a changed search mask");

            const string accent = @"/(?<=^ré)sumé(?=-file$)/";
            mask[4501] = false;
            mask[4502] = true;
            var inMask = Find(accent, 1, out int maskedCount, mask);
            var regex = new NameSearch.Query(accent);
            var largest = UI.Views.LargestFilesView.Collect(tree, root, 0, (0, long.MaxValue), regex,
                System.Threading.CancellationToken.None, out long regexBytes, out int regexCount);
            var sorted = NameSearch.Find(tree, regex, NameSearch.Kind.Files, 1, out int allFiles, order: NameSearch.Order.Size, descending: false);
            check(maskedCount == 1 && inMask[0] == 4502 && regexCount == 50 && largest[0] == 4550 &&
                  regexBytes == 50L * (4501 + 4550) / 2 && allFiles == 50 && sorted[0] == 4501,
                "a partially evaluated expression finds every file when the scope widens and respects a changed sort");

            var page = Find(accent, 4, out int pageTotal);
            var top = page.Take(2).ToArray();
            page.Clear(); // Callers own their result list, including when the query is repeated.
            var repeat = Find(accent, 2, out int repeatTotal);
            var largerPage = Find(accent, 8, out int largerTotal);
            var sizeQuery = new NameSearch.Query("size:4502..4506 " + accent);
            var limited = NameSearch.Find(tree, sizeQuery, NameSearch.Kind.All, 8, out int sizeTotal);
            check(pageTotal == 50 && repeatTotal == 50 && largerTotal == 50 && repeat.SequenceEqual(top) &&
                  largerPage.Count == 8 && largerPage.Take(2).SequenceEqual(top) && sizeTotal == 5 && limited.Count == 5,
                "repeating a regex reuses only the requested rows, with the same total and independent size bounds");
            check(NameSearch.RegexRank("abc".ToCharArray(), 0, 3, 3, 0) == 3 &&
                  NameSearch.RegexRank("abc!neighbor".ToCharArray(), 0, 3, 3, 0) == 3,
                "a zero-width regex match at the end ranks within its own name, including the final name in the buffer");

            var backreference = new NameSearch.Query(@"^(?:match(4)\1|(?-i:réSUMé)-file)$", true);
            var ranks = new byte[tree.Count];
            var names = NameSearch.TextOf(tree);
            // A single slot forces collisions, including two different names of the same length.
            // The first slot points to an identical name whose rank has yet to be published.
            var last = new[] { 4502 + 1 };
            int[] visit = { 4501, 4502, 42, 45, 46 };
            bool[] expected = { true, true, false, true, false };
            bool same = true;
            for (int i = 0; i < visit.Length; i++)
                same &= NameSearch.Matches(tree, visit[i], backreference, names, backreference.Regex, ranks, last) == expected[i] &&
                        ranks[visit[i]] == (expected[i] ? 2 : 1);
            check(same, "identical names reuse regular expression ranks, and collisions still compare the entire name");

            Find("/^newname$/", 10, out int absentRegex);
            Find("newname", 10, out int absent);
            int node = entries;
            Letters.CopyNarrow("newname", 0, tree.Names, tree.NameStart[node], 7);
            tree.NameLen[node] = 7;
            tree.Version++;
            var changed = Find("NEWname", 10, out int added);
            var renamed = Find("/^newname$/", 10, out int addedRegex);
            tree.Remove(node);
            Find("/^newname$/", 10, out int removedRegex);
            check(absentRegex == 0 && addedRegex == 1 && renamed[0] == node && removedRegex == 0,
                "a rename within the same name buffer and a deletion invalidate earlier regular expression results");
            Find("newname", 10, out int removed);
            check(absent == 0 && added == 1 && changed[0] == node && removed == 0,
                "renaming and removing an indexed entry invalidate both empty and nonempty earlier matches");
        }

        static void ScopedSearchAndLookup(Action<bool, string> check)
        {
            var b = new TreeBuilder(9000, 150000, false);
            int root = b.AddNode(-1, @"X:\", NodeFlags.Directory);
            int wide = b.AddNode(root, "Wide", NodeFlags.Directory);
            int small = b.AddNode(wide, "Small", NodeFlags.Directory);
            int empty = b.AddNode(wide, "Empty", NodeFlags.Directory);
            for (int i = 0; i < 8192; i++)
            {
                int n = b.AddNode(i < 64 ? small : wide, "Résumé " + i + ".txt", NodeFlags.None);
                b.Size[n] = b.Alloc[n] = b.Modified[n] = i + 1;
            }
            int a = b.AddNode(wide, "Mixed", NodeFlags.None), c = b.AddNode(wide, "MIXED", NodeFlags.None);
            b.Size[a] = b.Alloc[a] = 2;
            var t = FileTree.Build(b, root, @"X:\");
            for (int i = 0; i < 3; i++) t.FindChild(wide, "absent");
            check(t.FindChild(wide, "mixed") == a && t.FindChild(wide, "RÉSUMÉ 7001.TXT") >= 0,
                "wide-folder lookups preserve Unicode case folding and the first of two equivalent names");
            t.Remove(a);
            check(t.FindChild(wide, "mixed") == c, "removing the first equivalent name invalidates the wide-folder index");
            foreach (int folder in new[] { small, wide, empty })
            {
                var scope = NameSearch.FolderScope.Below(t, folder);
                var expected = t.Descendants(folder).Where(n => !t.IsDir(n) && t.GetName(n).EndsWith(".txt")).ToList();
                bool same = true;
                foreach (string text in new[] { "*.?xt", "*.T*T", "/(?<= )\\d+\\.txt$/", "ext:txt path:wide" })
                {
                    var q = new NameSearch.Query(text);
                    foreach (var order in new[] { NameSearch.Order.Best, NameSearch.Order.Size, NameSearch.Order.Changed })
                    {
                        var found = NameSearch.FindIn(t, scope, q, NameSearch.Kind.Files, 17, out int total, order: order);
                        same &= total == expected.Count && found.SequenceEqual(expected.OrderByDescending(n => t.Size[n]).Take(17));
                    }
                }
                check(same, "folder searches, total counts and limited ordering agree for " + t.GetName(folder));
                var sizes = ToolFileSource.BySize(t, scope, 31, 79, default);
                var inRange = NameSearch.FindIn(t, sizes, new NameSearch.Query("*.txt"), NameSearch.Kind.Files, 100, out int sized);
                var wanted = expected.Where(n => t.Size[n] >= 31 && t.Size[n] <= 79).ToList();
                check(sized == wanted.Count && inRange.OrderBy(n => n).SequenceEqual(wanted.OrderBy(n => n)),
                    "file picker size bounds include both ends across 32-bit selection words in " + t.GetName(folder));
                var cats = new long[16];
                var types = FileTypesView.Aggregate(t, folder, cats);
                var largest = LargestFilesView.Collect(t, folder, 0, (0, long.MaxValue), new NameSearch.Query(""), default,
                    out long bytes, out int files);
                var live = t.Descendants(folder).Where(n => !t.IsDir(n)).ToArray();
                check(files == live.Length && bytes == live.Sum(n => t.MetricOf(n)) && cats.Sum() == bytes &&
                      types.Values.Sum(v => v.Count) == files && types.Values.Sum(v => v.Bytes) == bytes &&
                      largest.SequenceEqual(live.OrderByDescending(n => t.MetricOf(n)).ThenBy(n => n).Take(LargestFilesView.MaxRows)),
                    "Largest files and File types agree with all live files in " + t.GetName(folder));
            }
        }
    }
}
