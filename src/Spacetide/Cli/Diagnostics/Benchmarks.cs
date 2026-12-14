using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Spacetide.Core;
using Spacetide.Core.Scanning;

namespace Spacetide.Cli
{
    /// <summary>Timings: a scan (--bench), a scan against a plain reference walk (--compare), and saving and
    /// reloading a scan (--bench-cache).</summary>
    static class Benchmarks
    {
        public static void Scan(StringBuilder sb, string path, ScanMethod method, int threads, int run)
        {
            var proc = Process.GetCurrentProcess();
            proc.Refresh();
            var user0 = proc.UserProcessorTime;
            var kern0 = proc.PrivilegedProcessorTime;
            var sw = Stopwatch.StartNew();
            var t = ScanReport.Scan(path, method, threads);
            sw.Stop();
            proc.Refresh();
            var user = proc.UserProcessorTime - user0;
            var kern = proc.PrivilegedProcessorTime - kern0;
            sb.AppendLine();
            sb.AppendLine($"=== Run {run}: {path} ===");
            ScanReport.Describe(sb, t, sw.Elapsed);
            sb.AppendLine($"CPU time:      {user.TotalMilliseconds:N0} ms in SpaceTide's own code, {kern.TotalMilliseconds:N0} ms inside Windows (kernel) " +
                          $"= {100 * kern.TotalMilliseconds / Math.Max(1, user.TotalMilliseconds + kern.TotalMilliseconds):0}% kernel");
            int start = t.FindByPath(t.RequestedPath);
            if (start < 0) start = t.Root;
            sb.AppendLine($"Largest items in {t.GetPath(start)}:");
            foreach (int c in t.Children(start).Take(15))
                sb.AppendLine($"  {Format.Bytes(t.Alloc[c]),10}  {Format.Bytes(t.Size[c]),10}  {t.Files[c],9:N0} files  {t.GetName(c)}");
        }

        // ------------------------------------------------------------------ duplicates

        /// <summary>--bench-dupes: a duplicate search as the Duplicates page runs it, with the time of each stage.</summary>
        public static bool Duplicates(StringBuilder sb, string path, long minBytes, bool withSystem, bool fromDrive = false, int threads = 0)
        {
            var t = ScanReport.Scan(ScanEngine.NormalizePath(path), ScanMethod.Auto);
            int scope = t.FindByPath(t.RequestedPath);
            if (scope < 0) scope = t.Root;
            var vols = new[] { VolumeInfo.ForPath(t.GetPath(scope)) };
            var opt = Spacetide.Core.Duplicates.DupOptions.For(vols, minBytes, !withSystem);
            opt.ReadFromDrive = fromDrive;
            if (threads > 0) opt.Threads = threads;
            var p = new Spacetide.Core.Duplicates.DupProgress();
            var sw = Stopwatch.StartNew();
            long firstMs = -1;
            opt.MatchFound = (first, copy, newSet) => { if (firstMs < 0) firstMs = sw.ElapsedMilliseconds; };
            var sets = Spacetide.Core.Duplicates.DuplicateFinder.Find(t, scope, opt, p, System.Threading.CancellationToken.None);
            sb.AppendLine($"=== Duplicates in {t.GetPath(scope)}: files of {Format.Bytes(minBytes)} and more{(withSystem ? "" : ", system folders skipped")} ===");
            sb.AppendLine($"Scan: {t.Elapsed.TotalSeconds:0.0} s, {t.Files[scope]:N0} files; search: {sw.Elapsed.TotalSeconds:0.00} s with {opt.Threads} threads ({opt.ProbeThreads} for the first pass)");
            sb.AppendLine(p.Summary);
            if (firstMs >= 0) sb.AppendLine($"the first match was ready after {firstMs:N0} ms");
            sb.AppendLine($"{sets.Count:N0} sets, {Format.Bytes(sets.Sum(g => g.Wasted))} could be freed");
            // the hash on its own, in memory: what a faster hash could save at most
            var data = new byte[64 << 20];
            new Random(1).NextBytes(data);
            var x = new Spacetide.Core.Duplicates.XxHash64();
            x.Update(data, 0, 1 << 20);   // warm up
            var hs = Stopwatch.StartNew();
            for (int r = 0; r < 8; r++) x.Update(data, 0, data.Length);
            x.Digest();
            sb.AppendLine($"xxHash64 alone, in memory: {0.5 / hs.Elapsed.TotalSeconds:0.0} GB/s on one thread ({opt.Threads} threads hash at once in the full pass)");
            return true;
        }

        // ------------------------------------------------------------------ against a reference walk

        public static bool Compare(StringBuilder sb, string path)
        {
            path = ScanEngine.NormalizePath(path);
            sb.AppendLine();
            sb.AppendLine("=== Compare: " + path + " ===");
            var t = ScanReport.Scan(path, ScanMethod.Enumerate);
            int node = t.FindByPath(path);
            var sw = Stopwatch.StartNew();
            var reference = new Totals();
            ReferenceWalk(path, reference);
            sw.Stop();
            sb.AppendLine($"SpaceTide enumeration: {t.Elapsed.TotalMilliseconds:N0} ms, {t.Files[node]:N0} files, {t.Dirs[node]:N0} folders, {t.Size[node]:N0} bytes, {t.DeniedCount} unreadable, {t.HardLinkCount} hard links");
            sb.AppendLine($"FindFirstFileEx walk:      {sw.ElapsedMilliseconds:N0} ms, {reference.Files:N0} files, {reference.Dirs:N0} folders, {reference.Bytes:N0} bytes, {reference.Denied} unreadable");
            sb.AppendLine($"Speed-up: {sw.Elapsed.TotalMilliseconds / Math.Max(1, t.Elapsed.TotalMilliseconds):0.0}x");
            sb.AppendLine($"Hard-link names counted once: {t.HardLinkDuplicateBytes:N0} bytes -> SpaceTide + those = {t.Size[node] + t.HardLinkDuplicateBytes:N0} bytes");
            bool same = t.Files[node] == reference.Files && t.Dirs[node] == reference.Dirs && t.Size[node] + t.HardLinkDuplicateBytes == reference.Bytes;
            sb.AppendLine(same ? "RESULT: PASS - identical file/folder counts and bytes (after hard-link accounting)"
                               : "RESULT: DIFFERENT - inspect (files changing during the scan also cause small differences)");
            return true;
        }

        sealed class Totals
        {
            public long Files, Dirs, Bytes, Denied;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WIN32_FIND_DATA
        {
            public uint dwFileAttributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime, ftLastAccessTime, ftLastWriteTime;
            public uint nFileSizeHigh, nFileSizeLow, dwReserved0, dwReserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string cFileName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string cAlternateFileName;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr FindFirstFileExW(string name, int infoLevel, out WIN32_FIND_DATA data, int searchOp, IntPtr filter, int flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool FindNextFileW(IntPtr h, out WIN32_FIND_DATA data);

        [DllImport("kernel32.dll")]
        static extern bool FindClose(IntPtr h);

        /// <summary>A single-threaded walk with the documented FindFirstFileEx API, by the scanner's rules: junctions
        /// and symbolic links are not followed, cloud folders are.</summary>
        static void ReferenceWalk(string dir, Totals acc)
        {
            const int FindExInfoBasic = 1, FindFirstExLargeFetch = 2;
            const uint Directory = 0x10, ReparsePoint = 0x400, NameSurrogate = 0x20000000;
            var stack = new Stack<string>();
            stack.Push(dir);
            while (stack.Count > 0)
            {
                string d = stack.Pop();
                IntPtr h = FindFirstFileExW(@"\\?\" + d.TrimEnd('\\') + @"\*", FindExInfoBasic, out var fd, 0, IntPtr.Zero, FindFirstExLargeFetch);
                if (h == new IntPtr(-1)) { acc.Denied++; continue; }
                try
                {
                    do
                    {
                        if (fd.cFileName == "." || fd.cFileName == "..") continue;
                        if ((fd.dwFileAttributes & Directory) != 0)
                        {
                            acc.Dirs++;
                            bool link = (fd.dwFileAttributes & ReparsePoint) != 0 && (fd.dwReserved0 & NameSurrogate) != 0;
                            if (!link) stack.Push(d.TrimEnd('\\') + "\\" + fd.cFileName);
                        }
                        else
                        {
                            acc.Files++;
                            acc.Bytes += ((long)fd.nFileSizeHigh << 32) | fd.nFileSizeLow;
                        }
                    } while (FindNextFileW(h, out fd));
                }
                finally { FindClose(h); }
            }
        }

        // ------------------------------------------------------------------ saved scans

        /// <summary>Scans, saves the scan, loads it again and compares every entry of the two.</summary>
        public static bool SavedScan(StringBuilder sb, string path, bool deleteAfter)
        {
            var t = ScanReport.Scan(path, ScanMethod.Auto);
            var sw = Stopwatch.StartNew();
            ScanCache.Save(t);
            sw.Stop();
            var info = ScanCache.List().First(i => string.Equals(i.RootPath, t.RootPath, StringComparison.OrdinalIgnoreCase));
            sb.AppendLine($"Scanned {t.Files[t.Root]:N0} files / {t.Dirs[t.Root]:N0} folders in {t.Elapsed.TotalMilliseconds:N0} ms");
            sb.AppendLine($"Saved cache: {Format.Bytes(info.Bytes)} in {sw.ElapsedMilliseconds:N0} ms");
            GC.Collect();
            sw.Restart();
            var l = ScanCache.Load(info.File, 30);
            sw.Stop();
            sb.AppendLine($"Loaded cache in {sw.ElapsedMilliseconds:N0} ms");
            bool same = l.Count == t.Count && l.Files[l.Root] == t.Files[t.Root] && l.Dirs[l.Root] == t.Dirs[t.Root] &&
                        l.Alloc[l.Root] == t.Alloc[t.Root] && l.Size[l.Root] == t.Size[t.Root] && l.Recent[l.Root] == t.Recent[t.Root];
            var rnd = new Random(1);
            int checkedPaths = 0, mismatches = 0;
            for (int i = 0; i < 2000; i++)
            {
                int n = rnd.Next(t.Count);
                if (!t.Has(n, NodeFlags.Exists) || !t.IsAlive(n)) continue;
                checkedPaths++;
                if (t.GetPath(n) != l.GetPath(n) || l.FindByPath(t.GetPath(n)) != n) mismatches++;
            }
            // every entry, not only the totals: a loaded scan works out "recent" one entry after the other, a fresh
            // scan in parallel while it adds up the folders - the two must agree
            int different = 0, names = 0;
            for (int i = 0; i < t.Count && i < l.Count; i++)
            {
                if (!SameName(t, l, i)) names++;
                if (!t.Has(i, NodeFlags.Exists)) continue;
                if (t.Size[i] != l.Size[i] || t.Alloc[i] != l.Alloc[i] || t.Files[i] != l.Files[i] || t.Dirs[i] != l.Dirs[i] ||
                    t.Recent[i] != l.Recent[i] || t.Modified[i] != l.Modified[i]) different++;
            }
            sb.AppendLine($"Every entry compared: {different:N0} of {t.Count:N0} differ, {names:N0} names differ");
            sb.AppendLine($"Names: {(t.Names.Length + t.WideNames.Length * 2L) / 1048576.0:N1} MB in the scan, " +
                          $"{(l.Names.Length + l.WideNames.Length * 2L) / 1048576.0:N1} MB reopened (each name once; one byte a letter, " +
                          $"{t.WideNames.Length:N0} letters of names beyond Latin-1 two)");
            if (different > 0 || names > 0) same = false;
            sb.AppendLine($"Totals identical: {same}; {checkedPaths:N0} random paths checked, {mismatches} mismatches");
            if (deleteAfter) System.IO.File.Delete(info.File);
            return same && mismatches == 0;
        }

        static bool SameName(FileTree a, FileTree b, int i)
        {
            int len = a.NameLen[i];
            if (b.NameLen[i] != len) return false;
            int x = a.NameStart[i], y = b.NameStart[i];
            for (int k = 0; k < len; k++)
                if (a.LetterAt(x, k) != b.LetterAt(y, k)) return false;
            return true;
        }
    }
}
