using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Scanning;

namespace Spacetide.Cli
{
    /// <summary>
    /// --find and --export: what the Search page finds and what Explore's "Export" writes, from a prompt or a script,
    /// without opening the window.  Both scan first, with the app's own scanner (seconds for a drive as administrator),
    /// and then answer from that scan.
    /// </summary>
    static class FindFiles
    {
        static FileTree Scan(string path, ScanMethod method, out int start, out double seconds, string historyName = "Command-line file search")
        {
            var clock = Stopwatch.StartNew();
            var tree = ScanEngine.Scan(new ScanOptions { HistoryName = historyName, Path = path, Method = method, KeepRefreshState = false }, new ScanProgress(), CancellationToken.None);
            seconds = clock.Elapsed.TotalSeconds;
            start = tree.FindByPath(ScanEngine.NormalizePath(path));
            if (start < 0 || !tree.IsDir(start)) start = tree.Root;
            return tree;
        }

        static string How(FileTree tree, double seconds)
        {
            bool fast = Format.ScanName(tree.ScanMethod) == "Fast scan";
            return $"{seconds.ToString("0.0", CultureInfo.CurrentCulture)} s ({(fast ? "Fast scan" : "standard scan")})" +
                   (fast || !ScanEngine.CanUseMftIfElevated(VolumeInfo.ForPath(tree.RootPath)) ? "" : " - run from an administrator prompt for Fast scan");
        }

        /// <summary>The files and folders below a folder whose names (sizes, dates, kinds, folders) are what was asked
        /// for - as Search finds them, the best match first - as a table, or with <paramref name="csv"/> as a file.</summary>
        public static bool Find(StringBuilder sb, string what, string path, int top, string csv, NameSearch.Kind kind, ScanMethod method)
        {
            var q = new NameSearch.Query(what ?? "");
            if (q.Problem != null)
            {
                sb.AppendLine(q.Problem);
                return false;
            }
            if (q.IsEmpty)
            {
                sb.AppendLine("--find needs what to look for: part of a name, a pattern or a filter. For example:");
                sb.AppendLine("  SpaceTide.exe --find \"*.mp4 size:>1gb\" D:\\");
                sb.AppendLine("  SpaceTide.exe --find \"report date:7days\" C:\\Users --csv found.csv");
                return false;
            }
            var tree = Scan(path, method, out int start, out double scanned);
            var clock = Stopwatch.StartNew();
            if (top <= 0) top = csv != null ? int.MaxValue : 100;
            var scope = NameSearch.FolderScope.Below(tree, start);
            var found = NameSearch.FindIn(tree, scope, q, kind, top, out int total);
            double ms = clock.Elapsed.TotalMilliseconds;

            if (csv != null) Spacetide.UI.Export.WriteFiles(tree, found, csv);
            else
            {
                var metric = tree.MetricArray;
                // (the size the search itself goes by: what the file takes on the disk, unless the scan counts otherwise)
                string size = tree.Metric == SizeMetric.Logical ? "Size" : "On disk";
                sb.AppendLine(size.PadLeft(10) + "  Last change       Path");
                sb.AppendLine(new string('-', size.Length).PadLeft(10) + "  -----------       ----");
                foreach (int n in found)
                {
                    var when = Format.FromFileTime(tree.Modified[n]);
                    sb.AppendLine(Format.Bytes(metric[n]).PadLeft(10) + "  " + (when == DateTime.MinValue ? "" : when.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).PadRight(16) + "  " +
                                  tree.GetPath(n) + (tree.IsDir(n) ? "\\" : ""));
                }
                sb.AppendLine();
            }
            sb.AppendLine($"{total:N0} found in {Math.Max(1, ms):N0} ms, after a scan of {How(tree, scanned)}" +
                          (csv != null ? $"; {found.Count:N0} written to {csv}" : total > found.Count ? $"; the first {found.Count:N0} are listed (--top 1000 lists more, --csv <file> writes them all to a file)" : ""));
            return true;
        }

        /// <summary>Every folder below a folder with its sizes and counts - or, with <paramref name="files"/>, every
        /// file - as a CSV file: the list Explore's Export button writes, for a script or a spreadsheet.</summary>
        public static bool Export(StringBuilder sb, string file, string path, bool files, ScanMethod method)
        {
            // (a folder or a drive where the file should be: "--export D:\" left out the file's name)
            if (string.IsNullOrEmpty(file) || file.EndsWith("\\") || file.EndsWith(":") || System.IO.Directory.Exists(file))
            {
                sb.AppendLine("--export needs the file to write, then the folder or drive. For example:");
                sb.AppendLine("  SpaceTide.exe --export D-folders.csv D:\\");
                sb.AppendLine("  SpaceTide.exe --export files.csv C:\\Users --files");
                return false;
            }
            var tree = Scan(path, method, out int start, out double scanned, "Scan for CSV export");
            var clock = Stopwatch.StartNew();
            int rows;
            if (!files) rows = Spacetide.UI.Export.WriteFolders(tree, start, file);
            else
            {
                var list = new List<int>();
                var stack = new Stack<int>();
                stack.Push(start);
                const NodeFlags Skip = NodeFlags.Deleted | NodeFlags.Metadata | NodeFlags.Virtual | NodeFlags.LinkDuplicate;
                while (stack.Count > 0)
                {
                    int dir = stack.Pop();
                    int s = tree.ChildStart[dir], c = tree.ChildCount[dir];
                    for (int k = c - 1; k >= 0; k--)
                    {
                        int ch = tree.ChildList[s + k];
                        var f = tree.Flags[ch];
                        if ((f & Skip) != 0) continue;
                        if ((f & NodeFlags.Directory) != 0) stack.Push(ch);
                        else list.Add(ch);
                    }
                }
                rows = Spacetide.UI.Export.WriteFiles(tree, list, file);
            }
            sb.AppendLine($"{rows:N0} {(files ? "files" : "folders")} written to {file} in {clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.CurrentCulture)} s, after a scan of {How(tree, scanned)}");
            return true;
        }
    }
}
