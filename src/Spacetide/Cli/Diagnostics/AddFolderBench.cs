using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using Spacetide.Core.Organize;
using Spacetide.Core.Rename;
using Spacetide.UI.Views;

namespace Spacetide.Cli
{
    /// <summary>
    /// --bench-add-folder: a folder dropped on Rename with its files and its folders at every depth.  The way it
    /// was added before (the folders inside listed, their parents read to check them, the tree read again for its
    /// files) against the way it is added now (the tree read once to count it, and the list filled from that read):
    /// the time of each, that both give the same rows, and what the read costs in memory while it is held and after
    /// it is let go.  The list is filled from the reads themselves; it is also filled once by the whole path of
    /// every folder, as it was before, to time that and to hold the two lists against each other.  Only reads the
    /// folder.
    /// </summary>
    static class AddFolderBench
    {
        static long Private() { using (var process = Process.GetCurrentProcess()) return process.PrivateMemorySize64; }

        // Each step is a method of its own: what it read is out of reach when it returns, as in the window.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static double ReadOneAtATime(string folder, out int folders)
        {
            var clock = Stopwatch.StartNew();
            folders = RenameList.ReadTree(folder, true, null, int.MaxValue, out _, CancellationToken.None).Count;
            return clock.Elapsed.TotalMilliseconds;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static double ReadByDepth(string folder, out int folders)
        {
            var clock = Stopwatch.StartNew();
            folders = RenameList.ReadWhole(folder, true, null, CancellationToken.None).Count;
            return clock.Elapsed.TotalMilliseconds;
        }

        // Before: listed for its folders, read again for their check, read again for its files.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static double Earlier(string folder, out string rows, out string fileOrder, out int count)
        {
            var none = CancellationToken.None;
            var clock = Stopwatch.StartNew();
            var inside = Subfolders(folder, none);
            var list = RenameList.Empty.Plus(inside, int.MaxValue, out _, allowDirectories: true);
            list.ReadAdded(0, null, null, none);
            list = list.With(RenameList.ReadTree(folder, true, null, int.MaxValue, out _, none), true, null);
            double ms = clock.Elapsed.TotalMilliseconds;
            Describe(list, out rows, out fileOrder);
            count = list.Count;
            return ms;
        }

        // Now: read once, counted, and the list filled from what was read.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static RenameList Now(string folder, out double ms, out double adding, out int folders, out int files, out long heldPrivate, out long heldHeap,
            out long addedPrivate, out long addedHeap, out double byPaths, ref string different)
        {
            var none = CancellationToken.None;
            var clock = Stopwatch.StartNew();
            var reads = RenameList.ReadWhole(folder, true, null, none);
            var parts = PickAll(reads, out files);
            double counted = clock.Elapsed.TotalMilliseconds;
            heldPrivate = Private();
            heldHeap = GC.GetTotalMemory(false);
            clock.Restart();
            var list = RenameView.Added(RenameList.Empty, new string[0], parts, reads, null, none, null);
            adding = clock.Elapsed.TotalMilliseconds;
            ms = counted + adding;
            folders = reads.Count;
            addedPrivate = Private();
            addedHeap = GC.GetTotalMemory(false);
            // The same reads once more, filled in by the whole path of every folder as before: the time, and
            // whether it is the same list - every row in its place, and every folder.
            clock.Restart();
            var paths = RenameList.Empty.ByPaths(parts, 0, reads, null, null, none);
            byPaths = clock.Elapsed.TotalMilliseconds;
            if (different == null) different = Difference(list, paths) ?? "";
            return list;
        }

        internal static List<FolderPicks> PickAll(List<FolderRead> reads, out int files)
        {
            // As the window hands a folder over: each folder read gives all its files, and the folders in it as rows
            // of their own, in File Explorer's order, named by their place in the read.
            var parts = new List<FolderPicks>(reads.Count);
            var logical = Organizer.LogicalComparer.Instance;
            var order = new List<int>();
            files = 0;
            for (int r = 0; r < reads.Count; r++)
            {
                var entries = reads[r].Entries;
                order.Clear();
                for (int k = 0; k < entries.Count; k++)
                    if (entries[k].IsFolder) order.Add(k);
                    else files++;
                if (order.Count > 1) order.Sort((a, b) => logical.Compare(entries[a].Name, entries[b].Name));
                parts.Add(new FolderPicks { Read = reads[r], AllFiles = true, Entries = order.Count > 0 ? order.ToArray() : null });
            }
            return parts;
        }

        // Where two lists differ, the first place; null when they are the same list.
        static string Difference(RenameList a, RenameList b)
        {
            if (a.Count != b.Count) return $"{a.Count:N0} rows and {b.Count:N0}";
            if (a.Folders.Length != b.Folders.Length) return $"{a.Folders.Length:N0} folders and {b.Folders.Length:N0}";
            for (int f = 0; f < a.Folders.Length; f++)
                if (a.Folders[f].Path != b.Folders[f].Path || a.Folders[f].Name != b.Folders[f].Name || a.Folders[f].Why != b.Folders[f].Why ||
                    a.Folders[f].Others.Count != b.Folders[f].Others.Count) return $"folder {f:N0}";
            for (int i = 0; i < a.Count; i++)
                if (a.Name[i] != b.Name[i] || a.Folder[i] != b.Folder[i] || a.Size[i] != b.Size[i] || a.Modified[i] != b.Modified[i] ||
                    a.Created[i] != b.Created[i] || a.FileId[i] != b.FileId[i] || a.Flags[i] != b.Flags[i] || a.Before[i] != b.Before[i]) return $"row {i:N0}";
            return null;
        }

        // The rows in one number whatever their order - each with its size, its times, what it is and whether it may
        // be renamed - and the files in the order they have: numbers follow it.
        static void Describe(RenameList list, out string rows, out string fileOrder)
        {
            ulong all = 0, ordered = 14695981039346656037;
            for (int i = 0; i < list.Count; i++)
            {
                string path = list.PathOf(i);
                ulong hash = 14695981039346656037;
                for (int c = 0; c < path.Length; c++) hash = (hash ^ char.ToUpperInvariant(path[c])) * 1099511628211;
                hash = (hash ^ (ulong)list.Size[i]) * 1099511628211;
                hash = (hash ^ (ulong)list.Modified[i]) * 1099511628211;
                hash = (hash ^ (ulong)list.Created[i]) * 1099511628211;
                hash = (hash ^ (ulong)list.FileId[i]) * 1099511628211;
                hash = (hash ^ (ulong)(int)list.Flags[i]) * 1099511628211;
                all += hash;
                if (!list.IsDirectory(i)) ordered = (ordered ^ hash) * 1099511628211;
            }
            rows = list.Count + ":" + all.ToString("x16");
            fileOrder = ordered.ToString("x16");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static double NowRound(string folder, bool first, ref string rows, ref string fileOrder, ref int folders, ref int files, ref int count,
            long[] memory, List<double> adding, List<double> byPaths, ref string different)
        {
            var list = Now(folder, out double ms, out double add, out int f, out int n, out long heldPrivate, out long heldHeap, out long addedPrivate, out long addedHeap,
                out double pathsMs, ref different);
            adding.Add(add);
            byPaths.Add(pathsMs);
            // The window lets go of the read once the list holds it.
            FindFilesDialog.GiveBack().Wait();
            if (first)
            {
                memory[0] = heldPrivate; memory[1] = heldHeap; memory[2] = addedPrivate; memory[3] = addedHeap;
                memory[4] = Private(); memory[5] = GC.GetTotalMemory(false);
                Describe(list, out rows, out fileOrder);
                folders = f;
                files = n;
                count = list.Count;
            }
            GC.KeepAlive(list);
            return ms;
        }

        public static bool Run(StringBuilder sb, string folder, int repeat)
        {
            folder = Path.GetFullPath(folder);
            repeat = Math.Max(1, repeat);
            string Mb(long bytes) => $"{bytes / 1048576.0:N0} MB";
            double Median(List<double> times) => times.OrderBy(t => t).ElementAt(times.Count / 2);

            // Both ways meet the same warm file-system cache.
            ReadByDepth(folder, out _);
            FindFilesDialog.GiveBack().Wait();
            long idlePrivate = Private(), idleHeap = GC.GetTotalMemory(true);

            var oneThread = new List<double>();
            var levels = new List<double>();
            var earlier = new List<double>();
            var now = new List<double>();
            var adding = new List<double>();
            var byPaths = new List<double>();
            int folders = 0, files = 0, rows = 0, earlierRows = 0;
            string earlierSet = null, earlierOrder = null, nowSet = null, nowOrder = null, different = null;
            var memory = new long[6];
            for (int round = 0; round < repeat; round++)
            {
                oneThread.Add(ReadOneAtATime(folder, out int one));
                levels.Add(ReadByDepth(folder, out int byDepth));
                if (one != byDepth) sb.AppendLine($"DIFFERENT: {one:N0} folders read one at a time, {byDepth:N0} read by depth");
                earlier.Add(Earlier(folder, out string set, out string order, out int count));
                if (round == 0)
                {
                    earlierSet = set;
                    earlierOrder = order;
                    earlierRows = count;
                }
                FindFilesDialog.GiveBack().Wait();
                now.Add(NowRound(folder, round == 0, ref nowSet, ref nowOrder, ref folders, ref files, ref rows, memory, adding, byPaths, ref different));
                FindFilesDialog.GiveBack().Wait();
            }
            long endPrivate = Private(), endHeap = GC.GetTotalMemory(true);
            bool same = earlierSet == nowSet, sameOrder = earlierOrder == nowOrder;
            sb.AppendLine($"Adding {folder} to Rename with its files and folders at every depth: {files:N0} files in {folders:N0} folders, {rows:N0} rows ({repeat} rounds, the median of each)");
            sb.AppendLine($"  reading the tree alone      one folder at a time {Median(oneThread),9:N0} ms    by depth, several at once  {Median(levels),9:N0} ms");
            sb.AppendLine($"  counted and added           read again on Add    {Median(earlier),9:N0} ms    from the read that counted {Median(now),9:N0} ms");
            sb.AppendLine($"  of that, filling the list from the read              {Median(adding),9:N0} ms");
            sb.AppendLine($"  the same filled in by whole paths, as before         {Median(byPaths),9:N0} ms    the same list, row for row: {(different == "" ? "yes" : "NO (" + different + ")")}");
            sb.AppendLine($"  the same rows: {(same ? "yes" : $"NO ({earlierRows:N0} before, {rows:N0} now; a folder that changes between the reads differs)")}; the files in the same order: {(sameOrder ? "yes" : "NO")}");
            sb.AppendLine($"  memory (private bytes / managed heap)");
            sb.AppendLine($"    before                               {Mb(idlePrivate),9} / {Mb(idleHeap),9}");
            sb.AppendLine($"    counted, the read held               {Mb(memory[0]),9} / {Mb(memory[1]),9}");
            sb.AppendLine($"    added, the read still held           {Mb(memory[2]),9} / {Mb(memory[3]),9}");
            sb.AppendLine($"    the read let go, the list kept       {Mb(memory[4]),9} / {Mb(memory[5]),9}");
            sb.AppendLine($"    the list cleared                     {Mb(endPrivate),9} / {Mb(endHeap),9}");
            return same && sameOrder && different == "";
        }

        // The folders inside a folder as they were listed for Rename before: one folder at a time, links not opened.
        static List<string> Subfolders(string top, CancellationToken token)
        {
            var found = new List<string>();
            var pending = new Stack<string>();
            pending.Push(top);
            while (pending.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                string folder = pending.Pop();
                var entries = FolderListing.List(folder);
                if (entries == null) continue;
                foreach (var entry in entries)
                {
                    if (!entry.IsFolder) continue;
                    string path = Path.Combine(folder, entry.Name);
                    found.Add(path);
                    if (!entry.IsLink) pending.Push(path);
                }
            }
            return found;
        }
    }
}
