using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Spacetide.Core;

namespace Spacetide.UI
{
    internal enum CsvScope { Folders, FilesAndFolders, DirectChildren }

    /// <summary>CSV export (UTF-8 with BOM so Excel shows non-English names, raw byte counts, RFC 4180 quoting).</summary>
    public static partial class Export
    {
        static readonly char[] QuotedCharacters = { ',', '"', '\n', '\r' };

        public static string Quote(string field)
        {
            if (string.IsNullOrEmpty(field)) return "";
            bool needs = field.IndexOfAny(QuotedCharacters) >= 0 || field[0] == ' ' || field[field.Length - 1] == ' ';
            // A leading =, +, - or @ would be run as a formula by spreadsheet apps.
            if ("=+-@".IndexOf(field[0]) >= 0) { field = "'" + field; needs = true; }
            return needs ? "\"" + field.Replace("\"", "\"\"") + "\"" : field;
        }

        internal static string Safe(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in name) sb.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 || c == ':' ? '_' : c);
            return sb.ToString().Trim('_', ' ');
        }

        /// <summary>Every folder below (and including) <paramref name="node"/>, largest first within each folder.
        /// Written beside <paramref name="file"/> and then put in its place: a full disk or an error part way
        /// leaves a file that was there as it was (see ExploreView.WriteExport).</summary>
        public static int WriteFolders(FileTree t, int node, string file)
        {
            int rows = 0;
            Views.ExploreView.WriteExport(file, temp => rows = WriteReport(t, node, temp, CsvScope.Folders));
            return rows;
        }

        // A scan export always starts at the original scan root, even inside a filtered subtree.
        internal static int WriteScan(FileTree view, int version, string file, CancellationToken stop)
        {
            var tree = view.Source;
            return WriteView(tree, version, tree.Root, true, file, stop);
        }

        internal static int WriteView(FileTree view, int version, int folder, bool includeEmpty, string file, CancellationToken stop)
            => WriteChecked(view, version, file, stop,
                temp => WriteReport(view, folder, temp, CsvScope.FilesAndFolders, includeEmpty, stop));

        internal static int WriteMatches(FileTree tree, int version, Func<CancellationToken, List<int>> readAll,
            int expected, string file, CancellationToken stop)
            => WriteChecked(tree, version, file, stop, temp =>
            {
                var matches = readAll(stop);
                if (matches.Count != expected) throw new IOException("The results changed. Export the updated results again.");
                return WriteFileRows(tree, matches, temp, stop);
            });

        static int WriteChecked(FileTree view, int version, string file, CancellationToken stop, Func<string, int> write)
        {
            var source = view.Source;
            int sourceVersion = source.Version;
            void Check()
            {
                stop.ThrowIfCancellationRequested();
                if (source.LiveSession != null) throw new IOException("Wait for the scan to finish.");
                if (view.Version != version || source.Version != sourceVersion)
                    throw new IOException("The scan or filters changed. Export the updated results again.");
            }
            int rows = 0;
            Views.ExploreView.WriteExport(file, temp =>
            {
                Check();
                rows = write(temp);
                Check();
            });
            return rows;
        }

        internal static int WriteReport(FileTree t, int node, string file, CsvScope scope, bool includeEmpty = true,
            CancellationToken stop = default)
        {
            int rows = 0;
            using (var w = new StreamWriter(file, false, new UTF8Encoding(true), 65536))
            {
                bool foldersOnly = scope == CsvScope.Folders;
                w.WriteLine("Path,Size (bytes),On disk (bytes),Files,Folders,Last change,Written recently (bytes)" + (foldersOnly ? "" : ",Type"));
                long expected = scope == CsvScope.DirectChildren ? t.ChildCount[node] : (long)t.Dirs[node] + (foldersOnly ? 0 : t.Files[node]);
                var csv = new CsvBatch(t, w, true, !foldersOnly, expected);
                // A virtual container can hold real files, including recovered orphan entries.
                var skip = scope == CsvScope.FilesAndFolders ? NodeFlags.Deleted : NodeFlags.Virtual | NodeFlags.Deleted;
                stop.ThrowIfCancellationRequested();
                if (scope != CsvScope.DirectChildren)
                {
                    csv.Add(node);
                    rows++;
                }
                var parents = new Stack<(int Next, int End)>();
                int next = t.ChildStart[node], end = next + t.ChildCount[node];
                while (true)
                {
                    if (next == end)
                    {
                        if (parents.Count == 0) break;
                        (next, end) = parents.Pop();
                        continue;
                    }
                    int child = t.ChildList[next++];
                    if (t.Has(child, skip) || (foldersOnly && !t.IsDir(child))) continue;
                    if (!includeEmpty && TreeRowList.IsKnownEmpty(t, child)) continue;
                    csv.Add(child);
                    if ((++rows & 4095) == 0)
                    {
                        WorkPause.Point(stop);
                        stop.ThrowIfCancellationRequested();
                    }
                    if (scope == CsvScope.DirectChildren || t.ChildCount[child] == 0) continue;
                    parents.Push((next, end));
                    next = t.ChildStart[child];
                    end = next + t.ChildCount[child];
                }
                csv.Flush();
            }
            return rows;
        }

        /// <summary>The entries given (files, or what a search found: folders too), one a line, in the order given.
        /// Written beside <paramref name="file"/> and then put in its place, as <see cref="WriteFolders"/>.</summary>
        public static int WriteFiles(FileTree t, IList<int> nodes, string file)
        {
            Views.ExploreView.WriteExport(file, temp => WriteFileRows(t, nodes, temp, CancellationToken.None));
            return nodes.Count;
        }

        static int WriteFileRows(FileTree t, IList<int> nodes, string temp, CancellationToken stop)
        {
            int count = nodes.Count;
            using (var w = new StreamWriter(temp, false, new UTF8Encoding(true), 65536))
            {
                w.WriteLine("Path,Size (bytes),On disk (bytes),Type,Last change");
                var csv = new CsvBatch(t, w, false, true, count);
                for (int i = 0; i < count; i++)
                {
                    if ((i & 4095) == 0)
                    {
                        WorkPause.Point(stop);
                        stop.ThrowIfCancellationRequested();
                    }
                    csv.Add(nodes[i]);
                }
                csv.Flush();
            }
            return count;
        }
    }
}
