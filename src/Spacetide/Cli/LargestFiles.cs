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
    /// --largest: the biggest files below a folder, as a table on the command line.  The same question as
    ///   Get-ChildItem -Recurse -File | Sort-Object Length -Descending | Select-Object -First 20
    /// answered by the app's own scanner (measured on C:\Windows, 228,000 files: 3.2 s instead of 75 s).  One
    /// difference in the answer: a file with several names (hard links) is listed once, not once per name.
    /// </summary>
    static class LargestFiles
    {
        public static void Run(StringBuilder sb, string path, int top, bool onDisk, bool skipHidden, ScanMethod method)
        {
            var sw = Stopwatch.StartNew();
            var tree = ScanEngine.Scan(new ScanOptions { HistoryName = "Command-line largest files", Path = path, Method = method, KeepRefreshState = false }, new ScanProgress(), CancellationToken.None);
            int start = tree.FindByPath(ScanEngine.NormalizePath(path));
            if (start < 0 || !tree.IsDir(start)) start = tree.Root;
            var files = Top(tree, start, top, onDisk, skipHidden, out long seen);
            sw.Stop();

            // the columns of the PowerShell command this replaces
            const string Head = "Size(GB)";
            sb.AppendLine(Head + " FullName");
            sb.AppendLine(new string('-', Head.Length) + " --------");
            foreach (int f in files)
            {
                double gb = (onDisk ? tree.Alloc[f] : tree.Size[f]) / (double)(1L << 30);
                sb.AppendLine(Math.Round(gb, 2).ToString("0.##", CultureInfo.CurrentCulture).PadLeft(Head.Length) + " " + tree.GetPath(f));
            }
            sb.AppendLine();
            bool fast = Format.ScanName(tree.ScanMethod) == "Fast scan";
            sb.AppendLine($"{seen:N0} files looked at in {sw.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.CurrentCulture)} s ({(fast ? "Fast scan" : "standard scan")})" +
                          (fast || !ScanEngine.CanUseMftIfElevated(VolumeInfo.ForPath(tree.RootPath)) ? "" : " - run from an administrator prompt for Fast scan"));
        }

        /// <summary>
        /// The <paramref name="count"/> largest files below a folder, largest first.  One pass over the scan with a
        /// small heap, so it costs the same for 20 files as for 2 million.  With <paramref name="skipHidden"/> hidden
        /// files and everything inside hidden folders are left out, which is what Get-ChildItem does without -Force.
        /// </summary>
        public static List<int> Top(FileTree t, int root, int count, bool onDisk, bool skipHidden, out long seen)
        {
            seen = 0;
            var result = new List<int>();
            if (count <= 0) return result;
            var size = onDisk ? t.Alloc : t.Size;
            // a min-heap of the best so far: heap[0] is the smallest of them, the one a bigger file pushes out
            var heap = new int[count];
            int n = 0;
            var stack = new Stack<int>();
            stack.Push(root);
            const NodeFlags Skip = NodeFlags.Deleted | NodeFlags.Metadata;
            while (stack.Count > 0)
            {
                int dir = stack.Pop();
                int s = t.ChildStart[dir], c = t.ChildCount[dir];
                for (int k = 0; k < c; k++)
                {
                    int ch = t.ChildList[s + k];
                    var f = t.Flags[ch];
                    if ((f & Skip) != 0 || (skipHidden && (f & NodeFlags.Hidden) != 0)) continue;
                    if ((f & NodeFlags.Directory) != 0)
                    {
                        stack.Push(ch);
                        continue;
                    }
                    seen++;
                    long v = size[ch];
                    if (n < count)
                    {
                        // sift up
                        int i = n++;
                        heap[i] = ch;
                        while (i > 0)
                        {
                            int p = (i - 1) / 2;
                            if (size[heap[p]] <= size[heap[i]]) break;
                            int tmp = heap[p]; heap[p] = heap[i]; heap[i] = tmp;
                            i = p;
                        }
                    }
                    else if (v > size[heap[0]])
                    {
                        // replace the smallest and sift down
                        heap[0] = ch;
                        int i = 0;
                        while (true)
                        {
                            int l = 2 * i + 1, r = l + 1, m = i;
                            if (l < n && size[heap[l]] < size[heap[m]]) m = l;
                            if (r < n && size[heap[r]] < size[heap[m]]) m = r;
                            if (m == i) break;
                            int tmp = heap[m]; heap[m] = heap[i]; heap[i] = tmp;
                            i = m;
                        }
                    }
                }
            }
            for (int i = 0; i < n; i++) result.Add(heap[i]);
            // largest first; equal sizes in a fixed order (by path) so two runs print the same table
            result.Sort((a, b) =>
            {
                int bySize = size[b].CompareTo(size[a]);
                return bySize != 0 ? bySize : string.Compare(t.GetPath(a), t.GetPath(b), StringComparison.OrdinalIgnoreCase);
            });
            return result;
        }
    }
}
