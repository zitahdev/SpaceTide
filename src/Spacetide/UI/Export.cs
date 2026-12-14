using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows;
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

        static string Ask(Window owner, string suggestedName)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "CSV file (*.csv)|*.csv",
                FileName = suggestedName,
                AddExtension = true,
                DefaultExt = ".csv",
            };
            return dlg.ShowDialog(owner) == true ? dlg.FileName : null;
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

        internal static int WriteReport(FileTree t, int node, string file, CsvScope scope, bool includeEmpty = true)
        {
            int rows = 0;
            using (var w = new StreamWriter(file, false, new UTF8Encoding(true), 65536))
            {
                bool foldersOnly = scope == CsvScope.Folders;
                w.WriteLine("Path,Size (bytes),On disk (bytes),Files,Folders,Last change,Written recently (bytes)" + (foldersOnly ? "" : ",Type"));
                long expected = scope == CsvScope.DirectChildren ? t.ChildCount[node] : (long)t.Dirs[node] + (foldersOnly ? 0 : t.Files[node]);
                var csv = new CsvBatch(t, w, true, !foldersOnly, expected);
                void WriteRow(int v)
                {
                    csv.Add(v);
                    rows++;
                }
                if (scope != CsvScope.DirectChildren) WriteRow(node);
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
                    if (t.Has(child, NodeFlags.Virtual | NodeFlags.Deleted) || (foldersOnly && !t.IsDir(child))) continue;
                    if (!includeEmpty && TreeRowList.IsKnownEmpty(t, child)) continue;
                    WriteRow(child);
                    if (scope == CsvScope.DirectChildren || t.ChildCount[child] == 0) continue;
                    parents.Push((next, end));
                    next = t.ChildStart[child];
                    end = next + t.ChildCount[child];
                }
                csv.Flush();
            }
            return rows;
        }

        public static void FilesToCsv(Window owner, FileTree t, IList<int> nodes, string title)
        {
            string file = Ask(owner, "SpaceTide " + Safe(title) + " " + DateTime.Now.ToString("yyyy-MM-dd") + ".csv");
            if (file == null) return;
            try { WriteFiles(t, nodes, file); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Dialogs.Error(owner, "Couldn't export", ex.Message);
                return;
            }
            (owner as MainWindow)?.Toast($"Exported {nodes.Count:N0} files to {Path.GetFileName(file)}");
        }

        /// <summary>The entries given (files, or what a search found: folders too), one a line, in the order given.
        /// Written beside <paramref name="file"/> and then put in its place, as <see cref="WriteFolders"/>.</summary>
        public static int WriteFiles(FileTree t, IList<int> nodes, string file)
        {
            Views.ExploreView.WriteExport(file, temp =>
            {
                using (var w = new StreamWriter(temp, false, new UTF8Encoding(true), 65536))
                {
                    w.WriteLine("Path,Size (bytes),On disk (bytes),Type,Last change");
                    var csv = new CsvBatch(t, w, false, true, nodes.Count);
                    foreach (int n in nodes) csv.Add(n);
                    csv.Flush();
                }
            });
            return nodes.Count;
        }
    }
}
