using System;
using System.Diagnostics;
using System.Text;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Scanning;

namespace Spacetide.Cli
{
    /// <summary>Scanning from the command line, and describing a finished scan in a report.</summary>
    static class ScanReport
    {
        /// <summary>A scan on this thread, after a full garbage collection so that earlier scans do not slow it down.</summary>
        public static FileTree Scan(string path, ScanMethod method, int threads = 0)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            return ScanEngine.Scan(new ScanOptions { Path = path, Method = method, Threads = threads }, new ScanProgress(), CancellationToken.None);
        }

        public static void Describe(StringBuilder sb, FileTree t, TimeSpan wall)
        {
            var proc = Process.GetCurrentProcess();
            proc.Refresh();
            int r = t.Root;
            sb.AppendLine($"Method:        {t.ScanMethod} ({t.ScanThreads} threads), file system {t.FileSystem}");
            sb.AppendLine($"Scan time:     {wall.TotalMilliseconds:N0} ms (engine {t.Elapsed.TotalMilliseconds:N0} ms)");
            sb.AppendLine($"Files/folders: {t.Files[r]:N0} files, {t.Dirs[r]:N0} folders ({(t.Files[r] + t.Dirs[r]) / Math.Max(0.001, wall.TotalSeconds):N0} items/s)");
            sb.AppendLine($"Size:          {Format.Bytes(t.Size[r])} logical, {Format.Bytes(t.Alloc[r])} on disk ({t.Size[r]:N0} / {t.Alloc[r]:N0} bytes)");
            long used = t.VolumeTotalBytes - t.VolumeFreeBytes;
            if (used > 0 && t.RootPath == t.VolumeRoot)
                sb.AppendLine($"Volume:        {Format.Bytes(t.VolumeTotalBytes)} total, {Format.Bytes(used)} used -> scan accounts for {100.0 * t.Alloc[r] / used:0.00}% of used space");
            sb.AppendLine($"Other:         {t.DeniedCount:N0} unreadable folders, {t.HardLinkCount:N0} hard-linked files, {t.OrphanCount:N0} orphans, {t.ReachableCount:N0} nodes");
            sb.AppendLine($"Memory:        {proc.PrivateMemorySize64 / 1048576:N0} MB private, {GC.GetTotalMemory(false) / 1048576:N0} MB managed heap");
            foreach (var n in t.Notes) sb.AppendLine("Note:          " + n);
        }
    }
}
